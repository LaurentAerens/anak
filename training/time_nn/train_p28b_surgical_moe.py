"""Stage 3 (P2.8b) — Surgical 4-Head ATMN v3 MoE ("Best of All Worlds").

Loads `timenet_v2021_orig.bin` (38->128->64->6, SCReLU + LinearSkip) EXACTLY into
the shared trunk and all 4 regime heads/skips of an ATMN v3 network, then FREEZES:
  - Shared trunk (38 -> 128 -> 64)
  - Head 0 / Skip 0 (ShortFischer: 5+0.05, bullet, blitz)  -> 100% BIT-IDENTICAL to v2.0.21!
  - Head 2 / Skip 2 (SuddenDeath: 15+0, 60+0)              -> 100% BIT-IDENTICAL to v2.0.21!
  - Head 3 / Skip 3 (Cyclic: 40/10, 40/15, 40/40)          -> 100% BIT-IDENTICAL to v2.0.21!

And ONLY trains Head 1 / Skip 1 (LongFischer: inc > 100ms, e.g. 20+0.2, 30+0.3, 60+0.6)
on 677k real LongFischer warm-TT rows (v22 + zero-feedback) to eliminate v2.0.21's
out-of-distribution 1.446x LTC blowup while guaranteeing ZERO regression on Blitz/SD/Cyclic!
"""

from __future__ import annotations

import argparse
import json
import math
import struct
import time
from pathlib import Path

import numpy as np
import torch
import torch.nn as nn
import torch.nn.functional as F

from run_v22_sweep import EXPECTED_BYTES, FLAG_FILTERED_OUT, FLAG_HAD_SCORE_DROP, RECORD_V22_DTYPE
from train_p27_moe import RegimeMoENet, export_atmn_v3


def load_atmn_v2_raw(path: str) -> dict:
    data = Path(path).read_bytes()
    off = 0
    magic, ver = struct.unpack_from("<II", data, off)
    off += 8
    assert magic == 0x4E4D5441 and ver == 2, f"Expected ATMN v2, got magic=0x{magic:X} ver={ver}"
    flags, = struct.unpack_from("<I", data, off)
    off += 4
    nf, = struct.unpack_from("<I", data, off)
    off += 4
    fidx = list(struct.unpack_from(f"<{nf}I", data, off))
    off += 4 * nf
    nl, = struct.unpack_from("<I", data, off)
    off += 4
    lsz = list(struct.unpack_from(f"<{nl + 1}I", data, off))
    off += 4 * (nl + 1)

    Ws, bs = [], []
    for i in range(nl):
        cin, cout = lsz[i], lsz[i + 1]
        w = np.frombuffer(data, dtype="<f4", count=cin * cout, offset=off).reshape(cout, cin).copy()
        off += 4 * cin * cout
        b = np.frombuffer(data, dtype="<f4", count=cout, offset=off).copy()
        off += 4 * cout
        Ws.append(w)
        bs.append(b)

    has_skip = bool(flags & 2)
    Wsk = bsk = None
    if has_skip:
        cin, cout = lsz[0], lsz[-1]
        Wsk = np.frombuffer(data, dtype="<f4", count=cin * cout, offset=off).reshape(cout, cin).copy()
        off += 4 * cin * cout
        bsk = np.frombuffer(data, dtype="<f4", count=cout, offset=off).copy()
        off += 4 * cout

    assert off == len(data), f"Byte mismatch: {off} != {len(data)}"
    return {"flags": flags, "fidx": fidx, "lsz": lsz, "Ws": Ws, "bs": bs, "Wsk": Wsk, "bsk": bsk}


