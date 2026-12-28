"""Stage 2 (P2.7) — 4-Head Regime-MoE TimeNet (ATMN v3) Trainer.

Shared trunk (40 -> 128 -> 64, SCReLU) learns universal chess complexity across
all 2.58M warm-TT positions, while 4 independent regime heads + 4 independent
linear skips eliminate cross-regime gradient conflict:
  - Regime 0: ShortFischer (0 < inc <= 100ms) -> target_exp=0.91, scale=0.85
  - Regime 1: LongFischer  (inc > 100ms)      -> target_exp=1.22, scale=0.85
  - Regime 2: SuddenDeath  (inc == 0, mtg=0)  -> target_exp=0.89, scale=0.80
  - Regime 3: Cyclic       (mtg > 0)          -> target_exp=0.95, scale=0.65

Exports ATMN v3 binary (~64.5 KB, 0 extra inference FLOPs vs ATMN v2).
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

from run_v22_sweep import (
    EXPECTED_BYTES,
    FLAG_FILTERED_OUT,
    FLAG_HAD_SCORE_DROP,
    RECORD_V22_DTYPE,
    V22_FEATURE_INDICES,
    SCReLU,
)

ATMN_MAGIC = 0x4E4D5441
ATMN_VERSION_V3 = 3
FLAG_SCRELU = 1 << 0
FLAG_LINEAR_SKIP = 1 << 1
NUM_REGIMES = 4
REGIME_NAMES = ["ShortFischer", "LongFischer", "SuddenDeath", "Cyclic"]


class RegimeMoENet(nn.Module):
    def __init__(self, in_features: int, h1: int = 128, h2: int = 64, out_features: int = 6, num_regimes: int = 4) -> None:
        super().__init__()
        self.in_features = in_features
        self.layer_sizes = [in_features, h1, h2, out_features]
        self.num_regimes = num_regimes
        self.trunk1 = nn.Linear(in_features, h1)
        self.trunk2 = nn.Linear(h1, h2)
        self.act = SCReLU()
        self.heads = nn.ModuleList([nn.Linear(h2, out_features) for _ in range(num_regimes)])
        self.skips = nn.ModuleList([nn.Linear(in_features, out_features) for _ in range(num_regimes)])

    def forward_single_regime(self, x: torch.Tensor, regime_id: int) -> torch.Tensor:
        z = self.act(self.trunk1(x))
        z = self.act(self.trunk2(z))
        return self.heads[regime_id](z) + self.skips[regime_id](x)

    def forward(self, x: torch.Tensor, regime_ids: torch.Tensor) -> torch.Tensor:
        z = self.act(self.trunk1(x))
        z = self.act(self.trunk2(z))
        out = torch.empty((x.shape[0], self.layer_sizes[-1]), device=x.device, dtype=x.dtype)
        for r in range(self.num_regimes):
            m = regime_ids == r
            if m.any():
                out[m] = self.heads[r](z[m]) + self.skips[r](x[m])
        return out


def export_atmn_v3(net: RegimeMoENet, feature_indices: list[int], out_path: Path) -> int:
    out_path.parent.mkdir(parents=True, exist_ok=True)
    flags = FLAG_SCRELU | FLAG_LINEAR_SKIP
    buf = bytearray()
    buf += struct.pack("<IIII", ATMN_MAGIC, ATMN_VERSION_V3, flags, len(feature_indices))
    buf += struct.pack(f"<{len(feature_indices)}I", *feature_indices)
    buf += struct.pack("<II", net.num_regimes, len(net.layer_sizes) - 1)
    buf += struct.pack(f"<{len(net.layer_sizes)}I", *net.layer_sizes)

    def write_lin(lin: nn.Linear) -> None:
        buf.extend(lin.weight.detach().cpu().numpy().astype("<f4").ravel().tobytes())
        buf.extend(lin.bias.detach().cpu().numpy().astype("<f4").ravel().tobytes())

    # Shared trunk
    write_lin(net.trunk1)
    write_lin(net.trunk2)
    # 4 regime heads
    for h in net.heads:
        write_lin(h)
    # 4 regime linear skips
    for s in net.skips:
        write_lin(s)

    out_path.write_bytes(buf)
    return len(buf)


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--data-dir", default="training/data/time_telemetry_v22")
    ap.add_argument("--out-bin", default="training/time_nn/artifacts/timenet_v3_p27.bin")
    ap.add_argument("--out-parity", default="training/time_nn/artifacts/parity_vectors_v2.json")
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
    had_sd = (flags & FLAG_HAD_SCORE_DROP) != 0
    crisis = had_sd | (eval_delta >= 50.0)

    # Exact same regime routing as TimeManager.GetRegimeId(inc, mtg)
    inc = recs["increment_ms"]
    mtg = recs["moves_to_go"]
    regime_id = np.zeros(len(recs), dtype=np.int64)
    regime_id[mtg > 0] = 3
    regime_id[(mtg == 0) & (inc == 0)] = 2
    regime_id[(mtg == 0) & (inc > 100)] = 1
    # remainder (mtg == 0 & 0 < inc <= 100) stays 0

    regime_cfg = [
        (0, "ShortFischer", 0.91, 0.85),
        (1, "LongFischer", 1.22, 0.85),
        (2, "SuddenDeath", 0.89, 0.80),
        (3, "Cyclic", 0.95, 0.65),
    ]

    raw_y0 = np.clip(np.log(t_actual / t_base), -1.5, 1.5)
    y0 = np.zeros_like(raw_y0)
    for rid, rname, r_target_exp, r_scale in regime_cfg:
        rmask = regime_id == rid
        rj = float(np.log(np.mean(np.exp(raw_y0[rmask]))))
        rc = (raw_y0[rmask] - rj) * r_scale
        rr = float(np.log(np.mean(np.exp(np.clip(rc, -1.2, 1.2))))) - math.log(r_target_exp)
        y0[rmask] = np.clip(rc - rr, -1.2, 1.2)
        print(f"    Regime {rid} {rname:12s} (n={int(rmask.sum()):7,}): scale={r_scale:.2f} target={r_target_exp:.2f} -> actual_exp={float(np.exp(y0[rmask]).mean()):.4f} std={float(y0[rmask].std()):.4f}")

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

    # Block split (10% val)
    bs = 128
    nb = max(1, math.ceil(len(X) / bs))
    rng = np.random.default_rng(args.seed)
    bids = np.arange(nb)
    rng.shuffle(bids)
    val_set = set(bids[: max(1, int(round(nb * 0.10)))].tolist())
    is_val = np.array([(i // bs) in val_set for i in range(len(X))], dtype=bool)

    x_tr = torch.from_numpy(X[~is_val]).to(device)
    r_tr = torch.from_numpy(regime_id[~is_val]).to(device)
    y_tr = torch.from_numpy(Y[~is_val]).to(device)
    w_tr = torch.from_numpy(W[~is_val]).to(device)

    x_va = torch.from_numpy(X[is_val]).to(device)
    r_va = torch.from_numpy(regime_id[is_val]).to(device)
    y_va = Y[is_val]
    r_va_np = regime_id[is_val]

    col_scale = torch.tensor([1.0, 0.75, 2.0, 0.75, 0.5, 0.25], device=device)

    torch.manual_seed(args.seed)
    net = RegimeMoENet(len(V22_FEATURE_INDICES), 128, 64, 6, NUM_REGIMES).to(device)
    opt = torch.optim.AdamW(net.parameters(), lr=2.5e-3, weight_decay=1e-4)
    sched = torch.optim.lr_scheduler.CosineAnnealingLR(opt, T_max=args.epochs, eta_min=1e-4)

    t0 = time.perf_counter()
    n_tr = x_tr.shape[0]
    best_r2 = -999.0
    best_state = None

    for ep in range(1, args.epochs + 1):
        net.train()
        perm = torch.randperm(n_tr, device=device)
        for s in range(0, n_tr, args.batch_size):
            idx = perm[s : s + args.batch_size]
            pred = net(x_tr[idx], r_tr[idx])
            err = F.smooth_l1_loss(pred, y_tr[idx], reduction="none", beta=0.25)
            loss = ((err * col_scale).sum(dim=1) * w_tr[idx]).mean()
            opt.zero_grad(set_to_none=True)
            loss.backward()
            opt.step()
        sched.step()

        net.eval()
        with torch.no_grad():
            vp = net(x_va, r_va).cpu().numpy()
        r2 = float(1.0 - np.sum((vp[:, 0] - y_va[:, 0]) ** 2) / (np.sum((y_va[:, 0] - y_va[:, 0].mean()) ** 2) + 1e-9))
        if r2 > best_r2:
            best_r2 = r2
            best_state = {k: v.detach().cpu().clone() for k, v in net.state_dict().items()}
        if ep in (4, 8, 12, args.epochs):
            dmae = float(np.mean(np.abs(vp[:, 2] * 30.0 - y_va[:, 2] * 30.0)))
            cacc = float(np.mean((vp[:, 4] >= 0.5) == (y_va[:, 4] >= 0.5)))
            print(f"[Ep {ep:2d}/{args.epochs}] R2={r2:.4f} | dMAE={dmae:.3f}p | cACC={cacc*100:.1f}% | pred_std={vp[:,0].std():.4f}")

    assert best_state is not None
    net.load_state_dict(best_state)
    net.eval()
    with torch.no_grad():
        pf = net(x_va, r_va).cpu().numpy()[:, 0]
    print("\n=== ATMN v3 (4-HEAD REGIME-MOE) PER-REGIME VALIDATION ===")
    for rid, rname, _, _ in regime_cfg:
        m = r_va_np == rid
        yr = pf[m]
        r2_r = float(1.0 - np.sum((yr - y_va[m, 0]) ** 2) / (np.sum((y_va[m, 0] - y_va[m, 0].mean()) ** 2) + 1e-9))
        print(f"  Regime {rid} {rname:12s}: R2={r2_r:.4f} | exp_mean={np.exp(yr).mean():.4f} std={yr.std():.4f} p10={np.percentile(yr,10):+.3f} p90={np.percentile(yr,90):+.3f}")

    sz = export_atmn_v3(net.cpu(), V22_FEATURE_INDICES, Path(args.out_bin))
    print(f"[+] Exported {args.out_bin} ({sz:,} bytes) in {time.perf_counter() - t0:.1f}s (best R2={best_r2:.4f})")

    # Export parity test vectors (for regime 0 default + explicit regime_id check)
    sx_full = x_all[is_val][:10]
    sr_ids = r_va_np[:10]
    cases = []
    with torch.no_grad():
        for i in range(len(sx_full)):
            rid = int(sr_ids[i])
            y_out = net.forward_single_regime(torch.from_numpy(sx_full[i, V22_FEATURE_INDICES])[None, :], rid).numpy()[0]
            y_r0 = net.forward_single_regime(torch.from_numpy(sx_full[i, V22_FEATURE_INDICES])[None, :], 0).numpy()[0]
            cases.append(
                {
                    "features_42": [round(float(v), 6) for v in sx_full[i]],
                    "regime_id": rid,
                    "expected_output": [float(v) for v in y_r0],
                    "expected_output_regime": [float(v) for v in y_out],
                }
            )
    Path(args.out_parity).write_text(
        json.dumps({"model": "timenet_v3_p27_moe", "feature_indices": V22_FEATURE_INDICES, "cases": cases}, indent=2),
        encoding="utf-8",
    )
    print(f"[+] Updated {args.out_parity}")


if __name__ == "__main__":
    main()
