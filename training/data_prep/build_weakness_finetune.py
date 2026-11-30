"""Build a mixed ArchV2 (.v2bin) fine-tune dataset combining clean, sign-balanced
weakness positions with a strided sample from v2_train_300m.v2bin.
"""
import argparse
import os
import random
import re
import struct
import numpy as np
import chess

HEADER_FMT = "<8sIIQ40s"
HEADER_SIZE = 64
REC_SIZE = 136
REC_DTYPE = np.dtype(
    [
        ("our_idx", "<u2", (32,)),
        ("their_idx", "<u2", (32,)),
        ("score_cp", "<i2"),
        ("wdl", "u1"),
        ("output_bucket", "u1"),
        ("piece_count", "u1"),
        ("our_count", "u1"),
        ("their_count", "u1"),
        ("ply", "u1"),
    ],
    align=False,
)
assert REC_DTYPE.itemsize == REC_SIZE


def get_king_bucket(sq: int) -> int:
    f = sq & 7
    r = sq >> 3
    folded = (7 - f) if f >= 4 else f
    return ((r >> 1) << 2) | folded


def encode_board(board: chess.Board, score_cp: int, ply: int) -> np.ndarray | None:
    wk = board.king(chess.WHITE)
    bk = board.king(chess.BLACK)
    if wk is None or bk is None:
        return None

    w_bucket = get_king_bucket(wk)
    b_bucket = get_king_bucket(bk ^ 56)
    w_flip = 7 if (wk & 4) else 0
    b_flip = 7 if (bk & 4) else 0
    w_off = w_bucket * 768
    b_off = b_bucket * 768

    our_idx = np.full(32, 0xFFFF, dtype=np.uint16)
    their_idx = np.full(32, 0xFFFF, dtype=np.uint16)
    white_turn = board.turn == chess.WHITE

    idx = 0
    for sq, piece in board.piece_map().items():
        if idx >= 32:
            break
        p_idx = piece.piece_type - 1  # 0=P, 1=N, 2=B, 3=R, 4=Q, 5=K
        c_idx = 0 if piece.color == chess.WHITE else 1
        w_feat = w_off + (((c_idx * 6) + p_idx) << 6) + (sq ^ w_flip)
        b_feat = b_off + ((((1 - c_idx) * 6) + p_idx) << 6) + ((sq ^ 56) ^ b_flip)
        if white_turn:
            our_idx[idx] = w_feat
            their_idx[idx] = b_feat
        else:
            our_idx[idx] = b_feat
            their_idx[idx] = w_feat
        idx += 1

    if idx < 2:
        return None

    sc = max(-3000, min(3000, int(score_cp)))
    wdl = 2 if sc > 150 else (0 if sc < -150 else 1)
    ob = max(0, min(7, (idx - 2) // 4))

    rec = np.zeros(1, dtype=REC_DTYPE)
    rec["our_idx"][0] = our_idx
    rec["their_idx"][0] = their_idx
    rec["score_cp"][0] = sc
    rec["wdl"][0] = wdl
    rec["output_bucket"][0] = ob
    rec["piece_count"][0] = idx
    rec["our_count"][0] = idx
    rec["their_count"][0] = idx
    rec["ply"][0] = max(0, min(255, ply))
    return rec[0]


def load_clean_weakness_epd(epd_path: str, max_abs_ce: int = 1200, sign_balance: bool = True) -> np.ndarray:
    recs = []
    pos_cnt = neg_cnt = zero_cnt = 0
    pat = re.compile(r"^(.+?)\s+ce\s+(-?\d+);\s+bm\s+([a-h][1-8][a-h][1-8][qrbn]?);")

    with open(epd_path, "r", encoding="utf-8") as f:
        for line in f:
            m = pat.match(line.strip())
            if not m:
                continue
            fen, ce, bm_uci = m.group(1), int(m.group(2)), m.group(3)
            if abs(ce) > max_abs_ce:
                continue
            board = chess.Board(fen)
            if board.is_check():
                continue
            mv = chess.Move.from_uci(bm_uci)
            if mv not in board.legal_moves or board.is_capture(mv) or mv.promotion is not None:
                continue

            ply = max(16, (board.fullmove_number - 1) * 2 + (0 if board.turn == chess.WHITE else 1))
            r1 = encode_board(board, ce, ply)
            if r1 is not None:
                recs.append(r1)
                if ce > 0:
                    pos_cnt += 1
                elif ce < 0:
                    neg_cnt += 1
                else:
                    zero_cnt += 1

            if sign_balance:
                board.push(mv)
                if not board.is_check():
                    r2 = encode_board(board, -ce, ply + 1)
                    if r2 is not None:
                        recs.append(r2)
                        if -ce > 0:
                            pos_cnt += 1
                        elif -ce < 0:
                            neg_cnt += 1
                        else:
                            zero_cnt += 1

    arr = np.array(recs, dtype=REC_DTYPE)
    print(
        f"[+] Weakness EPD filtered: {len(arr):,} clean records "
        f"(pos={pos_cnt:,}, zero={zero_cnt:,}, neg={neg_cnt:,})"
    )
    return arr


def sample_base_v2bin(base_path: str, total_needed: int, seed: int = 42) -> np.ndarray:
    with open(base_path, "rb") as f:
        magic, ver, rec_size, count, _ = struct.unpack(HEADER_FMT, f.read(HEADER_SIZE))
        assert magic == b"ANAKV2BN" and rec_size == REC_SIZE, f"Invalid v2bin header: {magic}, {rec_size}"
        print(f"[+] Base v2bin: {base_path} ({count:,} records)")

        # Read strided blocks across the full 300M dataset (fast sequential disk reads)
        block_size = 10_000
        num_blocks = (total_needed + block_size - 1) // block_size
        rng = random.Random(seed)
        # Keep the last 2M records reserved for clean validation if desired, sample across first count - 2M
        max_start = max(0, count - block_size - 1)
        stride = max_start // num_blocks
        out = np.empty(total_needed, dtype=REC_DTYPE)
        written = 0
        for bi in range(num_blocks):
            take = min(block_size, total_needed - written)
            start = bi * stride + rng.randint(0, max(0, stride - take))
            f.seek(HEADER_SIZE + start * REC_SIZE)
            buf = f.read(take * REC_SIZE)
            out[written : written + take] = np.frombuffer(buf, dtype=REC_DTYPE)
            written += take
    return out


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--epd", default="training/data/weakness_training_st9.epd")
    ap.add_argument("--base", default="training/data/v2_train_300m.v2bin")
    ap.add_argument("--output", default="training/data/exp1_weakness_3m.v2bin")
    ap.add_argument("--total", type=int, default=3_000_000)
    ap.add_argument("--max-abs-ce", type=int, default=1200)
    ap.add_argument("--seed", type=int, default=20261130)
    args = ap.parse_args()

    weak = load_clean_weakness_epd(args.epd, max_abs_ce=args.max_abs_ce, sign_balance=True)
    # train_v2.cu takes val_records = min(2_000_000, total // 50) from the tail of the file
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
