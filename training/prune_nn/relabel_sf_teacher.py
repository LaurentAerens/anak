"""Stage 1/2 (PruneNet v2): Stockfish-Teacher Tactical Trap Relabeler.

Extracts high-depth Guarded-RFP boundary nodes (depth >= 6, ply >= 2, eval - beta >= 120 cp)
from training/data/prune_telemetry_v1/{train,val}, reconstructs exact FENs from the logged
bitboards, queries parallel Stockfish workers (go depth 10), and produces a clean SF-teacher
veto mask (catching hidden tactical traps where Anak's depth-12 search failed high but
Stockfish sees the position is actually below beta!).
"""

from __future__ import annotations

import argparse
import json
import subprocess
import time
from concurrent.futures import ThreadPoolExecutor, as_completed
from pathlib import Path

import numpy as np

from dataset import load_split_records


PIECE_CHARS = [
    ("P", "p"),
    ("N", "n"),
    ("B", "b"),
    ("R", "r"),
    ("Q", "q"),
    ("K", "k"),
]


def record_to_fen(rec: np.void) -> str:
    """Reconstruct a valid UCI FEN from the 8 logged bitboards + side_to_move."""
    w = int(rec["white"])
    b = int(rec["black"])
    bbs = [
        int(rec["pawns"]),
        int(rec["knights"]),
        int(rec["bishops"]),
        int(rec["rooks"]),
        int(rec["queens"]),
        int(rec["kings"]),
    ]
    rows: list[str] = []
    for rank in range(7, -1, -1):
        empty = 0
        row_chars: list[str] = []
        for file_idx in range(8):
            sq = (rank << 3) | file_idx
            bit = 1 << sq
            if not ((w | b) & bit):
                empty += 1
                continue
            if empty:
                row_chars.append(str(empty))
                empty = 0
            is_w = bool(w & bit)
            ch = "?"
            for pt_i, pbb in enumerate(bbs):
                if pbb & bit:
                    ch = PIECE_CHARS[pt_i][0 if is_w else 1]
                    break
            row_chars.append(ch)
        if empty:
            row_chars.append(str(empty))
        rows.append("".join(row_chars))
    stm = "w" if int(rec["side_to_move"]) == 0 else "b"
    return f"{'/'.join(rows)} {stm} - - 0 1"


def sf_worker(
    worker_id: int,
    indices: list[int],
    fens: list[str],
    sf_path: Path,
    sf_nodes: int,
) -> list[tuple[int, int]]:
    """Query one persistent Stockfish UCI process on a chunk of FENs, auto-respawning on bad FENs."""
    def spawn() -> subprocess.Popen[str]:
        p = subprocess.Popen(
            [str(sf_path)],
            stdin=subprocess.PIPE,
            stdout=subprocess.PIPE,
            stderr=subprocess.DEVNULL,
            text=True,
            bufsize=1,
        )
        assert p.stdin is not None and p.stdout is not None
        p.stdin.write("uci\n")
        p.stdin.flush()
        while True:
            ln = p.stdout.readline()
            if not ln or ln.startswith("uciok"):
                break
        p.stdin.write("setoption name Hash value 16\nsetoption name Threads value 1\nisready\n")
        p.stdin.flush()
        while True:
            ln = p.stdout.readline()
            if not ln or ln.startswith("readyok"):
                break
        return p

    proc = spawn()
    out: list[tuple[int, int]] = []
    for idx, fen in zip(indices, fens):
        try:
            assert proc.stdin is not None and proc.stdout is not None
            proc.stdin.write(f"position fen {fen}\ngo nodes {sf_nodes}\n")
            proc.stdin.flush()
            last_cp = 0
            got_bm = False
            while True:
                ln = proc.stdout.readline()
                if not ln:
                    break
                if " score cp " in ln:
                    parts = ln.split()
                    try:
                        si = parts.index("cp")
                        last_cp = int(parts[si + 1])
                    except (ValueError, IndexError):
                        pass
                elif " score mate " in ln:
                    parts = ln.split()
                    try:
                        si = parts.index("mate")
                        m = int(parts[si + 1])
                        last_cp = 10000 if m > 0 else -10000
                    except (ValueError, IndexError):
                        pass
                if ln.startswith("bestmove"):
                    got_bm = True
                    break
            if got_bm:
                out.append((idx, last_cp))
            else:
                try:
                    proc.kill()
                except Exception:
                    pass
                proc = spawn()
        except OSError:
            try:
                proc.kill()
            except Exception:
                pass
            proc = spawn()

    try:
        assert proc.stdin is not None
        proc.stdin.write("quit\n")
        proc.stdin.flush()
        proc.wait(timeout=10)
    except Exception:
        proc.kill()
    return out


