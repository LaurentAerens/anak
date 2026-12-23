"""Stockfish teacher & counterfactual oracle labeler for TimeNet v2 and StopNet v2.

Implements two complementary signals using tools/fastchess/bin/stockfish.exe:
  1. Counterfactual Oracle (`oracle`):
     For positions sampled from PGN games, runs Anak to a deeper depth cap recording
     (bestMove[d], time[d], nodes[d]) at every ply d = 4..D_max. Scores each unique
     candidate bestMove[d] with Stockfish (fixed node budget) to compute:
       - t_opt: earliest ply where Anak's move is within <= 15 cp of Anak's best found move
       - voi_cp[d]: exact centipawn gain from searching deeper: max(0, score(best) - score(move[d]))
  2. Asymmetric Warm-TT Blending (`blend`):
     Replays full games sequentially with Stockfish preserving warm TT at identical clocks,
     recording r_sf = log(t_sf / t_base) for asymmetric blending against Anak's spend.

Outputs compact JSONL shards ready for train_v2.py and train_stopnet.py.
"""

from __future__ import annotations

import argparse
import json
import math
import re
import subprocess
import time
from concurrent.futures import ProcessPoolExecutor, as_completed
from pathlib import Path

MOVE_RE = re.compile(r"\b([a-h][1-8][a-h][1-8][qrbn]?)\b")
INFO_RE = re.compile(
    r"depth\s+(\d+).*?score\s+(cp|mate)\s+(-?\d+).*?nodes\s+(\d+).*?time\s+(\d+).*?pv\s+([a-h][1-8][a-h][1-8][qrbn]?)"
)
SCORE_RE = re.compile(r"score\s+(cp|mate)\s+(-?\d+)")


class UciEngine:
    def __init__(self, path: str, hash_mb: int = 64, threads: int = 1) -> None:
        self.proc = subprocess.Popen(
            [path],
            stdin=subprocess.PIPE,
            stdout=subprocess.PIPE,
            stderr=subprocess.DEVNULL,
            text=True,
            bufsize=1,
        )
        self._send("uci")
        self._wait_for("uciok")
        self._send(f"setoption name Hash value {hash_mb}")
        self._send(f"setoption name Threads value {threads}")
        self._send("isready")
        self._wait_for("readyok")

    def _send(self, cmd: str) -> None:
        assert self.proc.stdin is not None
        self.proc.stdin.write(cmd + "\n")
        self.proc.stdin.flush()

    def _wait_for(self, token: str) -> list[str]:
        assert self.proc.stdout is not None
        lines: list[str] = []
        while True:
            line = self.proc.stdout.readline()
            if not line:
                break
            line = line.strip()
            lines.append(line)
            if line.startswith(token):
                break
        return lines

    def new_game(self) -> None:
        self._send("ucinewgame")
        self._send("isready")
        self._wait_for("readyok")

    def search_depths(self, pos_cmd: str, max_depth: int, max_nodes: int = 0) -> tuple[list[dict], str]:
        self._send(pos_cmd)
        go = f"go depth {max_depth}" if max_nodes <= 0 else f"go nodes {max_nodes}"
        self._send(go)
        lines = self._wait_for("bestmove")
        by_depth: dict[int, dict] = {}
        best_move = ""
        for line in lines:
            if line.startswith("bestmove"):
                parts = line.split()
                if len(parts) >= 2:
                    best_move = parts[1]
            elif line.startswith("info ") and " pv " in line and "upperbound" not in line and "lowerbound" not in line:
                m = INFO_RE.search(line)
                if m:
                    d = int(m.group(1))
                    s_type, s_val = m.group(2), int(m.group(3))
                    cp = s_val if s_type == "cp" else (30000 - abs(s_val) if s_val > 0 else -30000 + abs(s_val))
                    by_depth[d] = {
                        "depth": d,
                        "cp": cp,
                        "nodes": int(m.group(4)),
                        "time_ms": int(m.group(5)),
                        "move": m.group(6),
                    }
        return [by_depth[k] for k in sorted(by_depth)], best_move

    def score_move_sf(self, pos_cmd: str, move: str, nodes: int) -> int:
        """Scores a specific move from the side-to-move's perspective (negates opponent's eval)."""
        if " moves " in pos_cmd:
            self._send(f"{pos_cmd} {move}")
        else:
            self._send(f"{pos_cmd} moves {move}")
        self._send(f"go nodes {nodes}")
        lines = self._wait_for("bestmove")
        last_cp = 0
        for line in lines:
            if line.startswith("info ") and "upperbound" not in line and "lowerbound" not in line:
                m = SCORE_RE.search(line)
                if m:
                    s_type, s_val = m.group(1), int(m.group(2))
                    last_cp = s_val if s_type == "cp" else (30000 - abs(s_val) if s_val > 0 else -30000 + abs(s_val))
        return -last_cp

    def go_clock(self, pos_cmd: str, wtime: int, btime: int, winc: int, binc: int, mtg: int = 0) -> tuple[str, int, int, int]:
        self._send(pos_cmd)
        cmd = f"go wtime {max(10, wtime)} btime {max(10, btime)} winc {max(0, winc)} binc {max(0, binc)}"
        if mtg > 0:
            cmd += f" movestogo {mtg}"
        t0 = time.perf_counter()
        self._send(cmd)
        lines = self._wait_for("bestmove")
        elapsed_ms = int((time.perf_counter() - t0) * 1000.0)
        best_move = ""
        last_depth = 0
        last_nodes = 0
        for line in lines:
            if line.startswith("bestmove"):
                parts = line.split()
                if len(parts) >= 2:
                    best_move = parts[1]
            elif line.startswith("info "):
                m = INFO_RE.search(line)
                if m:
                    last_depth = int(m.group(1))
                    last_nodes = int(m.group(4))
        return best_move, elapsed_ms, last_depth, last_nodes

    def close(self) -> None:
        try:
            self._send("quit")
            self.proc.wait(timeout=3)
        except Exception:
            self.proc.kill()


