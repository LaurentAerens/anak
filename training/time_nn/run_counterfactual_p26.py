"""Phase 2.6 — Warm-TT Counterfactual Stockfish-Guided Telemetry Relabeler.

Plays full sequential games with two telemetry-enabled Anak instances (White & Black)
so both sides preserve 100% authentic warm TT, persisted TimeSearchHistory, and exact
1-to-1 alignment with TimeTelemetryRecord (200-byte .tbin records).

For every move played by Anak:
  1. Stockfish evaluates the position (fixed node budget, default 40k nodes).
  2. If Anak's move == SF best (or gap_cp <= 15) AND Anak already had that move
     stably at <= 55% of its search nodes -> label = EASY_MATCH (1).
  3. If SF's best move beats Anak's move by >= 50 cp -> immediately run a warm-TT
     counterfactual probe (`go nodes {2 * nodes_anak}`) on the SAME Anak process
     (note: `go nodes` does NOT emit a telemetry record!).
     - If Anak switches to a move within <= 15 cp of SF best (and holds it to the
       end of the probe) -> label = RECOVERED (2), with target_mult in [1.15, 1.50].
     - Otherwise -> label = BEYOND_HORIZON (3), target_mult = 1.0 (do not chase).

Saves verified 1-to-1 paired .npz shards (records + labels + gap_cp + target_mult).
"""

from __future__ import annotations

import argparse
import glob
import io
import math
import os
import random
import re
import subprocess
import time
from concurrent.futures import ProcessPoolExecutor, as_completed
from pathlib import Path

import chess
import chess.pgn
import numpy as np

from run_v22_sweep import EXPECTED_BYTES, RECORD_V22_DTYPE

INFO_RE = re.compile(
    r"depth\s+(\d+).*?score\s+(cp|mate)\s+(-?\d+).*?nodes\s+(\d+).*?time\s+(\d+).*?pv\s+([a-h][1-8][a-h][1-8][qrbn]?)"
)
SCORE_RE = re.compile(r"score\s+(cp|mate)\s+(-?\d+)")

LABEL_NORMAL = 0
LABEL_EASY_MATCH = 1
LABEL_RECOVERED = 2
LABEL_BEYOND_HORIZON = 3

# 4-regime TC mix matching Anak's 4-Bucket Validation Suite
TC_REGIMES = [
    ("blitz_5p05", 5000, 50, 0),
    ("ltc_15p15", 15000, 150, 0),
    ("sd_12p0", 12000, 0, 0),
    ("cyc_40in10", 10000, 0, 40),
]


class UciWorkerEngine:
    def __init__(self, path: str, hash_mb: int = 64, threads: int = 1, telemetry_prefix: str | None = None) -> None:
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
        if telemetry_prefix is not None:
            self._send("setoption name OwnBook value false")
            self._send(f"setoption name TimeTelemetryPath value {telemetry_prefix}")
            self._send("setoption name TimeTelemetryJitterPct value 0")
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

    def go_clock(self, pos_cmd: str, wtime: int, btime: int, winc: int, binc: int, mtg: int) -> tuple[str, int, int, list[dict]]:
        self._send(pos_cmd)
        cmd = f"go wtime {max(10, wtime)} btime {max(10, btime)} winc {max(0, winc)} binc {max(0, binc)}"
        if mtg > 0:
            cmd += f" movestogo {mtg}"
        t0 = time.perf_counter()
        self._send(cmd)
        lines = self._wait_for("bestmove")
        elapsed_ms = max(1, int((time.perf_counter() - t0) * 1000.0))
        return self._parse_search(lines, elapsed_ms)

    def go_nodes(self, pos_cmd: str, nodes: int) -> tuple[str, int, int, list[dict]]:
        self._send(pos_cmd)
        t0 = time.perf_counter()
        self._send(f"go nodes {max(100, nodes)}")
        lines = self._wait_for("bestmove")
        elapsed_ms = max(1, int((time.perf_counter() - t0) * 1000.0))
        return self._parse_search(lines, elapsed_ms)

    def _parse_search(self, lines: list[str], elapsed_ms: int) -> tuple[str, int, int, list[dict]]:
        by_depth: dict[int, dict] = {}
        best_move = ""
        max_nodes = 0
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
                    nd = int(m.group(4))
                    if nd > max_nodes:
                        max_nodes = nd
                    by_depth[d] = {
                        "depth": d,
                        "cp": cp,
                        "nodes": nd,
                        "time_ms": int(m.group(5)),
                        "move": m.group(6),
                    }
        iters = [by_depth[k] for k in sorted(by_depth)]
        if iters and max_nodes == 0:
            max_nodes = iters[-1]["nodes"]
        return best_move, elapsed_ms, max_nodes, iters

    def sf_best(self, pos_cmd: str, nodes: int) -> tuple[str, int]:
        self._send(pos_cmd)
        self._send(f"go nodes {nodes}")
        lines = self._wait_for("bestmove")
        best_move = ""
        last_cp = 0
        for line in lines:
            if line.startswith("bestmove"):
                parts = line.split()
                if len(parts) >= 2:
                    best_move = parts[1]
            elif line.startswith("info ") and "upperbound" not in line and "lowerbound" not in line:
                m = SCORE_RE.search(line)
                if m:
                    s_type, s_val = m.group(1), int(m.group(2))
                    last_cp = s_val if s_type == "cp" else (30000 - abs(s_val) if s_val > 0 else -30000 + abs(s_val))
        return best_move, last_cp

    def sf_score_move(self, pos_cmd: str, move: str, nodes: int) -> int:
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

    def close(self) -> None:
        try:
            self._send("quit")
            self.proc.wait(timeout=5)
        except Exception:
            self.proc.kill()