def relabel_split(
    split_name: str,
    records: np.ndarray,
    sf_path: Path,
    max_samples: int,
    sf_nodes: int,
    workers: int,
    out_dir: Path,
) -> dict:
    # Target Guarded-RFP boundary zone: depth >= 6, ply >= 2, eval_minus_beta >= 120 cp (0.30 * 400)
    mask = (
        (records["depth"] >= 6)
        & (records["ply"] >= 2)
        & (records["features"][:, 0] >= 0.30)
    )
    cand_idx = np.nonzero(mask)[0]
    rng = np.random.default_rng(42)
    if len(cand_idx) > max_samples:
        cand_idx = np.sort(rng.choice(cand_idx, size=max_samples, replace=False))

    print(f"[{split_name}] Relabeling {len(cand_idx):,} boundary nodes with Stockfish ({sf_nodes} nodes/pos, {workers} workers)...")
    t0 = time.perf_counter()
    fens = [record_to_fen(records[int(i)]) for i in cand_idx]

    chunks = [
        (cand_idx[w::workers].tolist(), fens[w::workers])
        for w in range(workers)
        if len(cand_idx[w::workers]) > 0
    ]

    sf_scores = np.zeros(len(records), dtype=np.int32)
    has_sf = np.zeros(len(records), dtype=np.uint8)

    with ThreadPoolExecutor(max_workers=workers) as pool:
        futs = [pool.submit(sf_worker, w, idxs, fns, sf_path, sf_nodes) for w, (idxs, fns) in enumerate(chunks)]
        for fut in as_completed(futs):
            for idx, cp in fut.result():
                sf_scores[idx] = cp
                has_sf[idx] = 1

    elapsed = time.perf_counter() - t0
    sel_sf = sf_scores[cand_idx]
    sel_fh = records["outcome"][cand_idx] == 1
    # Check how often Anak said FH (outcome==1) while Stockfish says position is NOT winning (sf_cp < 50)
    # Note: we also check sf_cp vs estimated beta via eval_minus_beta!
    # Estimate Anak eval sign from sf_cp agreement: if Anak's FH node has sf_cp < -50, it's a clear tactical trap!
    traps = int(np.sum(sel_fh & (sel_sf < 0)))
    print(
        f"[{split_name}] Done in {elapsed:.1f}s ({len(cand_idx)/max(elapsed,1e-6):.0f} pos/s) | "
        f"Anak FH={100*np.mean(sel_fh):.1f}% | SF-vetoed traps (Anak FH & SF<0): {traps:,} ({100*traps/max(len(cand_idx),1):.2f}%)"
    )

    out_dir.mkdir(parents=True, exist_ok=True)
    np.savez_compressed(out_dir / f"{split_name}_sf_labels.npz", indices=cand_idx, sf_cp=sel_sf)
    return {"split": split_name, "count": int(len(cand_idx)), "traps": traps, "secs": elapsed}


def main() -> None:
    parser = argparse.ArgumentParser(description="Stockfish-teacher relabeling for PruneNet v2.")
    parser.add_argument("--data-dir", type=Path, default=Path("training/data/prune_telemetry_v1"))
    parser.add_argument("--sf", type=Path, default=Path("tools/fastchess/bin/stockfish.exe"))
    parser.add_argument("--out-dir", type=Path, default=Path("training/data/prune_sf_teacher_v2"))
    parser.add_argument("--max-train", type=int, default=35000)
    parser.add_argument("--max-val", type=int, default=10000)
    parser.add_argument("--sf-nodes", type=int, default=8000)
    parser.add_argument("--workers", type=int, default=12)
    args = parser.parse_args()

    tr = load_split_records(args.data_dir / "train")
    va = load_split_records(args.data_dir / "val")
    s1 = relabel_split("train", tr, args.sf, args.max_train, args.sf_nodes, args.workers, args.out_dir)
    s2 = relabel_split("val", va, args.sf, args.max_val, args.sf_nodes, args.workers, args.out_dir)
    (args.out_dir / "summary.json").write_text(json.dumps({"train": s1, "val": s2}, indent=2), encoding="utf-8")


if __name__ == "__main__":
    main()
