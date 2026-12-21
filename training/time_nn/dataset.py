"""Binary telemetry loader and retroactive target builder for Anak Time Management NN.

Matches src/Anak.Search/Time/TimeTelemetry.cs TimeTelemetryRecord (exact 160 bytes, little-endian).
"""

from __future__ import annotations

import glob
import math
from dataclasses import dataclass
from pathlib import Path
from typing import Sequence

import numpy as np

EXPECTED_RECORD_BYTES = 160
NUM_FEATURES = 32

# Flags matching TimeTelemetryFlags in C#
FLAG_FILTERED_OUT = 1 << 0
FLAG_HAD_FAIL_LOW = 1 << 1
FLAG_HAD_SCORE_DROP = 1 << 2
FLAG_IS_SINGLE_MOVE = 1 << 3
FLAG_IS_MATE_SCORE = 1 << 4
FLAG_IS_LOW_TIME = 1 << 5
FLAG_JITTER_APPLIED = 1 << 6

FEATURE_NAMES: list[str] = [
    # Clock (0..3)
    "log_rem_time",
    "inc_ratio",
    "time_advantage",
    "moves_to_go_norm",
    # Board & Root Movegen (4..19)
    "ply_norm",
    "game_phase",
    "root_legal_moves",
    "capture_promo_ratio",
    "in_check",
    "pawn_count_norm",
    "piece_count_norm",
    "queen_present",
    "eval_abs_norm",
    "root_move_1_vs_2_score_gap",
    "pawn_openness",
    "signed_eval_norm",
    "tt_hit_depth_norm",
    "material_imbalance",
    "halfmove_clock_norm",
    "piece_balance_ratio",
    # Search History (20..31)
    "prev_depth_norm",
    "prev_time_ratio",
    "prev_hard_ratio",
    "prev_instability",
    "prev_node_fraction",
    "eval_volatility_3ply",
    "eval_volatility_5ply",
    "opp_time_ratio",
    "opp_time_vs_ours_ratio",
    "consecutive_stable_moves",
    "prev_crisis_flag",
    "prev_eval_signed",
]

FEATURE_GROUPS: dict[str, str] = {}
for _i, _name in enumerate(FEATURE_NAMES):
    if _i < 4:
        FEATURE_GROUPS[_name] = "Clock"
    elif _i < 20:
        FEATURE_GROUPS[_name] = "Board"
    else:
        FEATURE_GROUPS[_name] = "History"

# Exact 160-byte packed little-endian numpy dtype
RECORD_DTYPE = np.dtype(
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
        ("features", "<f4", (NUM_FEATURES,)),  # 32..159
    ],
    align=False,
)
assert RECORD_DTYPE.itemsize == EXPECTED_RECORD_BYTES, f"Expected {EXPECTED_RECORD_BYTES}, got {RECORD_DTYPE.itemsize}"


def infer_tc_bucket(path: Path) -> str:
    stem = path.stem.lower()
    for tag in ("tc2", "tc5", "tc10", "tc30", "tc60"):
        if stem.startswith(tag):
            return tag
    return "other"


def legacy_estimate_target_depth(soft_limit_ms: np.ndarray) -> np.ndarray:
    """Reproduces Anak's static 6-bucket TimeManager.EstimateTargetDepth()."""
    out = np.full(soft_limit_ms.shape, 22.0, dtype=np.float32)
    out = np.where(soft_limit_ms < 5000, 18.0, out)
    out = np.where(soft_limit_ms < 1000, 15.0, out)
    out = np.where(soft_limit_ms < 250, 13.0, out)
    out = np.where(soft_limit_ms < 80, 11.0, out)
    out = np.where(soft_limit_ms < 30, 9.0, out)
    return out


@dataclass
class TimeDatasetSplits:
    x_train: np.ndarray
    y_train: np.ndarray
    w_train: np.ndarray
    x_val: np.ndarray
    y_val: np.ndarray
    w_val: np.ndarray
    val_tc_buckets: np.ndarray
    val_legacy_soft_ms: np.ndarray
    val_actual_depth: np.ndarray
    val_actual_ms: np.ndarray
    total_raw: int
    total_kept: int


