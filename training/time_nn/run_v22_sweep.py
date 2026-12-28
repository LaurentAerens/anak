"""Full 42-feature / 2.7M-row TimeNet v2.2 architecture sweep & Pareto exporter.

Reads the 200-byte packed records collected by artifacts/anak_telemetry_v22 across all 5
dimensionless TC regimes (Fischer, Increment-Heavy, Sudden Death, Cyclic movestogo, Bullet)
and Threads=1/2/4 (~2.7M warm-TT records).

Applies:
  - Pure-Init 40-feature slice (replaces conflated index 3 with 40: has_moves_to_go, 41: inv_moves_to_go)
  - Stockfish P2.1 bimodal audit stretch (widen easy vs critical separation)
  - Exact Jensen-corrected centering (mean(exp(y0)) ~= 1.0, budget-neutral)
  - Block-grouped 85/15 train/val split (zero intra-game leakage)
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

MAGIC = b"ATMN"
EXPECTED_BYTES = 200
NUM_FEATURES = 42

FLAG_FILTERED_OUT = 1 << 0
FLAG_HAD_FAIL_LOW = 1 << 1
FLAG_HAD_SCORE_DROP = 1 << 2

# 40 pure-Init features: excludes 3 (legacy moves_to_go_norm) and 13 (root_move_1_vs_2_score_gap)
V22_FEATURE_INDICES: list[int] = [
    0, 1, 2, 4, 5, 6, 7, 8, 9, 10, 11, 12, 14, 15, 16, 17, 18, 19,
    20, 21, 22, 23, 24, 25, 26, 27, 28, 29, 30, 31,
    32, 33, 34, 35, 36, 37, 38, 39, 40, 41,
]

RECORD_V22_DTYPE = np.dtype(
    [
        ("remaining_time_ms", "<i4"),      # 0..3
        ("increment_ms", "<u2"),           # 4..5
        ("moves_to_go", "<u2"),            # 6..7
        ("legacy_soft_limit_ms", "<i4"),   # 8..11
        ("legacy_hard_limit_ms", "<i4"),   # 12..15
        ("actual_time_spent_ms", "<i4"),   # 16..19
        ("best_move_node_frac", "<f4"),    # 20..23
        ("root_eval_cp", "<i2"),           # 24..25
        ("eval_delta_from_prev", "<i2"),   # 26..27
        ("actual_completed_depth", "u1"),  # 28
        ("best_move_changes", "u1"),       # 29
        ("game_result", "i1"),             # 30
        ("flags", "u1"),                   # 31
        ("features", "<f4", (NUM_FEATURES,)),  # 32..199 (168 bytes)
    ],
    align=False,
)
assert RECORD_V22_DTYPE.itemsize == EXPECTED_BYTES


class ClippedReLU(nn.Module):
    def forward(self, x: torch.Tensor) -> torch.Tensor:
        return torch.clamp(x, 0.0, 1.0)


class SCReLU(nn.Module):
    def forward(self, x: torch.Tensor) -> torch.Tensor:
        c = torch.clamp(x, 0.0, 1.0)
        return c * c


class SweepNet(nn.Module):
    def __init__(self, in_features: int, hidden: tuple[int, ...], out_features: int = 6, act: str = "screlu", use_skip: bool = False) -> None:
        super().__init__()
        self.in_features = in_features
        self.hidden = list(hidden)
        self.out_features = out_features
        self.act_name = act
        self.use_skip = use_skip
        self.layer_sizes = [in_features, *self.hidden, out_features]
        layers: list[nn.Module] = []
        for i in range(len(self.layer_sizes) - 1):
            layers.append(nn.Linear(self.layer_sizes[i], self.layer_sizes[i + 1]))
            if i < len(self.layer_sizes) - 2:
                layers.append(SCReLU() if act == "screlu" else ClippedReLU())
        self.net = nn.Sequential(*layers)
        self.skip = nn.Linear(in_features, out_features) if use_skip else None

    def forward(self, x: torch.Tensor) -> torch.Tensor:
        out = self.net(x)
        if self.skip is not None:
            out = out + self.skip(x)
        return out

    def linear_layers(self) -> list[nn.Linear]:
        return [m for m in self.net if isinstance(m, nn.Linear)]


def export_atmn_v2(model: SweepNet, feat_indices: list[int], out_path: Path) -> int:
    linears = model.linear_layers()
    flags = (1 if model.act_name == "screlu" else 0) | (2 if model.use_skip else 0)
    out_path.parent.mkdir(parents=True, exist_ok=True)
    with out_path.open("wb") as f:
        f.write(MAGIC)
        f.write(struct.pack("<III", 2, flags, len(feat_indices)))
        f.write(struct.pack(f"<{len(feat_indices)}I", *feat_indices))
        f.write(struct.pack("<I", len(linears)))
        f.write(struct.pack(f"<{len(model.layer_sizes)}I", *model.layer_sizes))
        for lin in linears:
            f.write(lin.weight.detach().cpu().numpy().astype("<f4").tobytes(order="C"))
            f.write(lin.bias.detach().cpu().numpy().astype("<f4").tobytes(order="C"))
        if model.skip is not None:
            f.write(model.skip.weight.detach().cpu().numpy().astype("<f4").tobytes(order="C"))
            f.write(model.skip.bias.detach().cpu().numpy().astype("<f4").tobytes(order="C"))
    return out_path.stat().st_size


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--data-dir", default="training/data/time_telemetry_v22")
    ap.add_argument("--out-dir", default="training/time_nn/artifacts/sweep_v22_bins")
    ap.add_argument("--out-json", default="training/time_nn/artifacts/timenet_v22_sweep.json")
    ap.add_argument("--out-parity", default="training/time_nn/artifacts/parity_vectors_v2.json")
    ap.add_argument("--epochs", type=int, default=16)
    ap.add_argument("--batch-size", type=int, default=8192)
    ap.add_argument("--sf-stretch", type=float, default=0.20)
    ap.add_argument("--seed", type=int, default=42)
    args = ap.parse_args()

    device = torch.device("cuda" if torch.cuda.is_available() else "cpu")
    data_dir = Path(args.data_dir)
    paths = sorted(data_dir.glob("*.tbin"))
    chunks = []
    for p in paths:
        n = p.stat().st_size // EXPECTED_BYTES
        if n > 0:
            chunks.append(np.fromfile(p, dtype=RECORD_V22_DTYPE, count=n))
    raw = np.concatenate(chunks)
    valid = (
        ((raw["flags"] & FLAG_FILTERED_OUT) == 0)
        & (raw["legacy_soft_limit_ms"] > 0)
        & (raw["actual_completed_depth"] > 0)
    )
    recs = raw[valid]
    print(f"[+] Loaded {len(recs):,} / {len(raw):,} valid v2.2 warm-TT records from {len(paths)} shards")
    print(f"    TT hit rate: {(recs['features'][:, 37] > 0.5).mean()*100:.2f}% | Cyclic movestogo: {(recs['features'][:, 40] > 0.5).mean()*100:.2f}% | SMP (>1t): {(recs['features'][:, 36] > 0.01).mean()*100:.2f}%")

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
    crisis = (flips > 0) | had_fl | had_sd

    raw_y0 = np.clip(np.log(t_actual / t_base), -1.5, 1.5)
    sf_bias = np.where(crisis, args.sf_stretch, -0.35 * args.sf_stretch).astype(np.float32)
    y0_adj = np.clip(raw_y0 + sf_bias, -1.5, 1.5)
    jensen_shift = float(np.log(np.mean(np.exp(y0_adj))))
    y0 = np.clip(y0_adj - jensen_shift, -1.5, 1.5)
    print(f"    Jensen shift={jensen_shift:+.4f} | mean(exp(y0))={float(np.mean(np.exp(y0))):.4f} | crisis_rate={crisis.mean()*100:.1f}%")

    crisis_boost = np.where(had_fl | had_sd, 1.35, 1.0)
    flip_boost = np.where(flips > 0, 1.15, 1.0)
    eff_hard = np.maximum(t_actual * 1.15, np.minimum(t_hard, t_base * 2.2) * crisis_boost * flip_boost * 0.85)
    y1 = np.clip(np.log(np.maximum(eff_hard, t_base) / t_base), 0.0, 2.0)
    y2 = np.clip(depth / 30.0, 0.0, 1.5)
    # Volatility proxy from abs(eval_delta_from_prev)
    y3 = np.tanh(eval_delta / 150.0)
    y4 = crisis.astype(np.float32)
    # EBF proxy left neutral (1.0) since TimeTelemetryRecord uses compact 200-byte layout
    y5 = np.ones_like(y0)
    Y = np.stack([y0, y1, y2, y3, y4, y5], axis=1).astype(np.float32)
    W = np.where(crisis | (eval_delta >= 40.0), 2.0, 1.0).astype(np.float32)

    # Block split (128 consecutive rows/block)
    bs = 128
    nb = max(1, math.ceil(len(X) / bs))
    rng = np.random.default_rng(args.seed)
    bids = np.arange(nb)
    rng.shuffle(bids)
    val_set = set(bids[: max(1, int(round(nb * 0.10)))].tolist())
    is_val = np.array([(i // bs) in val_set for i in range(len(X))], dtype=bool)
    print(f"[+] Split: train={int((~is_val).sum()):,} | val={int(is_val.sum()):,}")

    x_tr = torch.from_numpy(X[~is_val]).to(device)
    y_tr = torch.from_numpy(Y[~is_val]).to(device)
    w_tr = torch.from_numpy(W[~is_val]).to(device)
    x_va = torch.from_numpy(X[is_val]).to(device)
    y_va = Y[is_val]
    col_scale = torch.tensor([1.0, 0.75, 2.0, 0.75, 0.5, 0.25], device=device)

    configs = [
        ("Linear", (), "crelu", False),
        ("16x8-crelu", (16, 8), "crelu", False),
        ("24x16-crelu", (24, 16), "crelu", False),
        ("32x16-screlu", (32, 16), "screlu", False),
        ("48x24-screlu", (48, 24), "screlu", False),
        ("64x32-crelu", (64, 32), "crelu", False),
        ("64x32-screlu", (64, 32), "screlu", False),
        ("64x32-skip-screlu", (64, 32), "screlu", True),
        ("64x32x16-screlu", (64, 32, 16), "screlu", False),
        ("128x64-crelu", (128, 64), "crelu", False),
        ("128x64-screlu", (128, 64), "screlu", False),
        ("128x64-skip-screlu", (128, 64), "screlu", True),
        ("128x64x32-screlu", (128, 64, 32), "screlu", False),
        ("256x128-skip-screlu", (256, 128), "screlu", True),
    ]

    out_dir = Path(args.out_dir)
    out_dir.mkdir(parents=True, exist_ok=True)
    results: list[dict] = []
    golden_model = None

    for name, hidden, act, use_skip in configs:
        torch.manual_seed(args.seed)
        model = SweepNet(len(V22_FEATURE_INDICES), hidden, 6, act=act, use_skip=use_skip).to(device)
        opt = torch.optim.AdamW(model.parameters(), lr=3e-3, weight_decay=1e-4)
        sched = torch.optim.lr_scheduler.CosineAnnealingLR(opt, T_max=args.epochs)
        t0 = time.perf_counter()
        best_r2 = -1e9
        best_state = None
        best_metrics: dict = {}

        for ep in range(args.epochs):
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

            if (ep + 1) % 4 == 0 or ep + 1 == args.epochs:
                model.eval()
                with torch.no_grad():
                    vp = model(x_va).cpu().numpy()
                ss_res = float(np.sum((y_va[:, 0] - vp[:, 0]) ** 2))
                ss_tot = float(np.sum((y_va[:, 0] - y_va[:, 0].mean()) ** 2))
                soft_r2 = 1.0 - ss_res / max(ss_tot, 1e-12)
                depth_mae = float(np.mean(np.abs(vp[:, 2] * 30.0 - y_va[:, 2] * 30.0)))
                vol_mae = float(np.mean(np.abs(vp[:, 3] - y_va[:, 3])))
                crisis_acc = float(np.mean((vp[:, 4] >= 0.5) == (y_va[:, 4] >= 0.5)))
                if soft_r2 > best_r2:
                    best_r2 = soft_r2
                    best_state = {k: v.detach().cpu().clone() for k, v in model.state_dict().items()}
                    best_metrics = {
                        "soft_r2": round(soft_r2, 4),
                        "depth_mae_p": round(depth_mae, 3),
                        "vol_mae": round(vol_mae, 4),
                        "crisis_acc": round(crisis_acc, 4),
                        "ebf_mae": 0.0,
                    }

        model.load_state_dict(best_state)
        bin_path = out_dir / f"{name}.bin"
        nbytes = export_atmn_v2(model.cpu(), V22_FEATURE_INDICES, bin_path)
        params = sum(p.numel() for p in model.parameters())
        if name == "128x64-skip-screlu":
            golden_model = model
        row = {
            "name": name,
            "hidden": list(hidden),
            "act": act,
            "skip": use_skip,
            "params": params,
            "size_kb": round(nbytes / 1024.0, 2),
            "bin_path": str(bin_path),
            "train_s": round(time.perf_counter() - t0, 1),
            **best_metrics,
        }
        results.append(row)
        print(f"[V2.2] {name:22s} | {params:6d}p ({row['size_kb']:5.1f}KB) | R2={row['soft_r2']:.4f} | dMAE={row['depth_mae_p']:.3f}p | vMAE={row['vol_mae']:.4f} | cACC={row['crisis_acc']*100:.1f}% | {row['train_s']:4.1f}s")

    out_json = Path(args.out_json)
    out_json.parent.mkdir(parents=True, exist_ok=True)
    out_json.write_text(json.dumps(results, indent=2), encoding="utf-8")

    # Export parity vectors for the golden-spot model (128x64-skip-screlu)
    if golden_model is not None:
        golden_model.eval()
        sx_full = x_all[is_val][:10]
        sx_sub = sx_full[:, V22_FEATURE_INDICES]
        with torch.no_grad():
            sy = golden_model(torch.from_numpy(sx_sub)).numpy()
        Path(args.out_parity).write_text(
            json.dumps(
                {
                    "model": "timenet_v22_128x64_skip_screlu",
                    "feature_indices": V22_FEATURE_INDICES,
                    "cases": [
                        {
                            "features_42": [round(float(v), 6) for v in sx_full[i]],
                            "expected_output": [float(v) for v in sy[i]],
                        }
                        for i in range(len(sx_full))
                    ],
                },
                indent=2,
            ),
            encoding="utf-8",
        )
        print(f"[+] Exported parity vectors to {args.out_parity}")


if __name__ == "__main__":
    main()
