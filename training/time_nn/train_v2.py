"""TimeNet v2 trainer: 208-byte telemetry, 40 features (with live TT carryover), 6-head multi-task MLP.

Outputs [log_soft_ratio, log_hard_ratio, target_depth_norm, volatility_pred, crisis_prob, ebf_pred].
Exports self-describing ATMN v1 binary compatible with src/Anak.Search/Time/TimeNet.cs.
"""

from __future__ import annotations

import argparse
import glob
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
FORMAT_VERSION = 1
EXPECTED_V2_BYTES = 208
NUM_FEATURES_V2 = 40

FLAG_FILTERED_OUT = 1 << 0
FLAG_HAD_FAIL_LOW = 1 << 1
FLAG_HAD_SCORE_DROP = 1 << 2

FEATURE_NAMES_V2: list[str] = [
    # Clock (0..3)
    "log_rem_time", "inc_ratio", "time_advantage", "moves_to_go_norm",
    # Board & Root Movegen (4..19)
    "ply_norm", "game_phase", "root_legal_moves", "capture_promo_ratio",
    "in_check", "pawn_count_norm", "piece_count_norm", "queen_present",
    "eval_abs_norm", "root_move_1_vs_2_score_gap", "pawn_openness", "signed_eval_norm",
    "tt_hit_depth_norm", "material_imbalance", "halfmove_clock_norm", "piece_balance_ratio",
    # Search History (20..31)
    "prev_depth_norm", "prev_time_ratio", "prev_hard_ratio", "prev_instability",
    "prev_node_fraction", "eval_volatility_3ply", "eval_volatility_5ply", "opp_time_ratio",
    "opp_time_vs_ours_ratio", "consecutive_stable_moves", "prev_crisis_flag", "prev_eval_signed",
    # TimeNet v2 Extended Features (32..39)
    "tt_eval_disagreement", "tt_move_is_tactical", "tt_bound_exact", "clock_fraction_remaining",
    "log2_threads", "has_tt_hit", "tt_depth_minus_prev_depth", "tactical_move_count_norm",
]

# Pure-Init feature indices (excludes index 13 root_move_1_vs_2_score_gap & index 3 moves_to_go_norm constant)
V2_FEATURE_INDICES: list[int] = [
    0, 1, 2, 4, 5, 6, 7, 8, 9, 10, 11, 12, 14, 15, 16, 17, 18, 19,
    20, 21, 22, 23, 24, 25, 26, 27, 28, 29, 30, 31,
    32, 33, 34, 35, 36, 37, 38, 39,
]

RECORD_V2_DTYPE = np.dtype(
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
        ("jitter_scale", "<f4"),           # 32..35
        ("time_at_convergence_ms", "<i4"), # 36..39
        ("empirical_ebf", "<f4"),          # 40..43
        ("max_iter_eval_swing_cp", "<i2"), # 44..45
        ("last_best_move_change_d", "u1"), # 46
        ("reserved", "u1"),                # 47
        ("features", "<f4", (NUM_FEATURES_V2,)),  # 48..207
    ],
    align=False,
)
assert RECORD_V2_DTYPE.itemsize == EXPECTED_V2_BYTES, f"Expected {EXPECTED_V2_BYTES}, got {RECORD_V2_DTYPE.itemsize}"


class ClippedReLU(nn.Module):
    def forward(self, x: torch.Tensor) -> torch.Tensor:
        return torch.clamp(x, 0.0, 1.0)


class SCReLU(nn.Module):
    def forward(self, x: torch.Tensor) -> torch.Tensor:
        c = torch.clamp(x, 0.0, 1.0)
        return c * c