def resolve_shard_files(path_or_glob: str | Path) -> list[Path]:
    p = Path(path_or_glob)
    if p.is_file():
        return [p]
    if p.is_dir():
        return sorted(p.rglob("*.tbin"))
    matches = sorted(Path(m) for m in glob.glob(str(path_or_glob), recursive=True))
    return [m for m in matches if m.is_file()]


def load_raw_records(paths: Sequence[Path]) -> tuple[np.ndarray, np.ndarray]:
    if not paths:
        raise FileNotFoundError("No .tbin telemetry shard files found.")
    chunks: list[np.ndarray] = []
    buckets: list[np.ndarray] = []
    for path in paths:
        size = path.stat().st_size
        n_rec = size // EXPECTED_RECORD_BYTES
        if n_rec <= 0:
            continue
        raw = np.fromfile(path, dtype=RECORD_DTYPE, count=n_rec)
        chunks.append(raw)
        buckets.append(np.full(n_rec, infer_tc_bucket(path), dtype="<U8"))
    if not chunks:
        raise ValueError("All telemetry shard files were empty.")
    return np.concatenate(chunks), np.concatenate(buckets)


def build_targets_and_weights(
    records: np.ndarray,
    intervention_weight: float = 2.75,
) -> tuple[np.ndarray, np.ndarray]:
    """Builds retroactive targets [log_soft_ratio, log_hard_ratio, target_depth_norm] and sample weights."""
    t_base = np.maximum(records["legacy_soft_limit_ms"].astype(np.float32), 1.0)
    t_actual = np.maximum(records["actual_time_spent_ms"].astype(np.float32), 1.0)
    t_hard = np.maximum(records["legacy_hard_limit_ms"].astype(np.float32), t_base)
    depth = records["actual_completed_depth"].astype(np.float32)

    flags = records["flags"]
    flips = records["best_move_changes"]
    eval_delta = np.abs(records["eval_delta_from_prev"].astype(np.float32))
    had_fail_low = (flags & FLAG_HAD_FAIL_LOW) != 0
    had_score_drop = (flags & FLAG_HAD_SCORE_DROP) != 0
    intervened = (flips > 0) | (eval_delta >= 40.0) | had_fail_low | had_score_drop

    # y0: log(actual / T_base) clamped to [-1.5, 1.5]
    y0 = np.clip(np.log(t_actual / t_base), -1.5, 1.5)

    # y1: log(effective_hard_need / T_base) clamped to [0.0, 2.0]
    crisis_boost = np.where(had_fail_low | had_score_drop, 1.35, 1.0)
    flip_boost = np.where(flips > 0, 1.15, 1.0)
    effective_hard = np.maximum(t_actual * 1.15, np.minimum(t_hard, t_base * 2.2) * crisis_boost * flip_boost * 0.85)
    y1 = np.clip(np.log(np.maximum(effective_hard, t_base) / t_base), 0.0, 2.0)

    # y2: actual_completed_depth / 30.0 clamped to [0.0, 1.5]
    y2 = np.clip(depth / 30.0, 0.0, 1.5)

    y = np.stack([y0, y1, y2], axis=1).astype(np.float32)
    w = np.where(intervened, float(intervention_weight), 1.0).astype(np.float32)
    return y, w


