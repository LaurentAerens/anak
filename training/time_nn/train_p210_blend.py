"""Phase 2 Signal 2 (P2.10) — Asymmetric Warm-TT Stockfish Disagreement Blend Trainer.

Fine-tunes `timenet_v22_p25g.bin` (128x64-skip-screlu, 40 features, 6 heads) on:
  - The 2.58M base warm-TT dataset
  - The exact 1-to-1 sequential warm-TT SF-blend shards from `run_sf_blend_p210.py`
    using `label_sf_teacher.blend_asymmetric_ratio(r_anak, r_sf, had_anak_crisis)`.
"""

from __future__ import annotations

import argparse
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
    V22_FEATURE_INDICES,
    SweepNet,
    export_atmn_v2,
)
from train_p26_finetune import load_atmn_v2_into_sweepnet


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--base-dir", default="training/data/time_telemetry_v22")
    ap.add_argument("--blend-dir", default="training/data/sf_blend_p210")
    ap.add_argument("--init-bin", default="training/time_nn/artifacts/timenet_v22_p25g.bin")
    ap.add_argument("--out-bin", default="training/time_nn/artifacts/timenet_v22_p210.bin")
    ap.add_argument("--blend-weight", type=float, default=12.0)
    ap.add_argument("--epochs", type=int, default=8)
    ap.add_argument("--lr", type=float, default=4e-4)
    ap.add_argument("--batch-size", type=int, default=8192)
    ap.add_argument("--seed", type=int, default=42)
    args = ap.parse_args()

    device = torch.device("cuda" if torch.cuda.is_available() else "cpu")

    # Load base 2.58M dataset
    base_paths = sorted(Path(args.base_dir).glob("*.tbin"))
    base_raw = np.concatenate([
        np.fromfile(p, dtype=RECORD_V22_DTYPE, count=p.stat().st_size // EXPECTED_BYTES)
        for p in base_paths if p.stat().st_size >= EXPECTED_BYTES
    ])
    base_valid = ((base_raw["flags"] & FLAG_FILTERED_OUT) == 0) & (base_raw["legacy_soft_limit_ms"] > 0) & (base_raw["actual_completed_depth"] > 0)
    base_recs = base_raw[base_valid]

    # Load warm-TT SF blend shards
    bpaths = sorted(Path(args.blend_dir).glob("blend_shard_*.npz"))
    assert bpaths, f"No blend shards in {args.blend_dir}"
    brecs_l, bsf_l = [], []
    for p in bpaths:
        z = np.load(p)
        brecs_l.append(z["records"])
        bsf_l.append(z["sf_ms"])
    braw = np.concatenate(brecs_l)
    bsf_raw = np.concatenate(bsf_l)
    bvalid = ((braw["flags"] & FLAG_FILTERED_OUT) == 0) & (braw["legacy_soft_limit_ms"] > 0) & (braw["actual_completed_depth"] > 0) & (bsf_raw > 0)
    brecs = braw[bvalid]
    bsf_ms = bsf_raw[bvalid].astype(np.float32)

    print(f"[+] Base: {len(base_recs):,} valid | SF-blend: {len(brecs):,} SF-labeled valid")

    # Combine & build raw_y0 with asymmetric SF disagreement blending on SF-labeled rows
    all_recs = np.concatenate([base_recs, brecs])
    x_all = np.nan_to_num(all_recs["features"].astype(np.float32), nan=0.0, posinf=1.0, neginf=-1.0)
    X = x_all[:, V22_FEATURE_INDICES]

    t_base = np.maximum(all_recs["legacy_soft_limit_ms"].astype(np.float32), 1.0)
    t_hard = np.maximum(all_recs["legacy_hard_limit_ms"].astype(np.float32), t_base)
    t_actual = np.maximum(all_recs["actual_time_spent_ms"].astype(np.float32), 1.0)
    depth = all_recs["actual_completed_depth"].astype(np.float32)
    flips = all_recs["best_move_changes"]
    flags = all_recs["flags"]
    eval_delta = np.abs(all_recs["eval_delta_from_prev"].astype(np.float32))
    had_fl = (flags & FLAG_HAD_FAIL_LOW) != 0
    had_sd = (flags & FLAG_HAD_SCORE_DROP) != 0
    crisis = had_sd | (eval_delta >= 50.0)

    raw_y0 = np.clip(np.log(t_actual / t_base), -1.5, 1.5)
    n_base = len(base_recs)
    sf_w_mult = np.ones(len(all_recs), dtype=np.float32)

    # Apply asymmetric blend on the SF-labeled slice
    r_ak_slice = raw_y0[n_base:]
    r_sf_slice = np.clip(np.log(np.maximum(bsf_ms, 1.0) / t_base[n_base:]), -1.5, 1.5)
    # Remove global speed offset between SF and Anak on median ratio
    sf_offset = float(np.median(r_sf_slice) - np.median(r_ak_slice))
    r_sf_centered = np.clip(r_sf_slice - sf_offset, -1.5, 1.5)
    print(f"    SF median ratio offset={sf_offset:+.3f} (removed for zero-bias asymmetric blend)")

    blended_slice = np.empty_like(r_ak_slice)
    bw_slice = np.empty_like(r_ak_slice)
    c_up = c_dn = c_keep = c_eq = 0
    for i in range(len(r_ak_slice)):
        ra, rs = float(r_ak_slice[i]), float(r_sf_centered[i])
        hc = bool(had_sd[n_base + i] or had_fl[n_base + i] or flips[n_base + i] > 0)
        b_val, b_w = blend_asymmetric_ratio(ra, rs, hc)
        blended_slice[i] = b_val
        bw_slice[i] = b_w
        gap = rs - ra
        if abs(gap) < 0.25:
            c_eq += 1
        elif gap >= 0.25:
            c_up += 1
        elif hc:
            c_keep += 1
        else:
            c_dn += 1
    raw_y0[n_base:] = np.clip(blended_slice, -1.5, 1.5)
    sf_w_mult[n_base:] = bw_slice * args.blend_weight
    print(f"    Blend stats: consensus={c_eq:,} pull_up={c_up:,} pull_dn={c_dn:,} keep_anak={c_keep:,}")

    # Exact 4-regime zero-sum centering (matching P2.5g)
    is_sd = (all_recs["increment_ms"] == 0) & (all_recs["moves_to_go"] == 0)
    is_cyc = all_recs["moves_to_go"] > 0
    is_fis_short = (all_recs["increment_ms"] > 0) & (all_recs["increment_ms"] <= 100) & (all_recs["moves_to_go"] == 0)
    is_fis_long = (all_recs["increment_ms"] > 100) & (all_recs["moves_to_go"] == 0)

    y0 = np.zeros_like(raw_y0)
    for rmask, r_target_exp in [
        (is_sd, 0.85),
        (is_cyc, 0.94),
        (is_fis_short, 0.91),
        (is_fis_long, 1.22),
    ]:
        rj = float(np.log(np.mean(np.exp(raw_y0[rmask]))))
        rc = (raw_y0[rmask] - rj) * 0.90
        rr = float(np.log(np.mean(np.exp(np.clip(rc, -1.2, 1.2))))) - math.log(r_target_exp)
        y0[rmask] = np.clip(rc - rr, -1.2, 1.2)

    crisis_boost = np.where(had_sd, 1.35, 1.0)
    flip_boost = np.where(flips > 0, 1.15, 1.0)
    eff_hard = np.maximum(t_actual * 1.15, np.minimum(t_hard, t_base * 2.2) * crisis_boost * flip_boost * 0.85)
    y1 = np.clip(np.log(np.maximum(eff_hard, t_base) / t_base), 0.0, 2.0)
    y2 = np.clip(depth / 30.0, 0.0, 1.5)
    y3 = np.tanh(eval_delta / 150.0)
    y4 = crisis.astype(np.float32)
    y5 = np.ones_like(y0)
    Y = np.stack([y0, y1, y2, y3, y4, y5], axis=1).astype(np.float32)
    W = np.where(crisis, 3.0, 1.0).astype(np.float32) * sf_w_mult

    # 90/10 block split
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

    torch.manual_seed(args.seed)
    net = SweepNet(len(V22_FEATURE_INDICES), (128, 64), 6, "screlu", True).to(device)
    load_atmn_v2_into_sweepnet(args.init_bin, net)
    opt = torch.optim.AdamW(net.parameters(), lr=args.lr, weight_decay=1e-4)
    sched = torch.optim.lr_scheduler.CosineAnnealingLR(opt, T_max=args.epochs, eta_min=1e-5)

    t0 = time.perf_counter()
    best_r2 = -999.0
    best_state = None
    for ep in range(1, args.epochs + 1):
        net.train()
        perm = torch.randperm(x_tr.shape[0], device=device)
        for s in range(0, x_tr.shape[0], args.batch_size):
            idx = perm[s : s + args.batch_size]
            pred = net(x_tr[idx])
            err = F.smooth_l1_loss(pred, y_tr[idx], reduction="none", beta=0.25)
            loss = ((err * col_scale).sum(dim=1) * w_tr[idx]).mean()
            opt.zero_grad(set_to_none=True)
            loss.backward()
            opt.step()
        sched.step()
        net.eval()
        with torch.no_grad():
            p = net(x_va).cpu().numpy()[:, 0]
        r2 = float(1.0 - np.sum((p - y_va[:, 0]) ** 2) / (np.sum((y_va[:, 0] - y_va[:, 0].mean()) ** 2) + 1e-9))
        if r2 > best_r2:
            best_r2 = r2
            best_state = {k: v.detach().cpu().clone() for k, v in net.state_dict().items()}
        if ep in (2, 4, 6, args.epochs):
            print(f"  [Ep {ep:2d}/{args.epochs}] R2={r2:.4f} | exp_mean={np.exp(p).mean():.4f} std={p.std():.4f}")

    assert best_state is not None
    net.load_state_dict(best_state)
    net.eval()
    with torch.no_grad():
        pf = net(x_va).cpu().numpy()[:, 0]
    for rname, rmask in [("SD", is_sd), ("CYC", is_cyc), ("ShortFIS", is_fis_short), ("LongFIS", is_fis_long)]:
        m = rmask[is_val]
        print(f"  {rname:10s}: exp_mean={np.exp(pf[m]).mean():.4f} std={pf[m].std():.4f}")
    sz = export_atmn_v2(net.cpu(), V22_FEATURE_INDICES, Path(args.out_bin))
    print(f"[+] Exported {args.out_bin} ({sz:,} bytes) in {time.perf_counter()-t0:.1f}s (best R2={best_r2:.4f})")


if __name__ == "__main__":
    main()