class TimeNetV2MLP(nn.Module):
    def __init__(
        self,
        in_features: int,
        hidden_sizes: tuple[int, ...] = (64, 32),
        out_features: int = 6,
        act: str = "crelu",
        use_skip: bool = False,
    ) -> None:
        super().__init__()
        self.in_features = in_features
        self.hidden_sizes = list(hidden_sizes)
        self.out_features = out_features
        self.act_name = act
        self.use_skip = use_skip
        self.layer_sizes = [in_features, *self.hidden_sizes, out_features]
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


def load_v2_records(data_dir: Path) -> np.ndarray:
    paths = sorted(data_dir.rglob("*.tbin"))
    if not paths:
        raise FileNotFoundError(f"No .tbin files in {data_dir}")
    chunks = []
    for p in paths:
        n = p.stat().st_size // EXPECTED_V2_BYTES
        if n > 0:
            chunks.append(np.fromfile(p, dtype=RECORD_V2_DTYPE, count=n))
    return np.concatenate(chunks)


def build_v2_targets(records: np.ndarray) -> tuple[np.ndarray, np.ndarray]:
    t_base = np.maximum(records["legacy_soft_limit_ms"].astype(np.float32), 1.0)
    t_hard = np.maximum(records["legacy_hard_limit_ms"].astype(np.float32), t_base)
    t_actual = np.maximum(records["actual_time_spent_ms"].astype(np.float32), 1.0)
    t_conv = np.maximum(records["time_at_convergence_ms"].astype(np.float32), t_actual * 0.25)
    depth = records["actual_completed_depth"].astype(np.float32)

    flags = records["flags"]
    flips = records["best_move_changes"]
    eval_delta = np.abs(records["eval_delta_from_prev"].astype(np.float32))
    had_fail_low = (flags & FLAG_HAD_FAIL_LOW) != 0
    had_score_drop = (flags & FLAG_HAD_SCORE_DROP) != 0
    crisis = (flips > 0) | had_fail_low | had_score_drop

    # Pure actual ratio, Jensen-corrected so mean(exp(y0)) ~= 1.0 (strictly budget-neutral)
    raw_y0 = np.clip(np.log(t_actual / t_base), -1.5, 1.5)
    jensen_shift = float(np.log(np.mean(np.exp(raw_y0))))
    y0 = np.clip(raw_y0 - jensen_shift, -1.5, 1.5)

    crisis_boost = np.where(had_fail_low | had_score_drop, 1.35, 1.0)
    flip_boost = np.where(flips > 0, 1.15, 1.0)
    eff_hard = np.maximum(t_actual * 1.15, np.minimum(t_hard, t_base * 2.2) * crisis_boost * flip_boost * 0.85)
    y1 = np.clip(np.log(np.maximum(eff_hard, t_base) / t_base), 0.0, 2.0)

    y2 = np.clip(depth / 30.0, 0.0, 1.5)
    y3 = np.tanh(np.maximum(records["max_iter_eval_swing_cp"].astype(np.float32), 0.0) / 150.0)
    y4 = crisis.astype(np.float32)
    y5 = np.clip(records["empirical_ebf"].astype(np.float32), 0.1, 2.0)

    y = np.stack([y0, y1, y2, y3, y4, y5], axis=1).astype(np.float32)
    intervened = crisis | (eval_delta >= 40.0)
    w = np.where(intervened, 2.0, 1.0).astype(np.float32)
    return y, w


