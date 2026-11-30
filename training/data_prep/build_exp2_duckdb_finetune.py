"""Experiment 2: Build a 15M ArchV2 (.v2bin) fine-tune dataset combining:
  - Noise-filtered, 1-ply sign-balanced, real-WDL high-disagreement positions
    from Clover-3.1 (3397 Elo NNUE) games in weakness_finder.duckdb
  - Noise-filtered, 1-ply sign-balanced positions from weakness_training_st9.epd
  - ~98.5% strided sample from v2_train_300m.v2bin (with clean tail validation)
"""
import argparse
import os
import struct
import chess
import duckdb
import numpy as np

from build_weakness_finetune import (
    HEADER_FMT,
    REC_DTYPE,
    REC_SIZE,
    encode_board,
    load_clean_weakness_epd,
    sample_base_v2bin,
)


def encode_board_with_wdl(board: chess.Board, score_cp: int, wdl: int, ply: int):
    rec = encode_board(board, score_cp, ply)
    if rec is None:
        return None
    rec["wdl"] = wdl
    return rec


def load_duckdb_weakness(
    db_path: str,
    min_disagreement: float = 0.8,
    max_abs_eval: float = 12.0,
    min_depth: int = 8,
    max_pairs: int = 120_000,
) -> np.ndarray:
    con = duckdb.connect(db_path, read_only=True)
    # Include all opponents: all high-disagreement plies vs Clover-3.1, plus all loss/draw
    # high-disagreement plies across every other engine tier (2000-3350 Elo) in the DB.
    q = f"""
        SELECT p.fen_before, p.move_uci, p.opponent_eval, p.ply_number, g.result, m.opponent_name
        FROM plies p
        JOIN plies p_next ON p.game_id = p_next.game_id AND p_next.ply_number = p.ply_number + 1
        JOIN games g ON p.game_id = g.game_id
        JOIN matches m ON g.match_id = m.match_id
        WHERE p.is_anak_move = FALSE
          AND p.opponent_eval IS NOT NULL
          AND p.opponent_depth >= {min_depth}
          AND p.ply_number >= 16
          AND ABS(p.opponent_eval) <= {max_abs_eval}
          AND ABS(p_next.eval_disagreement) >= {min_disagreement}
          AND (m.opponent_name = 'Clover-3.1' OR g.result IN ('loss', 'draw'))
        ORDER BY HASH(p.ply_id)
    """
    rows = con.execute(q).fetchall()
    con.close()
    print(f"[+] DuckDB raw multi-opponent candidates: {len(rows):,}")

    recs = []
    pairs_kept = 0
    pos_cnt = neg_cnt = zero_cnt = 0
    opp_counts: dict[str, int] = {}

    for fen, move_uci, opp_eval_anak_pov, ply, anak_result, opp_name in rows:
        if pairs_kept >= max_pairs:
            break
        if not fen or not move_uci:
            continue
        try:
            board = chess.Board(fen)
        except Exception:
            continue
        if board.is_check():
            continue
        try:
            mv = chess.Move.from_uci(move_uci)
        except Exception:
            continue
        if mv not in board.legal_moves or board.is_capture(mv) or mv.promotion is not None:
            continue

        # opp_eval_anak_pov is in Anak's perspective (pawns).
        # On p (is_anak_move=FALSE), side-to-move is opponent -> score = -opp_eval_anak_pov * 100
        score_opp_stm = int(round(-opp_eval_anak_pov * 100.0))
        if abs(score_opp_stm) > 1200:
            continue

        if anak_result == "win":
            wdl_anak = 2
            wdl_opp = 0
        elif anak_result == "loss":
            wdl_anak = 0
            wdl_opp = 2
        else:
            wdl_anak = 1
            wdl_opp = 1

        r1 = encode_board_with_wdl(board, score_opp_stm, wdl_opp, int(ply))
        if r1 is None:
            continue
        recs.append(r1)
        if score_opp_stm > 0:
            pos_cnt += 1
        elif score_opp_stm < 0:
            neg_cnt += 1
        else:
            zero_cnt += 1

        # 1-ply sign balance: position after opponent's quiet move (Anak to move, score = +opp_eval_anak_pov * 100)
        board.push(mv)
        if not board.is_check():
            score_anak_stm = -score_opp_stm
            r2 = encode_board_with_wdl(board, score_anak_stm, wdl_anak, int(ply) + 1)
            if r2 is not None:
                recs.append(r2)
                if score_anak_stm > 0:
                    pos_cnt += 1
                elif score_anak_stm < 0:
                    neg_cnt += 1
                else:
                    zero_cnt += 1

        pairs_kept += 1
        opp_counts[opp_name] = opp_counts.get(opp_name, 0) + 1

    arr = np.array(recs, dtype=REC_DTYPE)
    top_opps = sorted(opp_counts.items(), key=lambda x: -x[1])[:8]
    print(
        f"[+] DuckDB multi-opponent filtered: {len(arr):,} clean records from {pairs_kept:,} quiet positions "
        f"(pos={pos_cnt:,}, zero={zero_cnt:,}, neg={neg_cnt:,})"
    )
    print(f"    Top opponents represented: {top_opps}")
    return arr


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--db", default="tools/anak_weakness_finder/weakness_finder.duckdb")
    ap.add_argument("--epd", default="training/data/weakness_training_st9.epd")
    ap.add_argument("--base", default="training/data/v2_train_300m.v2bin")
    ap.add_argument("--output", default="training/data/exp2_duckdb_15m.v2bin")
    ap.add_argument("--total", type=int, default=15_000_000)
    ap.add_argument("--min-disagreement", type=float, default=0.8)
    ap.add_argument("--max-pairs", type=int, default=120_000)
    ap.add_argument("--seed", type=int, default=20261201)
    args = ap.parse_args()

    db_recs = load_duckdb_weakness(
        args.db,
        min_disagreement=args.min_disagreement,
        max_pairs=args.max_pairs,
    )
    st9_recs = load_clean_weakness_epd(args.epd, max_abs_ce=1200, sign_balance=True)
    weak = np.concatenate([db_recs, st9_recs])

    # train_v2.cu takes val_records = min(2_000_000, total // 50) from the tail
    val_count = min(2_000_000, args.total // 50)
    train_total = args.total - val_count
    base_train_needed = train_total - len(weak)
    assert base_train_needed > 0, "Total dataset too small for weakness records"

    base = sample_base_v2bin(args.base, base_train_needed + val_count, seed=args.seed)
    base_train = base[:base_train_needed]
    base_val = base[base_train_needed:]

    train_mix = np.concatenate([base_train, weak])
    rng = np.random.default_rng(args.seed)
    rng.shuffle(train_mix)

    os.makedirs(os.path.dirname(args.output), exist_ok=True)
    with open(args.output, "wb") as f:
        hdr = struct.pack(HEADER_FMT, b"ANAKV2BN", 1, REC_SIZE, args.total, b"\x00" * 40)
        f.write(hdr)
        f.write(train_mix.tobytes())
        f.write(base_val.tobytes())

    pct = 100.0 * len(weak) / len(train_mix)
    print(
        f"[+] Wrote {args.output}: {args.total:,} total records "
        f"(train={len(train_mix):,} with {len(weak):,} weakness = {pct:.2f}%, clean val={len(base_val):,})"
    )


if __name__ == "__main__":
    main()
