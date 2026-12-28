"""Phase 2.6 — Counterfactual Stockfish-Guided Fine-Tuning for TimeNet v2.2.

Starts from the P2.5g ATMN v2 checkpoint (128x64-skip-screlu, 40 features, 6 heads)
and fine-tunes jointly on:
  1. The full 2.58M-row v2.2 warm-TT telemetry dataset (prevents forgetting across
     all 5 regimes and SMP thread counts).
  2. The verified 1-to-1 warm-TT counterfactual Stockfish shards from
     `run_counterfactual_p26.py`:
       - RECOVERED (gap_cp >= min_gap_cp): nudges y0 UP by log(target_mult) in [1.15x, 1.50x]
       - EASY_MATCH (<= 15 cp & stable at 55% nodes): nudges y0 DOWN by log(easy_mult) (~0.88x)
       - BEYOND_HORIZON / NORMAL: untouched (do not chase tactics beyond Anak's horizon)

Preserves strict zero-sum per-regime exp_mean centering across all 4 regimes
(SuddenDeath, Cyclic, ShortFischer, LongFischer).
"""

from __future__ import annotations

import argparse
import math
import struct
import time
from pathlib import Path

import numpy as np
import torch
import torch.nn.functional as F

from run_v22_sweep import (
    EXPECTED_BYTES,
    FLAG_FILTERED_OUT,
    FLAG_HAD_SCORE_DROP,
    RECORD_V22_DTYPE,
    V22_FEATURE_INDICES,
    SweepNet,
    export_atmn_v2,
)

LABEL_NORMAL = 0
LABEL_EASY_MATCH = 1
LABEL_RECOVERED = 2
LABEL_BEYOND_HORIZON = 3


def load_atmn_v2_into_sweepnet(bin_path: str, net: SweepNet) -> None:
    """Loads exported ATMN v2 weights/biases (+ LinearSkip) directly into a matching SweepNet."""
    data = Path(bin_path).read_bytes()
    off = 0
    magic, ver = struct.unpack_from("<II", data, off)
    off += 8
    assert magic == 0x4E4D5441 and ver == 2, f"Expected ATMN v2, got magic=0x{magic:X} ver={ver}"
    flags, = struct.unpack_from("<I", data, off)
    off += 4
    has_skip = bool(flags & 2)
    nf, = struct.unpack_from("<I", data, off)
    off += 4
    off += 4 * nf  # feature indices
    nl, = struct.unpack_from("<I", data, off)
    off += 4
    lsz = list(struct.unpack_from(f"<{nl + 1}I", data, off))
    off += 4 * (nl + 1)

    with torch.no_grad():
        for i, lin in enumerate(net.linear_layers()):
            cin, cout = lsz[i], lsz[i + 1]
            w = np.frombuffer(data, dtype="<f4", count=cin * cout, offset=off).reshape(cout, cin).copy()
            off += 4 * cin * cout
            b = np.frombuffer(data, dtype="<f4", count=cout, offset=off).copy()
            off += 4 * cout
            lin.weight.copy_(torch.from_numpy(w))
            lin.bias.copy_(torch.from_numpy(b))

        if has_skip and net.skip is not None:
            cin, cout = lsz[0], lsz[-1]
            ws = np.frombuffer(data, dtype="<f4", count=cin * cout, offset=off).reshape(cout, cin).copy()
            off += 4 * cin * cout
            bs = np.frombuffer(data, dtype="<f4", count=cout, offset=off).copy()
            off += 4 * cout
            net.skip.weight.copy_(torch.from_numpy(ws))
            net.skip.bias.copy_(torch.from_numpy(bs))

    assert off == len(data), f"Byte offset mismatch: {off} != {len(data)}"


