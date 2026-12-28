"""Phase 2 Signal 2 (P2.10) — Sequential Warm-TT Stockfish Disagreement Blending.

Plays full sequential games with two telemetry-enabled Anak processes (White & Black)
to preserve authentic warm TT and exact 1-to-1 alignment with 200-byte .tbin records.
On every move, replays the EXACT same position + clock state to a warm-TT Stockfish
process to record `t_sf` alongside `t_anak`, and computes the asymmetric blend target
from `label_sf_teacher.blend_asymmetric_ratio`.
"""

from __future__ import annotations

import argparse
import glob
import math
import os
import random
import time
from concurrent.futures import ProcessPoolExecutor, as_completed
from pathlib import Path

import chess
import numpy as np

from label_sf_teacher import blend_asymmetric_ratio
from run_counterfactual_p26 import TC_REGIMES, UciWorkerEngine, load_openings
from run_v22_sweep import EXPECTED_BYTES, RECORD_V22_DTYPE


def worker_run(args_tuple: tuple) -> dict:
    wid, anak_path, sf_path, out_dir, openings, num_games, seed = args_tuple
    rng = random.Random(seed + wid * 2029)
    out_p = Path(out_dir)
    out_p.mkdir(parents=True, exist_ok=True)

    prefix_w = str(out_p / f"blend_w{wid:02d}_W")
    prefix_b = str(out_p / f"blend_w{wid:02d}_B")

    anak_w = UciWorkerEngine(anak_path, hash_mb=64, threads=1, telemetry_prefix=prefix_w)
    anak_b = UciWorkerEngine(anak_path, hash_mb=64, threads=1, telemetry_prefix=prefix_b)
    sf_w = UciWorkerEngine(sf_path, hash_mb=64, threads=1, telemetry_prefix=None)
    sf_b = UciWorkerEngine(sf_path, hash_mb=64, threads=1, telemetry_prefix=None)

    sf_ms_w: list[int] = []
    sf_ms_b: list[int] = []
    anak_ms_w: list[int] = []
    anak_ms_b: list[int] = []

    games_done = 0
    try:
        for g_idx in range(num_games):
            _, base_ms, inc_ms, cyc_moves = TC_REGIMES[(wid + g_idx) % len(TC_REGIMES)]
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
            sf_w.new_game()
            sf_b.new_game()

            wtime = base_ms
            btime = base_ms
            w_cyc = 0
            b_cyc = 0
            draw_adj = 0

            while not board.is_game_over(claim_draw=True) and len(uci_moves) < 220:
                is_white = board.turn == chess.WHITE
                eng = anak_w if is_white else anak_b
                sf_eng = sf_w if is_white else sf_b
                mtg = (cyc_moves - (w_cyc if is_white else b_cyc)) if cyc_moves > 0 else 0

                pos_cmd = "position startpos moves " + " ".join(uci_moves) if uci_moves else "position startpos"
                m_anak, elapsed_ms, nodes_anak, iters = eng.go_clock(pos_cmd, wtime, btime, inc_ms, inc_ms, mtg)

                # Ask warm-TT Stockfish how long IT would spend at the exact same clock state
                # (skip forced single-move / ultra-low-time states to save CPU)
                sf_elapsed = 0
                if board.legal_moves.count() > 1 and (wtime if is_white else btime) >= 400 and nodes_anak >= 400:
                    _, sf_elapsed, _, _ = sf_eng.go_clock(pos_cmd, wtime, btime, inc_ms, inc_ms, mtg)

                if is_white:
                    sf_ms_w.append(sf_elapsed)
                    anak_ms_w.append(elapsed_ms)
                    wtime = max(10, wtime - elapsed_ms + inc_ms)
                    if cyc_moves > 0:
                        w_cyc += 1
                        if w_cyc >= cyc_moves:
                            w_cyc = 0
                            wtime += base_ms
                else:
                    sf_ms_b.append(sf_elapsed)
                    anak_ms_b.append(elapsed_ms)
                    btime = max(10, btime - elapsed_ms + inc_ms)
                    if cyc_moves > 0:
                        b_cyc += 1
                        if b_cyc >= cyc_moves:
                            b_cyc = 0
                            btime += base_ms

                try:
                    mv_obj = chess.Move.from_uci(m_anak)
                except ValueError:
                    break
                if mv_obj not in board.legal_moves:
                    break

                last_cp = iters[-1]["cp"] if iters else 0
                if abs(last_cp) <= 10 and len(uci_moves) >= 80:
                    draw_adj += 1
                else:
                    draw_adj = 0

                board.push(mv_obj)
                uci_moves.append(m_anak)

                if draw_adj >= 12 or (abs(last_cp) >= 1200 and len(uci_moves) >= 60):
                    break

            games_done += 1
    finally:
        anak_w.close()
        anak_b.close()
        sf_w.close()
        sf_b.close()

    all_recs, all_sf_ms, all_ak_ms = [], [], []
    for side_tag, prefix, sf_l, ak_l in [("W", prefix_w, sf_ms_w, anak_ms_w), ("B", prefix_b, sf_ms_b, anak_ms_b)]:
        tbins = sorted(glob.glob(f"{prefix}*.tbin"))
        chunks = [
            np.fromfile(p, dtype=RECORD_V22_DTYPE, count=Path(p).stat().st_size // EXPECTED_BYTES)
            for p in tbins
            if Path(p).stat().st_size >= EXPECTED_BYTES
        ]
        recs = np.concatenate(chunks) if chunks else np.empty(0, dtype=RECORD_V22_DTYPE)
        if len(recs) != len(sf_l):
            raise RuntimeError(f"Worker {wid} {side_tag}: alignment mismatch tbin={len(recs)} vs sf={len(sf_l)}")
        all_recs.append(recs)
        all_sf_ms.append(np.array(sf_l, dtype=np.int32))
        all_ak_ms.append(np.array(ak_l, dtype=np.int32))
        for p in tbins:
            try:
                os.remove(p)
            except OSError:
                pass

    recs_cat = np.concatenate(all_recs)
    sf_cat = np.concatenate(all_sf_ms)
    ak_cat = np.concatenate(all_ak_ms)
    out_npz = out_p / f"blend_shard_{wid:02d}.npz"
    np.savez_compressed(out_npz, records=recs_cat, sf_ms=sf_cat, anak_ms=ak_cat)
    n_valid_sf = int((sf_cat > 0).sum())
    return {"wid": wid, "games": games_done, "moves": len(recs_cat), "sf_labeled": n_valid_sf, "shard": str(out_npz)}


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--anak", default="artifacts/anak_p25g_tel/anak.exe")
    ap.add_argument("--sf", default="tools/fastchess/bin/stockfish.exe")
    ap.add_argument("--openings", default="tools/fastchess/8moves_v3.pgn")
    ap.add_argument("--out-dir", default="training/data/sf_blend_p210")
    ap.add_argument("--games", type=int, default=240)
    ap.add_argument("--workers", type=int, default=12)
    ap.add_argument("--seed", type=int, default=777)
    args = ap.parse_args()

    t0 = time.perf_counter()
    openings = load_openings(args.openings)
    gpw = max(1, math.ceil(args.games / args.workers))
    tasks = []
    rem = args.games
    for wid in range(args.workers):
        g = min(gpw, rem)
        if g <= 0:
            break
        rem -= g
        tasks.append((wid, args.anak, args.sf, args.out_dir, openings, g, args.seed))

    tot_m = tot_sf = tot_g = 0
    with ProcessPoolExecutor(max_workers=len(tasks)) as ex:
        futs = [ex.submit(worker_run, t) for t in tasks]
        for fut in as_completed(futs):
            r = fut.result()
            tot_g += r["games"]
            tot_m += r["moves"]
            tot_sf += r["sf_labeled"]
            print(f"  [w{r['wid']:02d}] {r['games']}g {r['moves']:,}m sf_labeled={r['sf_labeled']:,} ({time.perf_counter()-t0:.1f}s)")
    print(f"\n=== P2.10 SF WARM-TT BLEND DATAGEN COMPLETE ({tot_g}g, {tot_m:,}m, {tot_sf:,} SF-labeled in {time.perf_counter()-t0:.1f}s) ===")


if __name__ == "__main__":
    main()
