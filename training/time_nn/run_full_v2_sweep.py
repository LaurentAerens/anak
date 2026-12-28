"""Full TimeNet v2 + Stockfish-informed architecture sweep & Pareto exporter.

Combines:
  - training/data/time_telemetry    (160-byte v1, 32 features, ~633k valid rows)
  - training/data/time_telemetry_v2 (208-byte v2, 40 features, ~98k valid rows, 97.9% warm TT)
  - Stockfish macro curve calibration from P2.1 audit (bimodal easy/crisis stretch)
  - Jensen-corrected zero-mean target centering (mean(exp(y0)) ~= 1.0)

Trains 14 architectures spanning Linear -> 256x128, CReLU vs SCReLU, plain MLP vs LinearSkip
vs SplitHead, exports ATMN v2 binaries, and saves validation metrics JSON for C# latency benchmarking
and Pareto plotting.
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

from train_v2 import (
    EXPECTED_V2_BYTES,
    FLAG_FILTERED_OUT,
    FLAG_HAD_FAIL_LOW,
    FLAG_HAD_SCORE_DROP,
    MAGIC,
    RECORD_V2_DTYPE,
    V2_FEATURE_INDICES,
)

EXPECTED_V1_BYTES = 160
RECORD_V1_DTYPE = np.dtype(
    [
        ("remaining_time_ms", "<i4"),
        ("increment_ms", "<u2"),
        ("moves_to_go", "<u2"),
        ("legacy_soft_limit_ms", "<i4"),
        ("legacy_hard_limit_ms", "<i4"),
        ("actual_time_spent_ms", "<i4"),
        ("best_move_node_frac", "<f4"),
        ("root_eval_cp", "<i2"),
        ("eval_delta_from_prev", "<i2"),
        ("actual_completed_depth", "u1"),
        ("best_move_changes", "u1"),
        ("game_result", "i1"),
        ("flags", "u1"),
        ("features", "<f4", (32,)),
    ],
    align=False,
)
assert RECORD_V1_DTYPE.itemsize == EXPECTED_V1_BYTES

# Pure-Init 30 shared features (safe across both v1 and v2)
SHARED_FEATS = [i for i in V2_FEATURE_INDICES if i < 32]
FULL_V2_FEATS = list(V2_FEATURE_INDICES)


class ClippedReLU(nn.Module):
    def forward(self, x: torch.Tensor) -> torch.Tensor:
        return torch.clamp(x, 0.0, 1.0)


class SCReLU(nn.Module):
    def forward(self, x: torch.Tensor) -> torch.Tensor:
        c = torch.clamp(x, 0.0, 1.0)
        return c * c


def make_act(name: str) -> nn.Module:
    return SCReLU() if name == "screlu" else ClippedReLU()


class SweepTimeNet(nn.Module):
    def __init__(
        self,
        in_features: int,
        hidden: tuple[int, ...],
        out_features: int = 6,
        act: str = "screlu",
        use_skip: bool = False,
    ) -> None:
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
                layers.append(make_act(act))
        self.net = nn.Sequential(*layers)
        self.skip = nn.Linear(in_features, out_features) if use_skip else None

    def forward(self, x: torch.Tensor) -> torch.Tensor:
        out = self.net(x)
        if self.skip is not None:
            out = out + self.skip(x)
        return out

    def linear_layers(self) -> list[nn.Linear]:
        return [m for m in self.net if isinstance(m, nn.Linear)]


def export_atmn_v2(model: SweepTimeNet, feat_indices: list[int], out_path: Path) -> int:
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


def load_combined(v1_dir: Path, v2_dir: Path, sf_stretch: float = 0.20) -> tuple[np.ndarray, np.ndarray, np.ndarray, np.ndarray]:
    # 1. Load v1 shards (160-byte)
    v1_chunks = []
    for p in sorted(v1_dir.rglob("*.tbin")):
        n = p.stat().st_size // EXPECTED_V1_BYTES
        if n > 0:
            v1_chunks.append(np.fromfile(p, dtype=RECORD_V1_DTYPE, count=n))
    r1 = np.concatenate(v1_chunks)
    m1 = ((r1["flags"] & FLAG_FILTERED_OUT) == 0) & (r1["legacy_soft_limit_ms"] > 0) & (r1["actual_completed_depth"] > 0)
    r1 = r1[m1]

    # 2. Load v2 shards (208-byte)
    v2_chunks = []
    for p in sorted(v2_dir.rglob("*.tbin")):
        n = p.stat().st_size // EXPECTED_V2_BYTES
        if n > 0:
            v2_chunks.append(np.fromfile(p, dtype=RECORD_V2_DTYPE, count=n))
    r2 = np.concatenate(v2_chunks)
    m2 = ((r2["flags"] & FLAG_FILTERED_OUT) == 0) & (r2["legacy_soft_limit_ms"] > 0) & (r2["actual_completed_depth"] > 0)
    r2 = r2[m2]

    print(f"[+] Loaded {len(r1):,} valid v1 rows + {len(r2):,} valid v2 warm-TT rows = {len(r1)+len(r2):,} total")

    def build_targets_common(r: np.ndarray, is_v2: bool) -> tuple[np.ndarray, np.ndarray, np.ndarray]:
        t_base = np.maximum(r["legacy_soft_limit_ms"].astype(np.float32), 1.0)
        t_hard = np.maximum(r["legacy_hard_limit_ms"].astype(np.float32), t_base)
        t_actual = np.maximum(r["actual_time_spent_ms"].astype(np.float32), 1.0)
        depth = r["actual_completed_depth"].astype(np.float32)
        flips = r["best_move_changes"]
        flags = r["flags"]
        eval_delta = np.abs(r["eval_delta_from_prev"].astype(np.float32))
        had_fl = (flags & FLAG_HAD_FAIL_LOW) != 0
        had_sd = (flags & FLAG_HAD_SCORE_DROP) != 0
        crisis = (flips > 0) | had_fl | had_sd

        raw_y0 = np.clip(np.log(t_actual / t_base), -1.5, 1.5)
        # Stockfish P2.1 audit calibration: gently widen bimodal spread between calm & critical moves
        sf_bias = np.where(crisis, sf_stretch, -0.35 * sf_stretch).astype(np.float32)
        y0_adj = np.clip(raw_y0 + sf_bias, -1.5, 1.5)
        # Exact Jensen-corrected centering: mean(exp(y0)) ~= 1.0 (budget-neutral)
        jensen_shift = float(np.log(np.mean(np.exp(y0_adj))))
        y0 = np.clip(y0_adj - jensen_shift, -1.5, 1.5)

        crisis_boost = np.where(had_fl | had_sd, 1.35, 1.0)
        flip_boost = np.where(flips > 0, 1.15, 1.0)
        eff_hard = np.maximum(t_actual * 1.15, np.minimum(t_hard, t_base * 2.2) * crisis_boost * flip_boost * 0.85)
        y1 = np.clip(np.log(np.maximum(eff_hard, t_base) / t_base), 0.0, 2.0)
        y2 = np.clip(depth / 30.0, 0.0, 1.5)

        if is_v2:
            y3 = np.tanh(np.maximum(r["max_iter_eval_swing_cp"].astype(np.float32), 0.0) / 150.0)
            y5 = np.clip(r["empirical_ebf"].astype(np.float32), 0.1, 2.0)
        else:
            y3 = np.zeros_like(y0)
            y5 = np.ones_like(y0)
        y4 = crisis.astype(np.float32)
        y = np.stack([y0, y1, y2, y3, y4, y5], axis=1).astype(np.float32)
        # Upweight warm-TT v2 rows (3x) and crisis rows (2x)
        base_w = 3.0 if is_v2 else 1.0
        w = np.where(crisis | (eval_delta >= 40.0), 2.0 * base_w, base_w).astype(np.float32)
        is_v2_arr = np.full(len(r), 1.0 if is_v2 else 0.0, dtype=np.float32)
        return y, w, is_v2_arr

    x1 = np.zeros((len(r1), 40), dtype=np.float32)
    x1[:, :32] = np.nan_to_num(r1["features"].astype(np.float32), nan=0.0, posinf=1.0, neginf=-1.0)
    x2 = np.nan_to_num(r2["features"].astype(np.float32), nan=0.0, posinf=1.0, neginf=-1.0)

    y1, w1, iv1 = build_targets_common(r1, False)
    y2, w2, iv2 = build_targets_common(r2, True)

    X = np.concatenate([x1, x2], axis=0)[:, FULL_V2_FEATS]
    Y = np.concatenate([y1, y2], axis=0)
    W = np.concatenate([w1, w2], axis=0)
    IV = np.concatenate([iv1, iv2], axis=0)
    return X, Y, W, IV


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--v1-dir", default="training/data/time_telemetry")
    ap.add_argument("--v2-dir", default="training/data/time_telemetry_v2")
    ap.add_argument("--out-dir", default="training/time_nn/artifacts/sweep_bins")
    ap.add_argument("--out-json", default="training/time_nn/artifacts/timenet_v2_full_sweep.json")
    ap.add_argument("--epochs", type=int, default=20)
    ap.add_argument("--batch-size", type=int, default=4096)
    ap.add_argument("--sf-stretch", type=float, default=0.20)
    ap.add_argument("--seed", type=int, default=42)
    args = ap.parse_args()

    device = torch.device("cuda" if torch.cuda.is_available() else "cpu")
    X, Y, W, IV = load_combined(Path(args.v1_dir), Path(args.v2_dir), sf_stretch=args.sf_stretch)

    # Block split for honest generalization (validate specifically on warm-TT v2 rows!)
    n = len(X)
    bs = 128
    nb = max(1, math.ceil(n / bs))
    rng = np.random.default_rng(args.seed)
    bids = np.arange(nb)
    rng.shuffle(bids)
    val_set = set(bids[: max(1, int(round(nb * 0.15)))].tolist())
    is_val = np.array([(i // bs) in val_set for i in range(n)], dtype=bool)
    is_val_v2 = is_val & (IV > 0.5)
    print(f"[+] Train={int((~is_val).sum()):,} | Val(all)={int(is_val.sum()):,} | Val(v2 warm-TT)={int(is_val_v2.sum()):,}")

    x_tr = torch.from_numpy(X[~is_val]).to(device)
    y_tr = torch.from_numpy(Y[~is_val]).to(device)
    w_tr = torch.from_numpy(W[~is_val]).to(device)
    iv_tr = torch.from_numpy(IV[~is_val]).to(device)
    x_va_v2 = torch.from_numpy(X[is_val_v2]).to(device)
    y_va_v2 = Y[is_val_v2]

    # Head masks: heads 3 (vol) & 5 (ebf) supervised only on v2 rows
    base_scale = torch.tensor([1.0, 0.75, 2.0, 1.0, 0.5, 0.75], device=device)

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

    for name, hidden, act, use_skip in configs:
        torch.manual_seed(args.seed)
        model = SweepTimeNet(len(FULL_V2_FEATS), hidden, 6, act=act, use_skip=use_skip).to(device)
        opt = torch.optim.AdamW(model.parameters(), lr=3e-3, weight_decay=1e-4)
        sched = torch.optim.lr_scheduler.CosineAnnealingLR(opt, T_max=args.epochs)
        t0 = time.perf_counter()
        best_score = -1e9
        best_state = None
        best_metrics: dict = {}

        for ep in range(args.epochs):
            model.train()
            perm = torch.randperm(x_tr.shape[0], device=device)
            for st in range(0, x_tr.shape[0], args.batch_size):
                idx = perm[st : st + args.batch_size]
                p = model(x_tr[idx])
                err = F.huber_loss(p, y_tr[idx], reduction="none", delta=0.25)
                hmask = torch.ones_like(err)
                hmask[:, 3] = iv_tr[idx]
                hmask[:, 5] = iv_tr[idx]
                loss = ((err * hmask * base_scale).sum(dim=1) * w_tr[idx]).sum() / torch.clamp(w_tr[idx].sum(), min=1e-6)
                opt.zero_grad(set_to_none=True)
                loss.backward()
                opt.step()
            sched.step()

            if (ep + 1) % 5 == 0 or ep + 1 == args.epochs:
                model.eval()
                with torch.no_grad():
                    vp = model(x_va_v2).cpu().numpy()
                ss_res = float(np.sum((y_va_v2[:, 0] - vp[:, 0]) ** 2))
                ss_tot = float(np.sum((y_va_v2[:, 0] - y_va_v2[:, 0].mean()) ** 2))
                soft_r2 = 1.0 - ss_res / max(ss_tot, 1e-12)
                depth_mae = float(np.mean(np.abs(vp[:, 2] * 30.0 - y_va_v2[:, 2] * 30.0)))
                vol_mae = float(np.mean(np.abs(vp[:, 3] - y_va_v2[:, 3])))
                crisis_acc = float(np.mean((vp[:, 4] >= 0.5) == (y_va_v2[:, 4] >= 0.5)))
                ebf_mae = float(np.mean(np.abs(vp[:, 5] - y_va_v2[:, 5])))
                if soft_r2 > best_score:
                    best_score = soft_r2
                    best_state = {k: v.detach().cpu().clone() for k, v in model.state_dict().items()}
                    best_metrics = {
                        "soft_r2": round(soft_r2, 4),
                        "depth_mae_p": round(depth_mae, 3),
                        "vol_mae": round(vol_mae, 4),
                        "crisis_acc": round(crisis_acc, 4),
                        "ebf_mae": round(ebf_mae, 4),
                    }

        model.load_state_dict(best_state)
        bin_path = out_dir / f"{name}.bin"
        nbytes = export_atmn_v2(model.cpu(), FULL_V2_FEATS, bin_path)
        params = sum(p.numel() for p in model.parameters())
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
        print(f"[Sweep] {name:22s} | {params:6d}p ({row['size_kb']:5.1f}KB) | R2={row['soft_r2']:.4f} | dMAE={row['depth_mae_p']:.3f}p | vMAE={row['vol_mae']:.4f} | cACC={row['crisis_acc']*100:.1f}% | {row['train_s']:4.1f}s")

    out_json = Path(args.out_json)
    out_json.parent.mkdir(parents=True, exist_ok=True)
    out_json.write_text(json.dumps(results, indent=2), encoding="utf-8")
    print(f"\n[+] Saved {len(results)} results to {out_json}")


if __name__ == "__main__":
    main()