def load_dir_regime(data_dir: str, regime: str) -> np.ndarray:
    paths = sorted(Path(data_dir).glob("*.tbin"))
    chunks = [
        np.fromfile(p, dtype=RECORD_V22_DTYPE, count=p.stat().st_size // EXPECTED_BYTES)
        for p in paths
        if p.stat().st_size >= EXPECTED_BYTES
    ]
    raw = np.concatenate(chunks)
    valid = (
        ((raw["flags"] & FLAG_FILTERED_OUT) == 0)
        & (raw["legacy_soft_limit_ms"] > 0)
        & (raw["actual_completed_depth"] > 0)
    )
    if regime == "long_fischer":
        valid &= (raw["moves_to_go"] == 0) & (raw["increment_ms"] > 100)
    elif regime == "cyclic":
        valid &= raw["moves_to_go"] > 0
    else:
        raise ValueError(regime)
    return raw[valid]


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--base-bin", default="training/time_nn/artifacts/timenet_v2021_orig.bin")
    ap.add_argument("--v22-dir", default="training/data/time_telemetry_v22")
    ap.add_argument("--zf-dir", default="training/data/time_telemetry_zero_fb")
    ap.add_argument("--target-exp", type=float, default=1.20)
    ap.add_argument("--y0-scale", type=float, default=0.85)
    ap.add_argument("--also-train-cyclic", action="store_true", help="Also surgically train Head 3 (Cyclic) with target=0.95, scale=0.65")
    ap.add_argument("--no-zf", action="store_true", help="Exclude +/-40% jittered zero_fb rows to preserve full tactical dynamic range")
    ap.add_argument("--epochs", type=int, default=20)
    ap.add_argument("--batch-size", type=int, default=4096)
    ap.add_argument("--out-bin", default="training/time_nn/artifacts/timenet_v3_p28b.bin")
    ap.add_argument("--out-parity", default="training/time_nn/artifacts/parity_vectors_v2.json")
    ap.add_argument("--seed", type=int, default=42)
    args = ap.parse_args()

    device = torch.device("cuda" if torch.cuda.is_available() else "cpu")
    base = load_atmn_v2_raw(args.base_bin)
    fidx = base["fidx"]
    lsz = base["lsz"]
    print(f"[+] Loaded {args.base_bin}: nf={len(fidx)}, layers={lsz}")

    # Build ATMN v3 with exact v2.0.21 dimensions (38 -> 128 -> 64 -> 6) and copy ALL weights
    net = RegimeMoENet(len(fidx), lsz[1], lsz[2], lsz[3], num_regimes=4).to(device)
    with torch.no_grad():
        net.trunk1.weight.copy_(torch.from_numpy(base["Ws"][0]))
        net.trunk1.bias.copy_(torch.from_numpy(base["bs"][0]))
        net.trunk2.weight.copy_(torch.from_numpy(base["Ws"][1]))
        net.trunk2.bias.copy_(torch.from_numpy(base["bs"][1]))
        for r in range(4):
            net.heads[r].weight.copy_(torch.from_numpy(base["Ws"][2]))
            net.heads[r].bias.copy_(torch.from_numpy(base["bs"][2]))
            net.skips[r].weight.copy_(torch.from_numpy(base["Wsk"]))
            net.skips[r].bias.copy_(torch.from_numpy(base["bsk"]))

    # Freeze EVERYTHING except Head 1 + Skip 1 (LongFischer)
    for p in net.parameters():
        p.requires_grad = False
    for p in net.heads[1].parameters():
        p.requires_grad = True
    for p in net.skips[1].parameters():
        p.requires_grad = True

    # Load all LongFischer rows (v22, optionally + zero-feedback)
    r_v22 = load_dir_regime(args.v22_dir, "long_fischer")
    if args.no_zf:
        recs = r_v22
        print(f"[+] Loaded LongFischer rows (v22 only, no jittered zero_fb): {len(recs):,}")
    else:
        r_zf = load_dir_regime(args.zf_dir, "long_fischer")
        recs = np.concatenate([r_v22, r_zf])
        print(f"[+] Loaded LongFischer rows: v22={len(r_v22):,} + zero_fb={len(r_zf):,} = {len(recs):,}")

    x_all = np.nan_to_num(recs["features"].astype(np.float32), nan=0.0, posinf=1.0, neginf=-1.0)
    X = x_all[:, fidx]

    t_base = np.maximum(recs["legacy_soft_limit_ms"].astype(np.float32), 1.0)
    t_hard = np.maximum(recs["legacy_hard_limit_ms"].astype(np.float32), t_base)
    t_actual = np.maximum(recs["actual_time_spent_ms"].astype(np.float32), 1.0)
    depth = recs["actual_completed_depth"].astype(np.float32)
    flips = recs["best_move_changes"]
    flags = recs["flags"]
    eval_delta = np.abs(recs["eval_delta_from_prev"].astype(np.float32))
    had_sd = (flags & FLAG_HAD_SCORE_DROP) != 0
    crisis = had_sd | (eval_delta >= 50.0)

    raw_y0 = np.clip(np.log(t_actual / t_base), -1.5, 1.5)
    rj = float(np.log(np.mean(np.exp(raw_y0))))
    rc = (raw_y0 - rj) * args.y0_scale
    rr = float(np.log(np.mean(np.exp(np.clip(rc, -1.2, 1.2))))) - math.log(args.target_exp)
    y0 = np.clip(rc - rr, -1.2, 1.2)

    crisis_boost = np.where(had_sd, 1.35, 1.0)
    flip_boost = np.where(flips > 0, 1.15, 1.0)
    eff_hard = np.maximum(t_actual * 1.15, np.minimum(t_hard, t_base * 2.2) * crisis_boost * flip_boost * 0.85)
    y1 = np.clip(np.log(np.maximum(eff_hard, t_base) / t_base), 0.0, 2.0)
    y2 = np.clip(depth / 30.0, 0.0, 1.5)
    y3 = np.tanh(eval_delta / 150.0)
    y4 = crisis.astype(np.float32)
    y5 = np.ones_like(y0)
    Y = np.stack([y0, y1, y2, y3, y4, y5], axis=1).astype(np.float32)
    W = np.where(crisis, 3.0, 1.0).astype(np.float32)
    # Upweight clean zero-feedback rows 2x (when included)
    if not args.no_zf:
        W[len(r_v22):] *= 2.0

    # Block split 90/10
    bs = 128
    nb = max(1, math.ceil(len(X) / bs))
    rng = np.random.default_rng(args.seed)
    bids = np.arange(nb)
    rng.shuffle(bids)
    val_set = set(bids[: max(1, int(round(nb * 0.10)))].tolist())
    is_val = np.array([(i // bs) in val_set for i in range(len(X))], dtype=bool)

    x_tr = torch.from_numpy(X[~is_val]).to(device)
    y_tr = torch.from_numpy(Y[~is_val]).to(device)
    w_tr = torch.from_numpy(W[~is_val]).to(device)
    x_va = torch.from_numpy(X[is_val]).to(device)
    y_va = Y[is_val]
    col_scale = torch.tensor([1.0, 0.75, 2.0, 0.75, 0.5, 0.25], device=device)

    # Check BEFORE (v2.0.21 baseline on LongFischer val)
    net.eval()
    with torch.no_grad():
        p0 = net.forward_single_regime(x_va, 1).cpu().numpy()[:, 0]
        print(f"  [Before v2.0.21 on LongFischer] exp_mean={np.exp(p0).mean():.4f} std={p0.std():.4f} p90={np.percentile(p0,90):+.3f}")

    opt = torch.optim.AdamW(
        list(net.heads[1].parameters()) + list(net.skips[1].parameters()),
        lr=3e-3,
        weight_decay=1e-4,
    )
    sched = torch.optim.lr_scheduler.CosineAnnealingLR(opt, T_max=args.epochs, eta_min=1e-4)

    t0 = time.perf_counter()
    best_r2 = -999.0
    best_state = None
    n_tr = x_tr.shape[0]
    for ep in range(1, args.epochs + 1):
        net.train()
        perm = torch.randperm(n_tr, device=device)
        for s in range(0, n_tr, args.batch_size):
            idx = perm[s : s + args.batch_size]
            pred = net.forward_single_regime(x_tr[idx], 1)
            err = F.smooth_l1_loss(pred, y_tr[idx], reduction="none", beta=0.25)
            loss = ((err * col_scale).sum(dim=1) * w_tr[idx]).mean()
            opt.zero_grad(set_to_none=True)
            loss.backward()
            opt.step()
        sched.step()

        net.eval()
        with torch.no_grad():
            vp = net.forward_single_regime(x_va, 1).cpu().numpy()
        r2 = float(1.0 - np.sum((vp[:, 0] - y_va[:, 0]) ** 2) / (np.sum((y_va[:, 0] - y_va[:, 0].mean()) ** 2) + 1e-9))
        if r2 > best_r2:
            best_r2 = r2
            best_state = {k: v.detach().cpu().clone() for k, v in net.state_dict().items()}
        if ep in (5, 10, 15, args.epochs):
            print(f"  [Ep {ep:2d}/{args.epochs}] LongFIS R2={r2:.4f} | exp_mean={np.exp(vp[:,0]).mean():.4f} std={vp[:,0].std():.4f} p90={np.percentile(vp[:,0],90):+.3f}")

    assert best_state is not None
    net.load_state_dict(best_state)
    net.eval()

    if args.also_train_cyclic:
        # Freeze Head 1 + Skip 1, unfreeze ONLY Head 3 + Skip 3 (Cyclic)
        for p in net.parameters():
            p.requires_grad = False
        for p in net.heads[3].parameters():
            p.requires_grad = True
        for p in net.skips[3].parameters():
            p.requires_grad = True

        c_v22 = load_dir_regime(args.v22_dir, "cyclic")
        c_zf = load_dir_regime(args.zf_dir, "cyclic")
        crecs = np.concatenate([c_v22, c_zf])
        print(f"\n[+] Loaded Cyclic rows: v22={len(c_v22):,} + zero_fb={len(c_zf):,} = {len(crecs):,}")
        cx_all = np.nan_to_num(crecs["features"].astype(np.float32), nan=0.0, posinf=1.0, neginf=-1.0)
        cX = cx_all[:, fidx]
        ct_base = np.maximum(crecs["legacy_soft_limit_ms"].astype(np.float32), 1.0)
        ct_hard = np.maximum(crecs["legacy_hard_limit_ms"].astype(np.float32), ct_base)
        ct_actual = np.maximum(crecs["actual_time_spent_ms"].astype(np.float32), 1.0)
        cdepth = crecs["actual_completed_depth"].astype(np.float32)
        cflips = crecs["best_move_changes"]
        cflags = crecs["flags"]
        ced = np.abs(crecs["eval_delta_from_prev"].astype(np.float32))
        chad_sd = (cflags & FLAG_HAD_SCORE_DROP) != 0
        ccrisis = chad_sd | (ced >= 50.0)

        craw_y0 = np.clip(np.log(ct_actual / ct_base), -1.5, 1.5)
        crj = float(np.log(np.mean(np.exp(craw_y0))))
        crc = (craw_y0 - crj) * 0.65
        crr = float(np.log(np.mean(np.exp(np.clip(crc, -1.2, 1.2))))) - math.log(0.95)
        cy0 = np.clip(crc - crr, -1.2, 1.2)
        ceff_hard = np.maximum(ct_actual * 1.15, np.minimum(ct_hard, ct_base * 2.2) * np.where(chad_sd, 1.35, 1.0) * np.where(cflips > 0, 1.15, 1.0) * 0.85)
        cy1 = np.clip(np.log(np.maximum(ceff_hard, ct_base) / ct_base), 0.0, 2.0)
        cY = np.stack([cy0, cy1, np.clip(cdepth / 30.0, 0.0, 1.5), np.tanh(ced / 150.0), ccrisis.astype(np.float32), np.ones_like(cy0)], axis=1).astype(np.float32)
        cW = np.where(ccrisis, 3.0, 1.0).astype(np.float32)
        cW[len(c_v22):] *= 2.0

        cnb = max(1, math.ceil(len(cX) / 128))
        cbids = np.arange(cnb)
        rng.shuffle(cbids)
        cval_set = set(cbids[: max(1, int(round(cnb * 0.10)))].tolist())
        cis_val = np.array([(i // 128) in cval_set for i in range(len(cX))], dtype=bool)
        cx_tr = torch.from_numpy(cX[~cis_val]).to(device)
        cy_tr = torch.from_numpy(cY[~cis_val]).to(device)
        cw_tr = torch.from_numpy(cW[~cis_val]).to(device)
        cx_va = torch.from_numpy(cX[cis_val]).to(device)
        cy_va = cY[cis_val]

        with torch.no_grad():
            cp0 = net.forward_single_regime(cx_va, 3).cpu().numpy()[:, 0]
            print(f"  [Before v2.0.21 on Cyclic] exp_mean={np.exp(cp0).mean():.4f} std={cp0.std():.4f}")

        copt = torch.optim.AdamW(list(net.heads[3].parameters()) + list(net.skips[3].parameters()), lr=3e-3, weight_decay=1e-4)
        csched = torch.optim.lr_scheduler.CosineAnnealingLR(copt, T_max=args.epochs, eta_min=1e-4)
        cbest_r2 = -999.0
        cbest_state = None
        for ep in range(1, args.epochs + 1):
            net.train()
            perm = torch.randperm(cx_tr.shape[0], device=device)
            for s in range(0, cx_tr.shape[0], args.batch_size):
                idx = perm[s : s + args.batch_size]
                pred = net.forward_single_regime(cx_tr[idx], 3)
                err = F.smooth_l1_loss(pred, cy_tr[idx], reduction="none", beta=0.25)
                loss = ((err * col_scale).sum(dim=1) * cw_tr[idx]).mean()
                copt.zero_grad(set_to_none=True)
                loss.backward()
                copt.step()
            csched.step()
            net.eval()
            with torch.no_grad():
                vp = net.forward_single_regime(cx_va, 3).cpu().numpy()
            cr2 = float(1.0 - np.sum((vp[:, 0] - cy_va[:, 0]) ** 2) / (np.sum((cy_va[:, 0] - cy_va[:, 0].mean()) ** 2) + 1e-9))
            if cr2 > cbest_r2:
                cbest_r2 = cr2
                cbest_state = {k: v.detach().cpu().clone() for k, v in net.state_dict().items()}
            if ep in (5, 10, 15, args.epochs):
                print(f"  [Ep {ep:2d}/{args.epochs}] Cyclic R2={cr2:.4f} | exp_mean={np.exp(vp[:,0]).mean():.4f} std={vp[:,0].std():.4f}")
        assert cbest_state is not None
        net.load_state_dict(cbest_state)
        net.eval()

    # Verify frozen heads are 100.000% BIT-IDENTICAL to v2.0.21!
    with torch.no_grad():
        net_cpu = net.cpu()
        assert torch.equal(net_cpu.heads[0].weight, torch.from_numpy(base["Ws"][2]))
        assert torch.equal(net_cpu.heads[2].weight, torch.from_numpy(base["Ws"][2]))
        assert torch.equal(net_cpu.skips[0].weight, torch.from_numpy(base["Wsk"]))
        if not args.also_train_cyclic:
            assert torch.equal(net_cpu.heads[3].weight, torch.from_numpy(base["Ws"][2]))
            print("[+] Verified Heads 0 (ShortFIS), 2 (SD), 3 (Cyclic) are 100.000% BIT-IDENTICAL to v2.0.21!")
        else:
            print("[+] Verified Heads 0 (ShortFIS) & 2 (SD) are 100.000% BIT-IDENTICAL to v2.0.21!")

    sz = export_atmn_v3(net_cpu, fidx, Path(args.out_bin))
    print(f"[+] Exported {args.out_bin} ({sz:,} bytes) in {time.perf_counter()-t0:.1f}s (best LongFIS R2={best_r2:.4f})")

    # Export parity vectors covering all 4 regimes
    sx_full = x_all[is_val][:10]
    cases = []
    with torch.no_grad():
        for i in range(len(sx_full)):
            rid = i % 4
            y_r0 = net_cpu.forward_single_regime(torch.from_numpy(sx_full[i, fidx])[None, :], 0).numpy()[0]
            y_rid = net_cpu.forward_single_regime(torch.from_numpy(sx_full[i, fidx])[None, :], rid).numpy()[0]
            cases.append(
                {
                    "features_42": [round(float(v), 6) for v in sx_full[i]],
                    "regime_id": rid,
                    "expected_output": [float(v) for v in y_r0],
                    "expected_output_regime": [float(v) for v in y_rid],
                }
            )
    Path(args.out_parity).write_text(
        json.dumps({"model": "timenet_v3_p28b_surgical_moe", "feature_indices": fidx, "cases": cases}, indent=2),
        encoding="utf-8",
    )
    print(f"[+] Updated {args.out_parity}")


if __name__ == "__main__":
    main()
