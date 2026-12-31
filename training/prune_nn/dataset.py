"""Binary telemetry dataset loader for PruneNet (APRN).

RECORD_DTYPE matches src/Anak.Search/Minimax/Pruning/PruneTelemetry.cs (200 bytes) byte-for-byte.
"""

from __future__ import annotations

from pathlib import Path
import numpy as np

FEATURE_NAMES: list[str] = [
    "eval_minus_beta",       # 0
    "pawn_count_norm",       # 1
    "corr_hist_delta",       # 2
    "abs_eval",              # 3
    "eval_delta_2",          # 4
    "eval_delta_4",          # 5
    "eval_sum_1",            # 6
    "improving",             # 7
    "opponent_worsening",    # 8
    "depth_norm",            # 9
    "ply_norm",              # 10
    "depth_ratio",           # 11
    "cut_node",              # 12
    "critical_chain",        # 13
    "prev_lmr",              # 14
    "tt_hit",                # 15
    "tt_depth_diff",         # 16
    "tt_score_minus_beta",   # 17
    "tt_is_lower",           # 18
    "tt_is_upper",           # 19
    "tt_is_exact",           # 20
    "openness",              # 21
    "piece_count_norm",      # 22
    "non_pawn_mat_us",       # 23
    "non_pawn_mat_them",     # 24
    "has_queens",            # 25
    "prev_move_capture",     # 26
    "prev_move_null",        # 27
]

NUM_FEATURES = len(FEATURE_NAMES)
assert NUM_FEATURES == 28

RECORD_DTYPE = np.dtype(
    [
        ("white", "<u8"),
        ("black", "<u8"),
        ("pawns", "<u8"),
        ("knights", "<u8"),
        ("bishops", "<u8"),
        ("rooks", "<u8"),
        ("queens", "<u8"),
        ("kings", "<u8"),
        ("side_to_move", "u1"),
        ("depth", "u1"),
        ("ply", "u1"),
        ("cut_node", "u1"),
        ("outcome", "u1"),
        ("pruned_by", "u1"),
        ("reserved", "<u2"),
        ("subtree_nodes", "<i4"),
        ("deep_margin", "<i4"),
        ("sample_prob", "<f4"),
        ("search_id", "<u4"),
        ("features", "<f4", (NUM_FEATURES,)),
    ],
    align=False,
)

assert RECORD_DTYPE.itemsize == 200, f"Expected 200 bytes, got {RECORD_DTYPE.itemsize}"


def load_split_records(split_dir: Path | str, max_records: int | None = None) -> np.ndarray:
    """Load all .pbin shards in a split directory into a single structured numpy array."""
    split_path = Path(split_dir)
    shards = sorted(split_path.glob("*.pbin"))
    if not shards:
        raise FileNotFoundError(f"No .pbin shards found in {split_path}")

    chunks: list[np.ndarray] = []
    total = 0
    for shard in shards:
        size = shard.stat().st_size
        n = size // RECORD_DTYPE.itemsize
        if n == 0:
            continue
        arr = np.fromfile(shard, dtype=RECORD_DTYPE, count=n)
        if max_records is not None and total + len(arr) > max_records:
            arr = arr[: max_records - total]
        chunks.append(arr)
        total += len(arr)
        if max_records is not None and total >= max_records:
            break

    if not chunks:
        return np.empty(0, dtype=RECORD_DTYPE)
    return np.concatenate(chunks)


def summarize_split(name: str, data: np.ndarray) -> str:
    n = len(data)
    if n == 0:
        return f"[{name}] 0 records"
    fh = int(np.sum(data["outcome"] == 1))
    fl = int(np.sum(data["outcome"] == 0))
    ex = int(np.sum(data["outcome"] == 2))
    cut = data["cut_node"] == 1
    surprise = int(np.sum((cut & (data["outcome"] == 0)) | (~cut & (data["outcome"] == 1))))
    d6 = int(np.sum(data["depth"] >= 6))
    med_sub = float(np.median(data["subtree_nodes"]))
    mean_sub = float(np.mean(data["subtree_nodes"]))
    return (
        f"[{name}] n={n:,} | d>=6: {d6:,} ({100.0*d6/n:.1f}%) | "
        f"FH={100.0*fh/n:.1f}% FL={100.0*fl/n:.1f}% EX={100.0*ex/n:.2f}% | "
        f"surprise={100.0*surprise/n:.1f}% | subtree med={med_sub:.0f} mean={mean_sub:.0f}"
    )