def blend_asymmetric_ratio(r_anak: float, r_sf: float, had_anak_crisis: bool) -> tuple[float, float]:
    """Returns (blended_log_ratio, loss_weight) implementing the asymmetric disagreement rules."""
    gap = r_sf - r_anak
    if abs(gap) < 0.25:
        return 0.5 * (r_anak + r_sf), 1.5
    if gap >= 0.25:
        # Stockfish spent much more -> Anak likely under-spent on a critical position
        return 0.30 * r_anak + 0.70 * r_sf, 1.5
    # Stockfish spent much less
    if had_anak_crisis:
        # Keep Anak's higher spend because Anak's own search needed fail-low/flip resolution
        return r_anak, 1.25
    return 0.40 * r_anak + 0.60 * r_sf, 1.25


def _oracle_worker(args: tuple[str, str, list[str], int, int, int]) -> list[dict]:
    anak_path, sf_path, fens, anak_depth, sf_nodes, hash_mb = args
    anak = UciEngine(anak_path, hash_mb=hash_mb, threads=1)
    sf = UciEngine(sf_path, hash_mb=hash_mb, threads=1)
    out: list[dict] = []
    try:
        for fen in fens:
            anak.new_game()
            sf.new_game()
            pos_cmd = f"position fen {fen}"
            iters, final_bm = anak.search_depths(pos_cmd, max_depth=anak_depth)
            iters = [it for it in iters if it["depth"] >= 4]
            if not iters or not final_bm:
                continue

            unique_moves = sorted({it["move"] for it in iters})
            move_scores: dict[str, int] = {}
            for mv in unique_moves:
                move_scores[mv] = sf.score_move_sf(pos_cmd, mv, nodes=sf_nodes)

            best_sf_score = max(move_scores.values())
            # Earliest ply staying within 15 cp of best achievable Anak move through the end
            opt_idx = len(iters) - 1
            for i in range(len(iters)):
                if all(best_sf_score - move_scores[iters[j]["move"]] <= 15 for j in range(i, len(iters))):
                    opt_idx = i
                    break

            t_opt = iters[opt_idx]["time_ms"]
            d_opt = iters[opt_idx]["depth"]
            for it in iters:
                it["voi_cp"] = max(0, best_sf_score - move_scores[it["move"]])

            out.append(
                {
                    "fen": fen,
                    "final_move": final_bm,
                    "d_opt": d_opt,
                    "t_opt_ms": t_opt,
                    "best_sf_cp": best_sf_score,
                    "iters": iters,
                }
            )
    finally:
        anak.close()
        sf.close()
    return out