def load_openings(pgn_path: str, max_openings: int = 10000) -> list[list[str]]:
    openings: list[list[str]] = []
    with open(pgn_path, "r", encoding="utf-8", errors="ignore") as f:
        while len(openings) < max_openings:
            game = chess.pgn.read_game(f)
            if game is None:
                break
            moves = [m.uci() for m in game.mainline_moves()]
            if moves:
                openings.append(moves)
    return openings


def is_stable_early(iters: list[dict], best_move: str, total_nodes: int, early_frac: float = 0.55) -> bool:
    if not iters or total_nodes <= 0:
        return False
    thresh = total_nodes * early_frac
    early_idx = -1
    for i, it in enumerate(iters):
        if it["nodes"] <= thresh:
            early_idx = i
    if early_idx < 0:
        return False
    # All iterations from early_idx through the end must agree on best_move
    return all(iters[j]["move"] == best_move for j in range(early_idx, len(iters)))


def worker_run(args_tuple: tuple) -> dict:
    wid, anak_path, sf_path, out_dir, openings, num_games, sf_nodes, seed = args_tuple
    rng = random.Random(seed + wid * 1009)
    out_p = Path(out_dir)
    out_p.mkdir(parents=True, exist_ok=True)

    prefix_w = str(out_p / f"raw_w{wid:02d}_W")
    prefix_b = str(out_p / f"raw_w{wid:02d}_B")

    anak_w = UciWorkerEngine(anak_path, hash_mb=64, threads=1, telemetry_prefix=prefix_w)
    anak_b = UciWorkerEngine(anak_path, hash_mb=64, threads=1, telemetry_prefix=prefix_b)
    sf = UciWorkerEngine(sf_path, hash_mb=64, threads=1, telemetry_prefix=None)

    labels_w: list[tuple[int, int, float]] = []
    labels_b: list[tuple[int, int, float]] = []

    counts = {LABEL_NORMAL: 0, LABEL_EASY_MATCH: 0, LABEL_RECOVERED: 0, LABEL_BEYOND_HORIZON: 0}
    total_games_done = 0

    try:
        for g_idx in range(num_games):
            tc_name, base_ms, inc_ms, cyc_moves = TC_REGIMES[(wid + g_idx) % len(TC_REGIMES)]
            op_moves = openings[rng.randrange(len(openings))]

            board = chess.Board()
            uci_moves: list[str] = []
            for m_str in op_moves:
                mv = chess.Move.from_uci(m_str)
                if mv in board.legal_moves:
                    board.push(mv)
                    uci_moves.append(m_str)

            anak_w.new_game()
            anak_b.new_game()
            sf.new_game()

            wtime = base_ms
            btime = base_ms
            w_moves_in_cyc = 0
            b_moves_in_cyc = 0
            draw_adj_count = 0

            while not board.is_game_over(claim_draw=True) and len(uci_moves) < 260:
                is_white = board.turn == chess.WHITE
                eng = anak_w if is_white else anak_b
                lbl_list = labels_w if is_white else labels_b
                mtg = (cyc_moves - (w_moves_in_cyc if is_white else b_moves_in_cyc)) if cyc_moves > 0 else 0

                pos_cmd = "position startpos moves " + " ".join(uci_moves) if uci_moves else "position startpos"
                m_anak, elapsed_ms, nodes_anak, iters = eng.go_clock(pos_cmd, wtime, btime, inc_ms, inc_ms, mtg)

                # Update clocks
                if is_white:
                    wtime = max(10, wtime - elapsed_ms + inc_ms)
                    if cyc_moves > 0:
                        w_moves_in_cyc += 1
                        if w_moves_in_cyc >= cyc_moves:
                            w_moves_in_cyc = 0
                            wtime += base_ms
                else:
                    btime = max(10, btime - elapsed_ms + inc_ms)
                    if cyc_moves > 0:
                        b_moves_in_cyc += 1
                        if b_moves_in_cyc >= cyc_moves:
                            b_moves_in_cyc = 0
                            btime += base_ms

                # Validate move
                try:
                    mv_obj = chess.Move.from_uci(m_anak)
                except ValueError:
                    lbl_list.append((LABEL_NORMAL, 0, 1.0))
                    break
                if mv_obj not in board.legal_moves:
                    lbl_list.append((LABEL_NORMAL, 0, 1.0))
                    break

                # Adjudicate dead-even / decisive positions early to save time
                last_cp = iters[-1]["cp"] if iters else 0
                if abs(last_cp) <= 10 and len(uci_moves) >= 80:
                    draw_adj_count += 1
                else:
                    draw_adj_count = 0

                # Counterfactual Stockfish evaluation
                legal_count = board.legal_moves.count()
                lbl = LABEL_NORMAL
                gap_cp = 0
                target_mult = 1.0

                if legal_count > 1 and nodes_anak >= 400 and abs(last_cp) < 1500:
                    sf_best, sf_cp = sf.sf_best(pos_cmd, sf_nodes)
                    if m_anak == sf_best:
                        gap_cp = 0
                        if is_stable_early(iters, m_anak, nodes_anak, 0.55):
                            lbl = LABEL_EASY_MATCH
                            target_mult = 0.88
                    else:
                        anak_sf_cp = sf.sf_score_move(pos_cmd, m_anak, sf_nodes)
                        gap_cp = max(0, sf_cp - anak_sf_cp)
                        if gap_cp <= 15:
                            if is_stable_early(iters, m_anak, nodes_anak, 0.55):
                                lbl = LABEL_EASY_MATCH
                                target_mult = 0.88
                        elif gap_cp >= 35:
                            # Warm-TT Counterfactual 2x Extension Probe (does NOT write .tbin!)
                            # Exact gap_cp is saved in .npz so training can filter >= 35 or >= 50 cp.
                            probe_best, _, _, probe_iters = eng.go_nodes(pos_cmd, max(2000, nodes_anak * 2))
                            score_cache: dict[str, int] = {sf_best: sf_cp, m_anak: anak_sf_cp}

                            def move_gap(mv_s: str) -> int:
                                if mv_s not in score_cache:
                                    score_cache[mv_s] = sf.sf_score_move(pos_cmd, mv_s, sf_nodes)
                                return max(0, sf_cp - score_cache[mv_s])

                            if probe_best and move_gap(probe_best) <= 15:
                                # Find earliest probe iter where Anak found a <= 15 cp move and held <= 15 cp
                                found_nodes = None
                                for idx, pit in enumerate(probe_iters):
                                    if move_gap(pit["move"]) <= 15:
                                        if all(move_gap(probe_iters[j]["move"]) <= 15 for j in range(idx, len(probe_iters))):
                                            found_nodes = pit["nodes"]
                                            break
                                if found_nodes is not None:
                                    raw_ratio = (nodes_anak + found_nodes) / max(1, nodes_anak)
                                    lbl = LABEL_RECOVERED
                                    target_mult = float(min(1.50, max(1.15, raw_ratio)))
                                else:
                                    lbl = LABEL_BEYOND_HORIZON
                            else:
                                lbl = LABEL_BEYOND_HORIZON

                lbl_list.append((lbl, int(min(30000, gap_cp)), float(target_mult)))
                counts[lbl] += 1

                board.push(mv_obj)
                uci_moves.append(m_anak)

                if draw_adj_count >= 12 or abs(last_cp) >= 1200 and len(uci_moves) >= 60:
                    break

            total_games_done += 1
    finally:
        anak_w.close()
        anak_b.close()
        sf.close()

    # Load the flushed .tbin shards and assert exact 1-to-1 alignment!
    all_recs = []
    all_lbls = []
    all_gaps = []
    all_mults = []
    for side_tag, prefix, lbl_list in [("W", prefix_w, labels_w), ("B", prefix_b, labels_b)]:
        tbin_files = sorted(glob.glob(f"{prefix}*.tbin"))
        if not tbin_files:
            raise RuntimeError(f"Worker {wid} {side_tag}: no .tbin file found for prefix {prefix}")
        chunks = [
            np.fromfile(p, dtype=RECORD_V22_DTYPE, count=Path(p).stat().st_size // EXPECTED_BYTES)
            for p in tbin_files
            if Path(p).stat().st_size >= EXPECTED_BYTES
        ]
        recs = np.concatenate(chunks) if chunks else np.empty(0, dtype=RECORD_V22_DTYPE)
        if len(recs) != len(lbl_list):
            raise RuntimeError(
                f"Worker {wid} {side_tag}: alignment mismatch! tbin={len(recs)} vs labels={len(lbl_list)}"
            )
        all_recs.append(recs)
        all_lbls.append(np.array([x[0] for x in lbl_list], dtype=np.uint8))
        all_gaps.append(np.array([x[1] for x in lbl_list], dtype=np.int16))
        all_mults.append(np.array([x[2] for x in lbl_list], dtype=np.float32))
        # Clean up raw .tbin after packing into verified .npz
        for p in tbin_files:
            try:
                os.remove(p)
            except OSError:
                pass

    recs_cat = np.concatenate(all_recs)
    lbls_cat = np.concatenate(all_lbls)
    gaps_cat = np.concatenate(all_gaps)
    mults_cat = np.concatenate(all_mults)

    npz_path = out_p / f"cf_shard_{wid:02d}.npz"
    np.savez_compressed(npz_path, records=recs_cat, labels=lbls_cat, gap_cp=gaps_cat, target_mult=mults_cat)
    return {
        "wid": wid,
        "games": total_games_done,
        "moves": len(recs_cat),
        "counts": counts,
        "shard": str(npz_path),
    }


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--anak", default="artifacts/anak_p25g_tel/anak.exe")
    ap.add_argument("--sf", default="tools/fastchess/bin/stockfish.exe")
    ap.add_argument("--openings", default="tools/fastchess/8moves_v3.pgn")
    ap.add_argument("--out-dir", default="training/data/cf_p26")
    ap.add_argument("--games", type=int, default=480, help="Total sequential games across all workers")
    ap.add_argument("--workers", type=int, default=12)
    ap.add_argument("--sf-nodes", type=int, default=40000)
    ap.add_argument("--seed", type=int, default=2026)
    args = ap.parse_args()

    t0 = time.perf_counter()
    openings = load_openings(args.openings)
    print(f"[+] Loaded {len(openings):,} openings from {args.openings}")

    games_per_worker = max(1, math.ceil(args.games / args.workers))
    tasks = []
    remaining = args.games
    for wid in range(args.workers):
        g = min(games_per_worker, remaining)
        if g <= 0:
            break
        remaining -= g
        tasks.append((wid, args.anak, args.sf, args.out_dir, openings, g, args.sf_nodes, args.seed))

    tot_moves = 0
    tot_games = 0
    tot_counts = {LABEL_NORMAL: 0, LABEL_EASY_MATCH: 0, LABEL_RECOVERED: 0, LABEL_BEYOND_HORIZON: 0}

    with ProcessPoolExecutor(max_workers=len(tasks)) as ex:
        futs = [ex.submit(worker_run, t) for t in tasks]
        for fut in as_completed(futs):
            res = fut.result()
            tot_moves += res["moves"]
            tot_games += res["games"]
            for k, v in res["counts"].items():
                tot_counts[k] += v
            dt = time.perf_counter() - t0
            print(
                f"  [w{res['wid']:02d}] {res['games']}g {res['moves']:,}m | "
                f"EASY={res['counts'][LABEL_EASY_MATCH]} REC={res['counts'][LABEL_RECOVERED]} "
                f"BEYOND={res['counts'][LABEL_BEYOND_HORIZON]} | elapsed={dt:.1f}s"
            )

    dt = time.perf_counter() - t0
    print(f"\n=== P2.6 COUNTERFACTUAL DATAGEN COMPLETE ({tot_games}g, {tot_moves:,} moves in {dt:.1f}s) ===")
    for name, k in [
        ("NORMAL", LABEL_NORMAL),
        ("EASY_MATCH", LABEL_EASY_MATCH),
        ("RECOVERED", LABEL_RECOVERED),
        ("BEYOND_HORIZON", LABEL_BEYOND_HORIZON),
    ]:
        pct = tot_counts[k] / max(1, tot_moves) * 100.0
        print(f"  {name:16s}: {tot_counts[k]:7,} ({pct:5.2f}%)")


if __name__ == "__main__":
    main()