def build_targets_and_features(
    recs: np.ndarray,
    y0_scale: float,
    target_sd: float,
    target_cyc: float,
    target_fis_short: float,
    target_fis_long: float,
    cf_labels: np.ndarray | None = None,
    cf_gaps: np.ndarray | None = None,
    cf_mults: np.ndarray | None = None,
    min_gap_cp: int = 35,
    easy_mult: float = 0.88,
    rec_boost_scale: float = 1.0,
) -> tuple[np.ndarray, np.ndarray, np.ndarray, dict[str, np.ndarray]]:
    x_all = np.nan_to_num(recs["features"].astype(np.float32), nan=0.0, posinf=1.0, neginf=-1.0)
    X = x_all[:, V22_FEATURE_INDICES]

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

    # Apply counterfactual Stockfish nudges BEFORE per-regime zero-sum centering
    if cf_labels is not None and cf_gaps is not None and cf_mults is not None:
        is_rec = (cf_labels == LABEL_RECOVERED) & (cf_gaps >= min_gap_cp)
        is_easy = cf_labels == LABEL_EASY_MATCH
        # Apply gentle capped multiplicative nudge
        if is_rec.any():
            nudge_up = np.log(np.clip(cf_mults[is_rec], 1.15, 1.50)) * rec_boost_scale
            raw_y0[is_rec] = np.clip(raw_y0[is_rec] + nudge_up, -1.5, 1.5)
        if is_easy.any():
            raw_y0[is_easy] = np.clip(raw_y0[is_easy] + math.log(easy_mult), -1.5, 1.5)

    is_sd = (recs["increment_ms"] == 0) & (recs["moves_to_go"] == 0)
    is_cyc = recs["moves_to_go"] > 0
    is_fis_short = (recs["increment_ms"] > 0) & (recs["increment_ms"] <= 100) & (recs["moves_to_go"] == 0)
    is_fis_long = (recs["increment_ms"] > 100) & (recs["moves_to_go"] == 0)

    y0 = np.zeros_like(raw_y0)
    for rmask, r_target_mean_exp in [
        (is_sd, target_sd),
        (is_cyc, target_cyc),
        (is_fis_short, target_fis_short),
        (is_fis_long, target_fis_long),
    ]:
        if not rmask.any():
            continue
        rj = float(np.log(np.mean(np.exp(raw_y0[rmask]))))
        rc = (raw_y0[rmask] - rj) * y0_scale
        rr = float(np.log(np.mean(np.exp(np.clip(rc, -1.2, 1.2))))) - math.log(r_target_mean_exp)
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

    masks = {
        "SD": is_sd,
        "CYC": is_cyc,
        "ShortFIS": is_fis_short,
        "LongFIS": is_fis_long,
    }
    return X, Y, crisis, masks


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--base-dir", default="training/data/time_telemetry_v22")
    ap.add_argument("--cf-dir", default="training/data/cf_p26")
    ap.add_argument("--init-bin", default="training/time_nn/artifacts/timenet_v22_p25g.bin")
    ap.add_argument("--out-bin", default="training/time_nn/artifacts/timenet_v22_p26.bin")
    ap.add_argument("--y0-scale", type=float, default=0.90)
    ap.add_argument("--target-sd", type=float, default=0.89)
    ap.add_argument("--target-cyc", type=float, default=0.94)
    ap.add_argument("--target-fis-short", type=float, default=0.91)
    ap.add_argument("--target-fis-long", type=float, default=1.22)
    ap.add_argument("--min-gap-cp", type=int, default=35)
    ap.add_argument("--easy-mult", type=float, default=0.88)
    ap.add_argument("--rec-boost-scale", type=float, default=1.0)
    ap.add_argument("--rec-weight", type=float, default=20.0)
    ap.add_argument("--easy-weight", type=float, default=3.0)
    ap.add_argument("--epochs", type=int, default=8)
    ap.add_argument("--lr", type=float, default=4e-4)
    ap.add_argument("--batch-size", type=int, default=8192)
    ap.add_argument("--seed", type=int, default=42)
    args = ap.parse_args()

    device = torch.device("cuda" if torch.cuda.is_available() else "cpu")

    # 1. Load base 2.58M warm-TT dataset
    base_paths = sorted(Path(args.base_dir).glob("*.tbin"))
    base_chunks = [
        np.fromfile(p, dtype=RECORD_V22_DTYPE, count=p.stat().st_size // EXPECTED_BYTES)
        for p in base_paths
        if p.stat().st_size >= EXPECTED_BYTES
    ]
    base_raw = np.concatenate(base_chunks)
    base_valid = (
        ((base_raw["flags"] & FLAG_FILTERED_OUT) == 0)
        & (base_raw["legacy_soft_limit_ms"] > 0)
        & (base_raw["actual_completed_depth"] > 0)
    )
    base_recs = base_raw[base_valid]

    # 2. Load verified counterfactual .npz shards
    cf_paths = sorted(Path(args.cf_dir).glob("cf_shard_*.npz"))
    assert cf_paths, f"No cf_shard_*.npz files found in {args.cf_dir}"
    cf_recs_l, cf_lbls_l, cf_gaps_l, cf_mults_l = [], [], [], []
    for p in cf_paths:
        z = np.load(p)
        cf_recs_l.append(z["records"])
        cf_lbls_l.append(z["labels"])
        cf_gaps_l.append(z["gap_cp"])
        cf_mults_l.append(z["target_mult"])
    cf_raw = np.concatenate(cf_recs_l)
    cf_lbls_raw = np.concatenate(cf_lbls_l)
    cf_gaps_raw = np.concatenate(cf_gaps_l)
    cf_mults_raw = np.concatenate(cf_mults_l)

    cf_valid = (
        ((cf_raw["flags"] & FLAG_FILTERED_OUT) == 0)
        & (cf_raw["legacy_soft_limit_ms"] > 0)
        & (cf_raw["actual_completed_depth"] > 0)
    )
    cf_recs = cf_raw[cf_valid]
    cf_lbls = cf_lbls_raw[cf_valid]
    cf_gaps = cf_gaps_raw[cf_valid]
    cf_mults = cf_mults_raw[cf_valid]

    n_rec = int(((cf_lbls == LABEL_RECOVERED) & (cf_gaps >= args.min_gap_cp)).sum())
    n_easy = int((cf_lbls == LABEL_EASY_MATCH).sum())
    n_bey = int((cf_lbls == LABEL_BEYOND_HORIZON).sum())
    print(
        f"[+] Base: {len(base_recs):,} valid | CF: {len(cf_recs):,} valid "
        f"(RECOVERED>={args.min_gap_cp}cp={n_rec:,} [{n_rec/len(cf_recs)*100:.2f}%], "
        f"EASY={n_easy:,} [{n_easy/len(cf_recs)*100:.1f}%], BEYOND={n_bey:,})"
    )

    # 3. Combine records & build zero-sum per-regime targets
    all_recs = np.concatenate([base_recs, cf_recs])
    all_lbls = np.concatenate([np.full(len(base_recs), LABEL_NORMAL, dtype=np.uint8), cf_lbls])
    all_gaps = np.concatenate([np.zeros(len(base_recs), dtype=np.int16), cf_gaps])
    all_mults = np.concatenate([np.ones(len(base_recs), dtype=np.float32), cf_mults])
    is_cf = np.zeros(len(all_recs), dtype=bool)
    is_cf[len(base_recs):] = True

    X, Y, crisis, rmasks = build_targets_and_features(
        all_recs,
        y0_scale=args.y0_scale,
        target_sd=args.target_sd,
        target_cyc=args.target_cyc,
        target_fis_short=args.target_fis_short,
        target_fis_long=args.target_fis_long,
        cf_labels=all_lbls,
        cf_gaps=all_gaps,
        cf_mults=all_mults,
        min_gap_cp=args.min_gap_cp,
        easy_mult=args.easy_mult,
        rec_boost_scale=args.rec_boost_scale,
    )

    # Weights: base crisis=3.0; CF RECOVERED=rec_weight; CF EASY=easy_weight; CF other=2.0
    W = np.where(crisis, 3.0, 1.0).astype(np.float32)
    W[is_cf] = 2.0
    W[is_cf & (all_lbls == LABEL_EASY_MATCH)] = args.easy_weight
    W[is_cf & (all_lbls == LABEL_RECOVERED) & (all_gaps >= args.min_gap_cp)] = args.rec_weight

    # Block split (10% val across BOTH base and CF)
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
    print(f"[+] Initialized from {args.init_bin}")

    # Measure BEFORE fine-tune on CF val slices
    va_cf_rec = is_cf[is_val] & (all_lbls[is_val] == LABEL_RECOVERED) & (all_gaps[is_val] >= args.min_gap_cp)
    va_cf_easy = is_cf[is_val] & (all_lbls[is_val] == LABEL_EASY_MATCH)
    with torch.no_grad():
        p0 = net(x_va).cpu().numpy()[:, 0]
        print(
            f"  [Init P2.5g] all_exp={np.exp(p0).mean():.4f} std={p0.std():.4f} | "
            f"CF_REC_exp={np.exp(p0[va_cf_rec]).mean():.4f} (n={va_cf_rec.sum()}) | "
            f"CF_EASY_exp={np.exp(p0[va_cf_easy]).mean():.4f} (n={va_cf_easy.sum()})"
        )

    opt = torch.optim.AdamW(net.parameters(), lr=args.lr, weight_decay=1e-4)
    sched = torch.optim.lr_scheduler.CosineAnnealingLR(opt, T_max=args.epochs, eta_min=1e-5)

    t0 = time.perf_counter()
    n_tr = x_tr.shape[0]
    best_r2 = -999.0
    best_state = None

    for ep in range(1, args.epochs + 1):
        net.train()
        perm = torch.randperm(n_tr, device=device)
        for s in range(0, n_tr, args.batch_size):
            idx = perm[s : s + args.batch_size]
            xb, yb, wb = x_tr[idx], y_tr[idx], w_tr[idx]
            pred = net(xb)
            err = F.smooth_l1_loss(pred, yb, reduction="none", beta=0.25)
            loss = (err * col_scale).sum(dim=1)
            loss = (loss * wb).mean()
            opt.zero_grad(set_to_none=True)
            loss.backward()
            opt.step()
        sched.step()

        net.eval()
        with torch.no_grad():
            p = net(x_va).cpu().numpy()
        r2 = float(1.0 - np.sum((p[:, 0] - y_va[:, 0]) ** 2) / (np.sum((y_va[:, 0] - y_va[:, 0].mean()) ** 2) + 1e-9))
        if r2 > best_r2:
            best_r2 = r2
            best_state = {k: v.detach().cpu().clone() for k, v in net.state_dict().items()}
        if ep in (2, 4, 6, args.epochs):
            print(
                f"  [Ep {ep:2d}/{args.epochs}] R2={r2:.4f} | all_exp={np.exp(p[:,0]).mean():.4f} std={p[:,0].std():.4f} | "
                f"CF_REC_exp={np.exp(p[va_cf_rec,0]).mean():.4f} | CF_EASY_exp={np.exp(p[va_cf_easy,0]).mean():.4f}"
            )

    assert best_state is not None
    net.load_state_dict(best_state)
    net.eval()
    with torch.no_grad():
        pf = net(x_va).cpu().numpy()[:, 0]
    print("\n=== PER-REGIME VALIDATION SUMMARY (P2.6) ===")
    for rname, rmask in rmasks.items():
        m = rmask[is_val]
        if m.any():
            print(f"  {rname:10s}: exp_mean={np.exp(pf[m]).mean():.4f} std={pf[m].std():.4f} p10={np.percentile(pf[m],10):+.3f} p90={np.percentile(pf[m],90):+.3f}")

    sz = export_atmn_v2(net, V22_FEATURE_INDICES, Path(args.out_bin))
    print(f"[+] Exported {args.out_bin} ({sz:,} bytes) in {time.perf_counter() - t0:.1f}s (best R2={best_r2:.4f})")


if __name__ == "__main__":
    main()