def export_bin(model: TimeNetV2MLP, feature_indices: list[int], out_path: Path, version: int = 1) -> int:
    linears = model.linear_layers()
    layer_sizes = model.layer_sizes
    out_path.parent.mkdir(parents=True, exist_ok=True)
    with out_path.open("wb") as f:
        f.write(MAGIC)
        if version == 2:
            flags = (1 if model.act_name == "screlu" else 0) | (2 if model.use_skip else 0)
            f.write(struct.pack("<III", 2, flags, len(feature_indices)))
        else:
            f.write(struct.pack("<II", FORMAT_VERSION, len(feature_indices)))
        f.write(struct.pack(f"<{len(feature_indices)}I", *feature_indices))
        f.write(struct.pack("<I", len(linears)))
        f.write(struct.pack(f"<{len(layer_sizes)}I", *layer_sizes))
        for lin in linears:
            w = lin.weight.detach().cpu().numpy().astype("<f4", copy=False)
            b = lin.bias.detach().cpu().numpy().astype("<f4", copy=False)
            f.write(w.tobytes(order="C"))
            f.write(b.tobytes(order="C"))
        if version == 2 and model.skip is not None:
            sw = model.skip.weight.detach().cpu().numpy().astype("<f4", copy=False)
            sb = model.skip.bias.detach().cpu().numpy().astype("<f4", copy=False)
            f.write(sw.tobytes(order="C"))
            f.write(sb.tobytes(order="C"))
    return out_path.stat().st_size


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--data", type=str, default="training/data/time_telemetry_v2")
    parser.add_argument("--out", type=str, default="training/time_nn/artifacts/timenet_v2.bin")
    parser.add_argument("--hidden", type=str, default="64,32")
    parser.add_argument("--act", choices=["crelu", "screlu"], default="crelu")
    parser.add_argument("--skip", action="store_true")
    parser.add_argument("--version", type=int, choices=[1, 2], default=1)
    parser.add_argument("--epochs", type=int, default=50)
    parser.add_argument("--batch-size", type=int, default=1024)
    parser.add_argument("--lr", type=float, default=3e-3)
    parser.add_argument("--seed", type=int, default=42)
    args = parser.parse_args()

    torch.manual_seed(args.seed)
    np.random.seed(args.seed)

    raw = load_v2_records(Path(args.data))
    valid = (
        ((raw["flags"] & FLAG_FILTERED_OUT) == 0)
        & (raw["legacy_soft_limit_ms"] > 0)
        & (raw["actual_completed_depth"] > 0)
    )
    recs = raw[valid]
    print(f"[+] Loaded {len(recs):,} / {len(raw):,} valid v2 records")
    print(f"    TT hit rate (has_tt_hit > 0.5): {(recs['features'][:, 37] > 0.5).mean() * 100:.2f}%")
    print(f"    Mean tt_hit_depth_norm: {recs['features'][:, 16].mean():.4f} (nonzero {(recs['features'][:, 16] > 0).mean()*100:.1f}%)")

    x_all = np.nan_to_num(recs["features"].astype(np.float32), nan=0.0, posinf=1.0, neginf=-1.0)
    x = x_all[:, V2_FEATURE_INDICES]
    y, w = build_v2_targets(recs)

    # Block split
    block_size = 128
    n_blocks = max(1, math.ceil(len(recs) / block_size))
    rng = np.random.default_rng(args.seed)
    bids = np.arange(n_blocks)
    rng.shuffle(bids)
    val_set = set(bids[: max(1, int(round(n_blocks * 0.15)))].tolist())
    sb = np.arange(len(recs)) // block_size
    is_val = np.array([b in val_set for b in sb], dtype=bool)
    is_tr = ~is_val

    device = torch.device("cuda" if torch.cuda.is_available() else "cpu")
    x_tr = torch.from_numpy(x[is_tr]).to(device)
    y_tr = torch.from_numpy(y[is_tr]).to(device)
    w_tr = torch.from_numpy(w[is_tr]).to(device)
    x_va = torch.from_numpy(x[is_val]).to(device)
    y_va = torch.from_numpy(y[is_val]).to(device)
    w_va = torch.from_numpy(w[is_val]).to(device)

    hidden_tuple = tuple(int(h) for h in args.hidden.split(","))
    model = TimeNetV2MLP(len(V2_FEATURE_INDICES), hidden_tuple, 6, act=args.act, use_skip=args.skip).to(device)
    opt = torch.optim.AdamW(model.parameters(), lr=args.lr, weight_decay=1e-4)
    sched = torch.optim.lr_scheduler.CosineAnnealingLR(opt, T_max=args.epochs)
    col_scale = torch.tensor([1.0, 0.75, 2.0, 1.0, 0.5, 0.75], device=device)

    def loss_fn(pred: torch.Tensor, target: torch.Tensor, wt: torch.Tensor) -> torch.Tensor:
        # Clamp head 4 (crisis prob) for MSE/Brier stability without sigmoid inside C#
        err = F.huber_loss(pred, target, reduction="none", delta=0.25)
        return ((err * col_scale).sum(dim=1) * wt).sum() / torch.clamp(wt.sum(), min=1e-6)

    best_loss = float("inf")
    best_state = {k: v.detach().cpu().clone() for k, v in model.state_dict().items()}
    t0 = time.perf_counter()
    for ep in range(args.epochs):
        model.train()
        perm = torch.randperm(x_tr.shape[0], device=device)
        for st in range(0, x_tr.shape[0], args.batch_size):
            idx = perm[st : st + args.batch_size]
            p = model(x_tr[idx])
            loss = loss_fn(p, y_tr[idx], w_tr[idx])
            opt.zero_grad(set_to_none=True)
            loss.backward()
            opt.step()
        sched.step()
        model.eval()
        with torch.no_grad():
            vl = float(loss_fn(model(x_va), y_va, w_va).item())
            if vl < best_loss:
                best_loss = vl
                best_state = {k: v.detach().cpu().clone() for k, v in model.state_dict().items()}

    model.load_state_dict(best_state)
    model.eval()
    with torch.no_grad():
        vp = model(x_va).cpu().numpy()
    vy = y[is_val]
    ss_res = float(np.sum((vy[:, 0] - vp[:, 0]) ** 2))
    ss_tot = float(np.sum((vy[:, 0] - np.mean(vy[:, 0])) ** 2))
    soft_r2 = 1.0 - ss_res / max(ss_tot, 1e-12)
    depth_mae = float(np.mean(np.abs(vp[:, 2] * 30.0 - vy[:, 2] * 30.0)))
    vol_mae = float(np.mean(np.abs(vp[:, 3] - vy[:, 3])))
    crisis_acc = float(np.mean((vp[:, 4] >= 0.5) == (vy[:, 4] >= 0.5)))
    ebf_mae = float(np.mean(np.abs(vp[:, 5] - vy[:, 5])))
    print(f"[+] Trained MLP-64x32 (6-head, {len(V2_FEATURE_INDICES)} feats) in {time.perf_counter()-t0:.1f}s on {device}")
    print(f"    val_loss={best_loss:.5f} | soft_R2={soft_r2:.4f} | depth_MAE={depth_mae:.3f}p | vol_MAE={vol_mae:.4f} | crisis_ACC={crisis_acc*100:.1f}% | ebf_MAE={ebf_mae:.4f}")

    nbytes = export_bin(model.cpu(), V2_FEATURE_INDICES, Path(args.out), version=args.version)
    print(f"[+] Exported {args.out} ({nbytes:,} bytes)")

    # Parity vectors
    sx_full = x_all[is_val][:10]
    sx_sub = sx_full[:, V2_FEATURE_INDICES]
    with torch.no_grad():
        sy = model(torch.from_numpy(sx_sub)).numpy()
    parity_path = Path("training/time_nn/artifacts/parity_vectors_v2.json")
    parity_path.write_text(
        json.dumps(
            {
                "model": "timenet_v2_64x32_6h",
                "feature_indices": V2_FEATURE_INDICES,
                "cases": [
                    {
                        "features_40": [round(float(v), 6) for v in sx_full[i]],
                        "expected_output": [float(v) for v in sy[i]],
                    }
                    for i in range(len(sx_full))
                ],
            },
            indent=2,
        ),
        encoding="utf-8",
    )
    print(f"[+] Saved 10 parity vectors to {parity_path}")


if __name__ == "__main__":
    main()
