"""P2.10 Surgical ATMN v3 MoE — Releases v2.0.23.

Copies `timenet_v2021_orig.bin` (38->128->64->6, SCReLU + LinearSkip) EXACTLY into
the shared trunk and all 4 regime heads/skips, then FREEZES:
  - Shared trunk (38 -> 128 -> 64)
  - Head 0 / Skip 0 (ShortFischer / Blitz)        -> 100% BIT-IDENTICAL to v2.0.22
  - Head 2 / Skip 2 (SuddenDeath / 15+0, 60+0)    -> 100% BIT-IDENTICAL to v2.0.22
  - Head 3 / Skip 3 (Cyclic / 40/10, 40/15, 40/40)-> 100% BIT-IDENTICAL to v2.0.22

And ONLY trains Head 1 / Skip 1 (LongFischer: inc > 100ms, e.g. 20+0.2, 30+0.3)
on 537,939 v22 LongFischer rows + exact 1-to-1 sequential warm-TT Stockfish
disagreement blend rows from `training/data/sf_blend_p210`.
"""

from __future__ import annotations

import argparse
import json
import math
import time
from pathlib import Path

import numpy as np
import torch
import torch.nn.functional as F

from label_sf_teacher import blend_asymmetric_ratio
from run_v22_sweep import (
    EXPECTED_BYTES,
    FLAG_FILTERED_OUT,
    FLAG_HAD_FAIL_LOW,
    FLAG_HAD_SCORE_DROP,
    RECORD_V22_DTYPE,
)
from train_p27_moe import RegimeMoENet, export_atmn_v3
from train_p28b_surgical_moe import load_atmn_v2_raw, load_dir_regime


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--base-bin", default="training/time_nn/artifacts/timenet_v2021_orig.bin")
    ap.add_argument("--v22-dir", default="training/data/time_telemetry_v22")
    ap.add_argument("--blend-dir", default="training/data/sf_blend_p210")
    ap.add_argument("--target-exp", type=float, default=1.22)
    ap.add_argument("--y0-scale", type=float, default=0.90)
    ap.add_argument("--blend-weight", type=float, default=12.0)
    ap.add_argument("--epochs", type=int, default=20)
    ap.add_argument("--batch-size", type=int, default=4096)
    ap.add_argument("--out-bin", default="training/time_nn/artifacts/timenet_v3_p210_moe.bin")
    ap.add_argument("--out-parity", default="training/time_nn/artifacts/parity_vectors_v2.json")
    ap.add_argument("--seed", type=int, default=42)
    args = ap.parse_args()

    device = torch.device("cuda" if torch.cuda.is_available() else "cpu")
    base = load_atmn_v2_raw(args.base_bin)
    fidx = base["fidx"]
    lsz = base["lsz"]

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

    # Freeze everything except Head 1 + Skip 1 (LongFischer)
    for p in net.parameters():
        p.requires_grad = False
    for p in net.heads[1].parameters():
        p.requires_grad = True
    for p in net.skips[1].parameters():
        p.requires_grad = True

    # Load v22 LongFischer rows
    r_v22 = load_dir_regime(args.v22_dir, "long_fischer")

    # Load SF-blend LongFischer rows
    bpaths = sorted(Path(args.blend_dir).glob("blend_shard_*.npz"))
    brecs_l, bsf_l = [], []
    for p in bpaths:
        z = np.load(p)
        brecs_l.append(z["records"])
        bsf_l.append(z["sf_ms"])
    braw = np.concatenate(brecs_l)
    bsf_raw = np.concatenate(bsf_l)
    bvalid = (
        ((braw["flags"] & FLAG_FILTERED_OUT) == 0)
        & (braw["legacy_soft_limit_ms"] > 0)
        & (braw["actual_completed_depth"] > 0)
        & (bsf_raw > 0)
        & (braw["moves_to_go"] == 0)
        & (braw["increment_ms"] > 100)
    )
    brecs = braw[bvalid]
    bsf_ms = bsf_raw[bvalid].astype(np.float32)
    print(f"[+] LongFischer: v22={len(r_v22):,} + SF-blend={len(brecs):,} = {len(r_v22)+len(brecs):,}")

    recs = np.concatenate([r_v22, brecs])
    x_all = np.nan_to_num(recs["features"].astype(np.float32), nan=0.0, posinf=1.0, neginf=-1.0)
    X = x_all[:, fidx]

    t_base = np.maximum(recs["legacy_soft_limit_ms"].astype(np.float32), 1.0)
    t_hard = np.maximum(recs["legacy_hard_limit_ms"].astype(np.float32), t_base)
    t_actual = np.maximum(recs["actual_time_spent_ms"].astype(np.float32), 1.0)
    depth = recs["actual_completed_depth"].astype(np.float32)
    flips = recs["best_move_changes"]
    flags = recs["flags"]
    eval_delta = np.abs(recs["eval_delta_from_prev"].astype(np.float32))
    had_fl = (flags & FLAG_HAD_FAIL_LOW) != 0
    had_sd = (flags & FLAG_HAD_SCORE_DROP) != 0
    crisis = had_sd | (eval_delta >= 50.0)

    raw_y0 = np.clip(np.log(t_actual / t_base), -1.5, 1.5)
    n_v22 = len(r_v22)
    sf_w_mult = np.ones(len(recs), dtype=np.float32)

    r_ak = raw_y0[n_v22:]
    r_sf = np.clip(np.log(np.maximum(bsf_ms, 1.0) / t_base[n_v22:]), -1.5, 1.5)
    sf_off = float(np.median(r_sf) - np.median(r_ak))
    r_sf_c = np.clip(r_sf - sf_off, -1.5, 1.5)
    blended = np.empty_like(r_ak)
    bws = np.empty_like(r_ak)
    for i in range(len(r_ak)):
        hc = bool(had_sd[n_v22 + i] or had_fl[n_v22 + i] or flips[n_v22 + i] > 0)
        bv, bw = blend_asymmetric_ratio(float(r_ak[i]), float(r_sf_c[i]), hc)
        blended[i] = bv
        bws[i] = bw
    raw_y0[n_v22:] = np.clip(blended, -1.5, 1.5)
    sf_w_mult[n_v22:] = bws * args.blend_weight

    rj = float(np.log(np.mean(np.exp(raw_y0))))
    rc = (raw_y0 - rj) * args.y0_scale
    rr = float(np.log(np.mean(np.exp(np.clip(rc, -1.2, 1.2))))) - math.log(args.target_exp)
    y0 = np.clip(rc - rr, -1.2, 1.2)

    eff_hard = np.maximum(
        t_actual * 1.15,
        np.minimum(t_hard, t_base * 2.2) * np.where(had_sd, 1.35, 1.0) * np.where(flips > 0, 1.15, 1.0) * 0.85,
    )
    Y = np.stack(
        [
            y0,
            np.clip(np.log(np.maximum(eff_hard, t_base) / t_base), 0.0, 2.0),
            np.clip(depth / 30.0, 0.0, 1.5),
            np.tanh(eval_delta / 150.0),
            crisis.astype(np.float32),
            np.ones_like(y0),
        ],
        axis=1,
    ).astype(np.float32)
    W = np.where(crisis, 3.0, 1.0).astype(np.float32) * sf_w_mult

    # 90/10 block split
    nb = max(1, math.ceil(len(X) / 128))
    rng = np.random.default_rng(args.seed)
    bids = np.arange(nb)
    rng.shuffle(bids)
    val_set = set(bids[: max(1, int(round(nb * 0.10)))].tolist())
    is_val = np.array([(i // 128) in val_set for i in range(len(X))], dtype=bool)

    x_tr = torch.from_numpy(X[~is_val]).to(device)
    y_tr = torch.from_numpy(Y[~is_val]).to(device)
    w_tr = torch.from_numpy(W[~is_val]).to(device)
    x_va = torch.from_numpy(X[is_val]).to(device)
    y_va = Y[is_val]
    col_scale = torch.tensor([1.0, 0.75, 2.0, 0.75, 0.5, 0.25], device=device)

    net.eval()
    with torch.no_grad():
        p0 = net.forward_single_regime(x_va, 1).cpu().numpy()[:, 0]
        print(f"  [Before v2.0.22 on LongFIS] exp_mean={np.exp(p0).mean():.4f} std={p0.std():.4f} p90={np.percentile(p0,90):+.3f}")

    opt = torch.optim.AdamW(list(net.heads[1].parameters()) + list(net.skips[1].parameters()), lr=3e-3, weight_decay=1e-4)
    sched = torch.optim.lr_scheduler.CosineAnnealingLR(opt, T_max=args.epochs, eta_min=1e-4)
    t0 = time.perf_counter()
    best_r2 = -999.0
    best_state = None
    for ep in range(1, args.epochs + 1):
        net.train()
        perm = torch.randperm(x_tr.shape[0], device=device)
        for s in range(0, x_tr.shape[0], args.batch_size):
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
    net_cpu = net.cpu()
    with torch.no_grad():
        assert torch.equal(net_cpu.heads[0].weight, torch.from_numpy(base["Ws"][2]))
        assert torch.equal(net_cpu.heads[2].weight, torch.from_numpy(base["Ws"][2]))
        assert torch.equal(net_cpu.heads[3].weight, torch.from_numpy(base["Ws"][2]))
        assert torch.equal(net_cpu.skips[0].weight, torch.from_numpy(base["Wsk"]))
        assert torch.equal(net_cpu.skips[2].weight, torch.from_numpy(base["Wsk"]))
        assert torch.equal(net_cpu.skips[3].weight, torch.from_numpy(base["Wsk"]))
        print("[+] Verified Heads 0 (Blitz), 2 (SD), 3 (Cyclic) are 100.000% BIT-IDENTICAL to v2.0.22!")

    sz = export_atmn_v3(net_cpu, fidx, Path(args.out_bin))
    print(f"[+] Exported {args.out_bin} ({sz:,} bytes) in {time.perf_counter()-t0:.1f}s (best LongFIS R2={best_r2:.4f})")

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
        json.dumps({"model": "timenet_v3_p210_surgical_moe", "feature_indices": fidx, "cases": cases}, indent=2),
        encoding="utf-8",
    )
    print(f"[+] Updated {args.out_parity}")


if __name__ == "__main__":
    main()