def load_dataset_splits(
    data_path: str | Path,
    val_ratio: float = 0.15,
    block_size: int = 128,
    seed: int = 42,
    intervention_weight: float = 2.75,
) -> TimeDatasetSplits:
    paths = resolve_shard_files(data_path)
    records, buckets = load_raw_records(paths)
    total_raw = len(records)

    valid_mask = (
        ((records["flags"] & FLAG_FILTERED_OUT) == 0)
        & (records["legacy_soft_limit_ms"] > 0)
        & (records["actual_completed_depth"] > 0)
    )
    records = records[valid_mask]
    buckets = buckets[valid_mask]
    total_kept = len(records)
    if total_kept < 10:
        raise ValueError(f"Not enough valid telemetry records ({total_kept} kept from {total_raw}).")

    x = np.nan_to_num(records["features"].astype(np.float32), nan=0.0, posinf=1.0, neginf=-1.0)
    y, w = build_targets_and_weights(records, intervention_weight=intervention_weight)

    # Deterministic block-level split so adjacent plies from the same game stay together
    n_blocks = max(1, math.ceil(total_kept / block_size))
    block_ids = np.arange(n_blocks)
    rng = np.random.default_rng(seed)
    rng.shuffle(block_ids)
    n_val_blocks = max(1, int(round(n_blocks * val_ratio)))
    val_block_set = set(block_ids[:n_val_blocks].tolist())

    sample_blocks = np.arange(total_kept) // block_size
    is_val = np.array([b in val_block_set for b in sample_blocks], dtype=bool)
    if not np.any(is_val):
        is_val[-max(1, int(total_kept * val_ratio)) :] = True
    if not np.any(~is_val):
        is_val[: max(1, total_kept // 2)] = False
    is_train = ~is_val

    return TimeDatasetSplits(
        x_train=x[is_train],
        y_train=y[is_train],
        w_train=w[is_train],
        x_val=x[is_val],
        y_val=y[is_val],
        w_val=w[is_val],
        val_tc_buckets=buckets[is_val],
        val_legacy_soft_ms=records["legacy_soft_limit_ms"][is_val].astype(np.float32),
        val_actual_depth=records["actual_completed_depth"][is_val].astype(np.float32),
        val_actual_ms=records["actual_time_spent_ms"][is_val].astype(np.float32),
        total_raw=total_raw,
        total_kept=total_kept,
    )


def generate_synthetic_telemetry(out_dir: str | Path, num_records: int = 8000, seed: int = 42) -> list[Path]:
    """Generates realistic synthetic .tbin shards for end-to-end pipeline smoke testing."""
    out_path = Path(out_dir)
    out_path.mkdir(parents=True, exist_ok=True)
    rng = np.random.default_rng(seed)
    tc_configs = [
        ("tc2", 2000, 20),
        ("tc5", 5000, 50),
        ("tc10", 10000, 100),
        ("tc30", 30000, 300),
        ("tc60", 60000, 0),
    ]
    per_tc = max(100, num_records // len(tc_configs))
    written: list[Path] = []

    for tag, base_ms, inc_ms in tc_configs:
        recs = np.zeros(per_tc, dtype=RECORD_DTYPE)
        rem_frac = rng.uniform(0.08, 1.0, size=per_tc)
        rem_ms = np.maximum(350, (base_ms * rem_frac)).astype(np.int32)
        soft_ms = np.maximum(10, (rem_ms / 30.0) + inc_ms * 0.81).astype(np.int32)
        hard_ms = np.maximum(soft_ms, (soft_ms * 1.8).astype(np.int32))

        feats = np.zeros((per_tc, NUM_FEATURES), dtype=np.float32)
        feats[:, 0] = np.log10(np.maximum(rem_ms, 10)) / 6.0
        feats[:, 1] = np.clip(inc_ms / np.maximum(rem_ms, 1), 0.0, 1.0)
        feats[:, 2] = np.tanh(rng.normal(0.0, 0.25, size=per_tc))
        feats[:, 3] = 0.6
        feats[:, 4] = np.clip(rng.uniform(0.0, 1.0, size=per_tc), 0.0, 1.0)
        feats[:, 5] = np.clip(1.0 - feats[:, 4] * 0.85 + rng.normal(0, 0.1, size=per_tc), 0.0, 1.0)
        feats[:, 6] = np.clip(rng.normal(0.5, 0.18, size=per_tc), 0.05, 1.0)
        feats[:, 7] = np.clip(rng.beta(1.5, 5.0, size=per_tc), 0.0, 1.0)
        feats[:, 8] = (rng.random(per_tc) < 0.08).astype(np.float32)
        feats[:, 9] = np.clip(0.95 - feats[:, 4] * 0.55, 0.1, 1.0)
        feats[:, 10] = np.clip(0.95 - feats[:, 4] * 0.70, 0.1, 1.0)
        feats[:, 11] = np.where(feats[:, 5] > 0.35, 1.0, 0.0)
        feats[:, 12] = np.clip(np.abs(rng.normal(0.0, 0.4, size=per_tc)), 0.0, 1.0)
        feats[:, 13] = np.clip(rng.exponential(0.25, size=per_tc), 0.0, 1.0)
        feats[:, 14] = np.clip(rng.normal(0.5, 0.2, size=per_tc), 0.0, 1.0)
        feats[:, 15] = np.tanh(rng.normal(0.0, 0.5, size=per_tc))
        feats[:, 16] = np.clip(rng.uniform(0.0, 0.8, size=per_tc), 0.0, 1.0)
        feats[:, 17] = np.tanh(rng.normal(0.0, 0.3, size=per_tc))
        feats[:, 18] = np.clip(rng.exponential(0.15, size=per_tc), 0.0, 1.0)
        feats[:, 19] = 0.5
        feats[:, 20] = np.clip(0.25 + 0.15 * np.log10(np.maximum(soft_ms, 10)), 0.1, 1.0)
        feats[:, 21] = np.clip(rng.normal(0.35, 0.12, size=per_tc), 0.05, 1.0)
        feats[:, 22] = np.clip(rng.normal(0.55, 0.15, size=per_tc), 0.05, 1.0)
        feats[:, 23] = np.clip(rng.poisson(0.6, size=per_tc) / 5.0, 0.0, 1.0)
        feats[:, 24] = np.clip(rng.normal(0.65, 0.18, size=per_tc), 0.05, 1.0)
        feats[:, 25] = np.tanh(rng.exponential(0.3, size=per_tc))
        feats[:, 26] = np.tanh(rng.exponential(0.25, size=per_tc))
        feats[:, 27] = np.clip(rng.normal(0.15, 0.08, size=per_tc), 0.0, 1.0)
        feats[:, 28] = np.tanh(rng.normal(0.0, 0.35, size=per_tc))
        feats[:, 29] = np.clip(rng.poisson(2.0, size=per_tc) / 10.0, 0.0, 1.0)
        feats[:, 30] = (rng.random(per_tc) < 0.12).astype(np.float32)
        feats[:, 31] = feats[:, 15] * 0.9

        # Synthetic ground-truth relationship reflecting branching factor, volatility & stability
        complexity = (
            0.55 * feats[:, 6]
            + 0.45 * feats[:, 7]
            + 0.30 * feats[:, 8]
            - 0.50 * feats[:, 13]
            + 0.40 * feats[:, 23]
            + 0.35 * feats[:, 25]
            - 0.30 * feats[:, 29]
            + 0.35 * feats[:, 30]
            - 0.20 * feats[:, 12]
        )
        log_ratio = np.clip(complexity - 0.15 + rng.normal(0.0, 0.12, size=per_tc), -1.3, 1.3)
        actual_ms = np.maximum(5, (soft_ms * np.exp(log_ratio))).astype(np.int32)
        depth = np.clip(
            np.round(7.0 + 3.2 * np.log10(np.maximum(actual_ms, 5)) - 2.2 * feats[:, 6] + 1.5 * feats[:, 16] - 1.8 * feats[:, 5] + rng.normal(0, 0.6, size=per_tc)),
            4,
            26,
        ).astype(np.uint8)
        flips = np.clip((feats[:, 23] * 5.0).round() + (complexity > 0.55).astype(np.int32), 0, 10).astype(np.uint8)
        flags = np.zeros(per_tc, dtype=np.uint8)
        flags |= np.where(complexity > 0.65, FLAG_HAD_FAIL_LOW, 0).astype(np.uint8)
        flags |= np.where(rng.random(per_tc) < 0.08, FLAG_HAD_SCORE_DROP, 0).astype(np.uint8)

        recs["remaining_time_ms"] = rem_ms
        recs["increment_ms"] = inc_ms
        recs["moves_to_go"] = 0
        recs["legacy_soft_limit_ms"] = soft_ms
        recs["legacy_hard_limit_ms"] = hard_ms
        recs["actual_time_spent_ms"] = actual_ms
        recs["best_move_node_frac"] = np.clip(0.8 - 0.4 * feats[:, 6] + rng.normal(0, 0.08, size=per_tc), 0.1, 0.99)
        recs["root_eval_cp"] = np.clip((np.arctanh(np.clip(feats[:, 15], -0.99, 0.99)) * 400.0), -10000, 10000).astype(np.int16)
        recs["eval_delta_from_prev"] = (rng.normal(0, 35, size=per_tc)).astype(np.int16)
        recs["actual_completed_depth"] = depth
        recs["best_move_changes"] = flips
        recs["game_result"] = 127
        recs["flags"] = flags
        recs["features"] = feats

        shard_path = out_path / f"{tag}_synthetic_pid0.tbin"
        recs.tofile(shard_path)
        written.append(shard_path)

    return written
