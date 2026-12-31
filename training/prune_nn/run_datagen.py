"""Stage 1 PruneNet Telemetry Data Generator.

Extracts diverse opening/middlegame/endgame FENs from Anak PGNs (strictly split by game_id
into 70% Train / 15% Val / 15% Test), runs parallel Anak telemetry workers at fixed depth,
and produces compact 200-byte .pbin shards for Stage 2 training.

Usage:
  python training/prune_nn/run_datagen.py --num-positions 3000 --depth 12 --workers 8
"""

from __future__ import annotations

import argparse
import os
import random
import subprocess
import sys
import time
from concurrent.futures import ThreadPoolExecutor, as_completed
from pathlib import Path

import chess.pgn

from dataset import load_split_records, summarize_split


def extract_fens_by_game(
    pgn_dirs: list[Path],
    target_positions: int,
    positions_per_game: int = 4,
    min_ply: int = 12,
    max_ply: int = 110,
    seed: int = 42,
) -> list[list[str]]:
    """Extract lists of FENs grouped by game so Train/Val/Test never share a game."""
    rng = random.Random(seed)
    pgn_files: list[Path] = []
    for d in pgn_dirs:
        if d.is_file() and d.suffix.lower() == ".pgn":
            pgn_files.append(d)
        elif d.is_dir():
            pgn_files.extend(sorted(d.rglob("*.pgn")))

    rng.shuffle(pgn_files)
    games_fens: list[list[str]] = []
    total_fens = 0
    seen_fens: set[str] = set()

    for pgn_path in pgn_files:
        if total_fens >= target_positions:
            break
        try:
            with pgn_path.open("r", encoding="utf-8", errors="ignore") as f:
                while total_fens < target_positions:
                    game = chess.pgn.read_game(f)
                    if game is None:
                        break
                    board = game.board()
                    candidates: list[str] = []
                    ply = 0
                    for move in game.mainline_moves():
                        board.push(move)
                        ply += 1
                        if min_ply <= ply <= max_ply and not board.is_check() and not board.is_game_over():
                            # Require non-pawn material for side to move
                            stm = board.turn
                            has_npm = bool(
                                board.pieces(chess.KNIGHT, stm)
                                | board.pieces(chess.BISHOP, stm)
                                | board.pieces(chess.ROOK, stm)
                                | board.pieces(chess.QUEEN, stm)
                            )
                            if has_npm:
                                candidates.append(board.fen())
                    if not candidates:
                        continue
                    k = min(positions_per_game, len(candidates))
                    picked = rng.sample(candidates, k)
                    unique_picked = [fen for fen in picked if fen not in seen_fens]
                    if unique_picked:
                        seen_fens.update(unique_picked)
                        games_fens.append(unique_picked)
                        total_fens += len(unique_picked)
        except Exception as exc:
            print(f"[warn] Skipping {pgn_path}: {exc}", file=sys.stderr)

    return games_fens


def run_worker(
    worker_id: int,
    split_name: str,
    fens: list[str],
    engine_path: Path,
    out_dir: Path,
    depth: int,
    hash_mb: int,
    min_depth: int,
    routine_pct: int,
) -> tuple[str, int, int, float]:
    """Run one persistent Anak UCI process over a chunk of FENs."""
    t0 = time.perf_counter()
    split_dir = out_dir / split_name
    split_dir.mkdir(parents=True, exist_ok=True)
    shard_prefix = split_dir / f"{split_name}_w{worker_id:02d}.pbin"

    env = os.environ.copy()
    env["PRUNE_TELEMETRY_PATH"] = str(shard_prefix)
    env["PRUNE_TELEMETRY_MIN_DEPTH"] = str(min_depth)
    env["PRUNE_TELEMETRY_ROUTINE_PCT"] = str(routine_pct)

    proc = subprocess.Popen(
        [str(engine_path)],
        stdin=subprocess.PIPE,
        stdout=subprocess.PIPE,
        stderr=subprocess.DEVNULL,
        text=True,
        bufsize=1,
        env=env,
    )
    assert proc.stdin is not None and proc.stdout is not None

    def send(cmd: str) -> None:
        proc.stdin.write(cmd + "\n")
        proc.stdin.flush()

    def wait_for(token: str) -> None:
        while True:
            line = proc.stdout.readline()
            if not line:
                raise RuntimeError(f"Engine exited unexpectedly while waiting for '{token}'")
            if line.startswith(token):
                return

    send("uci")
    wait_for("uciok")
    send(f"setoption name Hash value {hash_mb}")
    send("setoption name Threads value 1")
    send("setoption name OwnBook value false")
    send("isready")
    wait_for("readyok")

    completed = 0
    for fen in fens:
        send("ucinewgame")
        send(f"position fen {fen}")
        send(f"go depth {depth}")
        wait_for("bestmove")
        completed += 1

    send("quit")
    proc.wait(timeout=30)
    elapsed = time.perf_counter() - t0
    return (split_name, worker_id, completed, elapsed)


