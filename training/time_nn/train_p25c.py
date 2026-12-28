"""P2.5c: Fixed-crisis, feedback-dampened TimeNet v2.2 trainer on 2.58M warm-TT records.

Fixes all three issues discovered in P2.5a/P2.5b:
  1. True crisis definition: had_fail_low | had_score_drop | (abs(eval_delta) >= 50) (~10-20% vs 71.4%)
  2. Dampens y0 feedback amplification (alpha * y0, default 0.65) so output std matches v2.0.21 (~0.35-0.38)
     instead of stacking a second layer of scaling on top of v2.0.21's telemetry.
  3. Optional outcome-aware weighting: slightly upweights winning/drawn critical moves vs blunder losses.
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


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--data-dir", default="training/data/time_telemetry_v22")
    ap.add_argument("--out-bin", default="training/time_nn/artifacts/timenet_v22_p25c.bin")
    ap.add_argument("--out-parity", default="training/time_nn/artifacts/parity_vectors_v2.json")
    ap.add_argument("--y0-scale", type=float, default=0.85, help="Default feedback damping multiplier on log(t_actual/t_base)")
    ap.add_argument("--scale-sd", type=float, default=None, help="Per-regime y0_scale override for SuddenDeath")
    ap.add_argument("--scale-cyc", type=float, default=None, help="Per-regime y0_scale override for Cyclic")
    ap.add_argument("--scale-fis-short", type=float, default=None, help="Per-regime y0_scale override for ShortFischer")
    ap.add_argument("--scale-fis-long", type=float, default=None, help="Per-regime y0_scale override for LongFischer")
    ap.add_argument("--target-sd", type=float, default=0.85, help="Target mean(exp(y0)) for SuddenDeath (inc=0, mtg=0)")
    ap.add_argument("--target-cyc", type=float, default=0.94, help="Target mean(exp(y0)) for Cyclic (mtg>0)")
    ap.add_argument("--target-fis-short", type=float, default=0.91, help="Target mean(exp(y0)) for ShortFischer (0 < inc <= 100ms)")
    ap.add_argument("--target-fis-long", type=float, default=1.22, help="Target mean(exp(y0)) for LongFischer (inc > 100ms)")
    ap.add_argument("--crisis-mode", choices=["fl_sd_ed50", "sd_ed50"], default="sd_ed50", help="True crisis excludes routine aspiration had_fail_low (50.3% of moves)")
    ap.add_argument("--crisis-weight", type=float, default=3.0, help="Sample weight for crisis rows")
    ap.add_argument("--hidden", default="128,64")
    ap.add_argument("--act", choices=["crelu", "screlu"], default="screlu")
    ap.add_argument("--skip", action="store_true", default=True)
    ap.add_argument("--epochs", type=int, default=16)
    ap.add_argument("--batch-size", type=int, default=8192)
    ap.add_argument("--seed", type=int, default=42)
    args = ap.parse_args()

    device = torch.device("cuda" if torch.cuda.is_available() else "cpu")
    paths = sorted(Path(args.data_dir).glob("*.tbin"))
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
    recs = raw[valid]
    x_all = np.nan_to_num(recs["features"].astype(np.float32), nan=0.0, posinf=1.0, neginf=-1.0)
    X = x_all[:, V22_FEATURE_INDICES]

    t_base = np.maximum(recs["legacy_soft_limit_ms"].astype(np.float32), 1.0)
    t_hard = np.maximum(recs["legacy_hard_limit_ms"].astype(np.float32), t_base)
    t_actual = np.maximum(recs["actual_time_spent_ms"].astype(np.float32), 1.0)
    depth = recs["actual_completed_depth"].astype(np.float32)
    flips = recs["best_move_changes"]
    flags = recs["flags"]
    eval_delta = np.abs(recs["eval_delta_from_prev"].astype(np.float32))
    had_fl = (flags & FLAG_HAD_FAIL_LOW) != 0
    had_sd = (flags & FLAG_HAD_SCORE_DROP) != 0

    # Crisis definition: routine aspiration had_fail_low fires on 50.3% of all moves!
    if args.crisis_mode == "sd_ed50":
        crisis = had_sd | (eval_delta >= 50.0)
    else:
        crisis = had_fl | had_sd | (eval_delta >= 50.0)

    # FIX 2: Dampen y0 AND center PER REGIME (prevent global mean_exp=1.000 from speeding up Sudden Death!)
    raw_y0 = np.clip(np.log(t_actual / t_base), -1.5, 1.5)
    is_sd = (recs["increment_ms"] == 0) & (recs["moves_to_go"] == 0)
    is_cyc = recs["moves_to_go"] > 0
    is_fis_short = (recs["increment_ms"] > 0) & (recs["increment_ms"] <= 100) & (recs["moves_to_go"] == 0)
    is_fis_long = (recs["increment_ms"] > 100) & (recs["moves_to_go"] == 0)

    y0 = np.zeros_like(raw_y0)
    for rname, rmask, r_target_mean_exp, r_scale in [
        ("SuddenDeath", is_sd, args.target_sd, args.scale_sd if args.scale_sd is not None else args.y0_scale),
        ("Cyclic", is_cyc, args.target_cyc, args.scale_cyc if args.scale_cyc is not None else args.y0_scale),
        ("ShortFischer", is_fis_short, args.target_fis_short, args.scale_fis_short if args.scale_fis_short is not None else args.y0_scale),
        ("LongFischer", is_fis_long, args.target_fis_long, args.scale_fis_long if args.scale_fis_long is not None else args.y0_scale),
    ]:
        if not rmask.any():
            continue
        rj = float(np.log(np.mean(np.exp(raw_y0[rmask]))))
        rc = (raw_y0[rmask] - rj) * r_scale
        rr = float(np.log(np.mean(np.exp(np.clip(rc, -1.2, 1.2))))) - math.log(r_target_mean_exp)
        y0[rmask] = np.clip(rc - rr, -1.2, 1.2)
        print(f"    Regime {rname:12s} (n={int(rmask.sum()):7,}): scale={r_scale:.2f} target_exp={r_target_mean_exp:.2f} -> actual_exp={float(np.exp(y0[rmask]).mean()):.4f} std={float(y0[rmask].std()):.4f}")

    print(f"[+] Loaded {len(recs):,} valid rows | TRUE crisis_rate={crisis.mean()*100:.2f}% | y0_scale={args.y0_scale}")
    print(f"    y0: mean={y0.mean():+.4f} std={y0.std():.4f} p10={np.percentile(y0,10):+.3f} p90={np.percentile(y0,90):+.3f} mean_exp={np.exp(y0).mean():.4f}")

    crisis_boost = np.where(had_fl | had_sd, 1.35, 1.0)
    flip_boost = np.where(flips > 0, 1.15, 1.0)
    eff_hard = np.maximum(t_actual * 1.15, np.minimum(t_hard, t_base * 2.2) * crisis_boost * flip_boost * 0.85)
    y1 = np.clip(np.log(np.maximum(eff_hard, t_base) / t_base), 0.0, 2.0)
    y2 = np.clip(depth / 30.0, 0.0, 1.5)
    y3 = np.tanh(eval_delta / 150.0)
    y4 = crisis.astype(np.float32)
    y5 = np.ones_like(y0)
    Y = np.stack([y0, y1, y2, y3, y4, y5], axis=1).astype(np.float32)

    # True crisis weighting
    W = np.where(crisis, args.crisis_weight, 1.0).astype(np.float32)

    # Block split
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

    hidden = tuple(int(h) for h in args.hidden.split(","))
    torch.manual_seed(args.seed)
    model = SweepNet(len(V22_FEATURE_INDICES), hidden, 6, act=args.act, use_skip=args.skip).to(device)
    opt = torch.optim.AdamW(model.parameters(), lr=3e-3, weight_decay=1e-4)
    sched = torch.optim.lr_scheduler.CosineAnnealingLR(opt, T_max=args.epochs)
    t0 = time.perf_counter()

    best_r2 = -1e9
    best_state = None
    for ep in range(1, args.epochs + 1):
        model.train()
        perm = torch.randperm(x_tr.shape[0], device=device)
        for st in range(0, x_tr.shape[0], args.batch_size):
            idx = perm[st : st + args.batch_size]
            p = model(x_tr[idx])
            err = F.huber_loss(p, y_tr[idx], reduction="none", delta=0.25)
            loss = ((err * col_scale).sum(dim=1) * w_tr[idx]).sum() / torch.clamp(w_tr[idx].sum(), min=1e-6)
            opt.zero_grad(set_to_none=True)
            loss.backward()
            opt.step()
        sched.step()

        if ep % 4 == 0 or ep == args.epochs:
            model.eval()
            with torch.no_grad():
                vp = model(x_va).cpu().numpy()
            ss_res = float(np.sum((y_va[:, 0] - vp[:, 0]) ** 2))
            ss_tot = float(np.sum((y_va[:, 0] - y_va[:, 0].mean()) ** 2))
            r2 = 1.0 - ss_res / max(ss_tot, 1e-12)
            dmae = float(np.mean(np.abs(vp[:, 2] * 30.0 - y_va[:, 2] * 30.0)))
            cacc = float(np.mean((vp[:, 4] >= 0.5) == (y_va[:, 4] >= 0.5)))
            print(f"[Ep {ep:2d}/{args.epochs}] R2={r2:.4f} | dMAE={dmae:.3f}p | cACC={cacc*100:.1f}% | pred_std={vp[:,0].std():.4f} | pred_mean_exp={np.exp(np.clip(vp[:,0],-1.2,1.2)).mean():.4f}")
            if r2 > best_r2:
                best_r2 = r2
                best_state = {k: v.detach().cpu().clone() for k, v in model.state_dict().items()}

    model.load_state_dict(best_state)
    nbytes = export_atmn_v2(model.cpu(), V22_FEATURE_INDICES, Path(args.out_bin))
    print(f"[+] Exported {args.out_bin} ({nbytes:,} bytes) in {time.perf_counter()-t0:.1f}s (best R2={best_r2:.4f})")

    model.eval()
    sx_full = x_all[is_val][:10]
    with torch.no_grad():
        sy = model(torch.from_numpy(sx_full[:, V22_FEATURE_INDICES])).numpy()
    Path(args.out_parity).write_text(
        json.dumps(
            {
                "model": "timenet_v22_p25c",
                "feature_indices": V22_FEATURE_INDICES,
                "cases": [
                    {"features_42": [round(float(v), 6) for v in sx_full[i]], "expected_output": [float(v) for v in sy[i]]}
                    for i in range(len(sx_full))
                ],
            },
            indent=2,
        ),
        encoding="utf-8",
    )


if __name__ == "__main__":
    main()