def extract_fens_from_epd(path: Path, max_positions: int) -> list[str]:
    fens: list[str] = []
    with path.open("r", encoding="utf-8", errors="replace") as f:
        for line in f:
            s = line.strip()
            if not s:
                continue
            parts = s.split()
            if len(parts) >= 4:
                fens.append(" ".join(parts[:6]) if len(parts) >= 6 else " ".join(parts[:4]) + " 0 1")
            if len(fens) >= max_positions:
                break
    return fens


def extract_fens_from_pgn(paths: list[Path], max_positions: int, seed: int = 42) -> list[str]:
    import random
    import chess.pgn

    rng = random.Random(seed)
    candidates: list[str] = []
    for p in paths:
        if not p.exists():
            continue
        with p.open("r", encoding="utf-8", errors="replace") as f:
            while True:
                game = chess.pgn.read_game(f)
                if game is None:
                    break
                board = game.board()
                game_fens: list[str] = []
                for ply_idx, move in enumerate(game.mainline_moves()):
                    board.push(move)
                    if 16 <= ply_idx <= 120 and not board.is_game_over():
                        game_fens.append(board.fen())
                if game_fens:
                    k = min(3, len(game_fens))
                    candidates.extend(rng.sample(game_fens, k))
    rng.shuffle(candidates)
    return candidates[:max_positions]


def main() -> None:
    ap = argparse.ArgumentParser(description="Stockfish counterfactual oracle & asymmetric teacher labeler.")
    ap.add_argument("--anak", type=str, default="artifacts/anak_timenet_v2/anak.exe")
    ap.add_argument("--stockfish", type=str, default="tools/fastchess/bin/stockfish.exe")
    ap.add_argument("--epd", type=str, default="tools/fastchess/openings.epd")
    ap.add_argument("--pgn", action="append", default=[], help="Optional PGN file(s) to sample real mid/endgame FENs")
    ap.add_argument("--out", type=str, default="training/data/sf_oracle/oracle_labels.jsonl")
    ap.add_argument("--positions", type=int, default=500)
    ap.add_argument("--anak-depth", type=int, default=14)
    ap.add_argument("--sf-nodes", type=int, default=150000)
    ap.add_argument("--hash", type=int, default=64)
    ap.add_argument("--workers", type=int, default=4)
    args = ap.parse_args()

    out_path = Path(args.out)
    out_path.parent.mkdir(parents=True, exist_ok=True)
    if args.pgn:
        fens = extract_fens_from_pgn([Path(p) for p in args.pgn], args.positions)
        print(f"[+] Sampled {len(fens):,} mid/endgame FENs from {len(args.pgn)} PGN file(s)")
    else:
        fens = extract_fens_from_epd(Path(args.epd), args.positions)
    if not fens:
        raise SystemExit("No positions loaded.")

    chunk_size = max(1, math.ceil(len(fens) / args.workers))
    chunks = [fens[i : i + chunk_size] for i in range(0, len(fens), chunk_size)]
    t0 = time.perf_counter()
    results: list[dict] = []
    with ProcessPoolExecutor(max_workers=args.workers) as pool:
        futs = [
            pool.submit(_oracle_worker, (args.anak, args.stockfish, ch, args.anak_depth, args.sf_nodes, args.hash))
            for ch in chunks
        ]
        for fut in as_completed(futs):
            batch = fut.result()
            results.extend(batch)
            print(f"[+] Progress: {len(results):,}/{len(fens):,} positions labeled ({time.perf_counter()-t0:.1f}s)")

    with out_path.open("w", encoding="utf-8") as f:
        for rec in results:
            f.write(json.dumps(rec) + "\n")
    print(f"[+] Saved {len(results):,} oracle records to {out_path}")


if __name__ == "__main__":
    main()