def main() -> None:
    parser = argparse.ArgumentParser(description="Stage 1 PruneNet telemetry dataset generator.")
    parser.add_argument("--engine", type=Path, default=Path("artifacts/anak_prune_telemetry/anak.exe"))
    parser.add_argument("--pgn-dir", type=Path, nargs="+", default=[Path("tools/fastchess/results")])
    parser.add_argument("--out", type=Path, default=Path("training/data/prune_telemetry_v1"))
    parser.add_argument("--num-positions", type=int, default=3000)
    parser.add_argument("--positions-per-game", type=int, default=4)
    parser.add_argument("--depth", type=int, default=12)
    parser.add_argument("--hash", type=int, default=64)
    parser.add_argument("--min-depth", type=int, default=4)
    parser.add_argument("--train-routine-pct", type=int, default=20, help="Subsample % for routine train nodes")
    parser.add_argument("--workers", type=int, default=8)
    parser.add_argument("--seed", type=int, default=42)
    args = parser.parse_args()

    if not args.engine.exists():
        raise FileNotFoundError(f"Telemetry engine not found: {args.engine}")

    print(f"Extracting ~{args.num_positions} positions from {args.pgn_dir} ...")
    games_fens = extract_fens_by_game(
        args.pgn_dir,
        target_positions=args.num_positions,
        positions_per_game=args.positions_per_game,
        seed=args.seed,
    )
    rng = random.Random(args.seed)
    rng.shuffle(games_fens)

    n_games = len(games_fens)
    n_train = int(n_games * 0.70)
    n_val = int(n_games * 0.15)
    train_fens = [fen for g in games_fens[:n_train] for fen in g]
    val_fens = [fen for g in games_fens[n_train : n_train + n_val] for fen in g]
    test_fens = [fen for g in games_fens[n_train + n_val :] for fen in g]

    print(
        f"Split {n_games} games -> "
        f"train={len(train_fens)} val={len(val_fens)} test={len(test_fens)} positions"
    )

    args.out.mkdir(parents=True, exist_ok=True)
    for split_name, fens in [("train", train_fens), ("val", val_fens), ("test", test_fens)]:
        (args.out / f"{split_name}_fens.txt").write_text("\n".join(fens) + "\n", encoding="utf-8")

    # Clean old shards if re-running into the same directory
    for split_name in ("train", "val", "test"):
        sdir = args.out / split_name
        if sdir.exists():
            for old in sdir.glob("*.pbin"):
                old.unlink()

    tasks: list[tuple[int, str, list[str], int]] = []
    split_specs = [
        ("train", train_fens, args.train_routine_pct),
        ("val", val_fens, 100),
        ("test", test_fens, 100),
    ]
    wid = 0
    for split_name, fens, routine_pct in split_specs:
        if not fens:
            continue
        # Distribute chunks proportionally across workers
        n_chunks = max(1, min(args.workers, len(fens) // 25))
        if split_name == "train":
            n_chunks = max(1, min(args.workers, len(fens)))
        for c in range(n_chunks):
            chunk = fens[c::n_chunks]
            if chunk:
                tasks.append((wid, split_name, chunk, routine_pct))
                wid += 1

    t_start = time.perf_counter()
    print(f"Launching {len(tasks)} worker chunks across {args.workers} threads (depth={args.depth}, min_depth={args.min_depth})...")
    with ThreadPoolExecutor(max_workers=args.workers) as pool:
        futures = [
            pool.submit(
                run_worker,
                w_id,
                s_name,
                chunk,
                args.engine,
                args.out,
                args.depth,
                args.hash,
                args.min_depth,
                r_pct,
            )
            for (w_id, s_name, chunk, r_pct) in tasks
        ]
        for fut in as_completed(futures):
            s_name, w_id, count, secs = fut.result()
            print(f"  done [{s_name} w{w_id:02d}]: {count} FENs in {secs:.1f}s ({count/max(secs,1e-6):.1f} pos/s)")

    total_secs = time.perf_counter() - t_start
    print(f"\nCompleted datagen in {total_secs:.1f}s. Dataset summary:")
    for split_name in ("train", "val", "test"):
        data = load_split_records(args.out / split_name)
        print(" ", summarize_split(split_name, data))


if __name__ == "__main__":
    main()
