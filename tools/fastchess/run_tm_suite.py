"""4-Bucket Time-Management Validation Suite for Anak.

Replaces single-TC 4,000g @ 5+0.05 validation to avoid overfitting to 1% increment ratio
and SafetyLagMs=40ms distortion.

Default buckets:
  - Blitz:         5+0.05  (1,000 games)
  - LTC:           20+0.2  (400 games)
  - Sudden Death:  15+0    (500 games)
  - Cyclic:        40/10   (400 games)
"""

from __future__ import annotations

import argparse
import re
import subprocess
import sys
from pathlib import Path

BUCKETS = [
    ("blitz_5p05", "5+0.05", 500, 64, "tools/fastchess/openings.epd", "epd"),
    ("ltc_20p2", "20+0.2", 200, 128, "tools/fastchess/8moves_v3.pgn", "pgn"),
    ("sd_15p0", "15+0", 250, 64, "tools/fastchess/8moves_v3.pgn", "pgn"),
    ("cyc_40in10", "40/10", 200, 64, "tools/fastchess/8moves_v3.pgn", "pgn"),
]

RESULT_RE = re.compile(r"Games:\s+(\d+),\s+Wins:\s+(\d+),\s+Losses:\s+(\d+),\s+Draws:\s+(\d+),\s+Points:\s+([\d.]+)\s+\(([\d.]+)\s*%\)")
ELO_RE = re.compile(r"Elo:\s+([-\d.]+)\s+\+/-\s+([\d.]+),\s+nElo:\s+([-\d.]+)\s+\+/-\s+([\d.]+)")


def main() -> None:
    ap = argparse.ArgumentParser(description="Run 4-bucket Time-Management Validation Suite.")
    ap.add_argument("--cand", required=True, help="Path to candidate anak.exe")
    ap.add_argument("--base", required=True, help="Path to baseline anak.exe")
    ap.add_argument("--cand-opts", default="", help="Extra fastchess engine args for candidate (space-separated)")
    ap.add_argument("--base-opts", default="", help="Extra fastchess engine args for baseline (space-separated)")
    ap.add_argument("--concurrency", type=int, default=12)
    ap.add_argument("--scale", type=float, default=1.0, help="Multiply round counts (e.g. 0.5 for quick suite)")
    ap.add_argument("--fastchess", default="tools/fastchess/bin/fastchess.exe")
    args = ap.parse_args()

    total_games = 0
    total_pts = 0.0
    total_w = total_l = total_d = 0
    summary_rows: list[str] = []

    for tag, tc, base_rounds, hash_mb, op_file, op_fmt in BUCKETS:
        rounds = max(1, int(round(base_rounds * args.scale)))
        cmd = [
            args.fastchess,
            "-engine", f"cmd={args.cand}", "name=Candidate", f"option.Hash={hash_mb}", "option.Threads=1", "option.OwnBook=false",
            *[a for a in args.cand_opts.split() if a],
            "-engine", f"cmd={args.base}", "name=Baseline", f"option.Hash={hash_mb}", "option.Threads=1", "option.OwnBook=false",
            *[a for a in args.base_opts.split() if a],
            "-openings", f"file={op_file}", f"format={op_fmt}", "order=random",
            "-each", f"tc={tc}",
            "-rounds", str(rounds),
            "-games", "2",
            "-repeat",
            "-concurrency", str(args.concurrency),
            "-recover",
            "-ratinginterval", "100",
        ]
        print(f"\n[+] Bucket {tag} (tc={tc}, games={rounds * 2}, hash={hash_mb}MB)...")
        proc = subprocess.run(cmd, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)
        out = proc.stdout
        m_res = list(RESULT_RE.finditer(out))
        m_elo = list(ELO_RE.finditer(out))
        if m_res and m_elo:
            g, w, l, d, pts, pct = m_res[-1].groups()
            elo, err, nelo, nerr = m_elo[-1].groups()
            total_games += int(g)
            total_w += int(w)
            total_l += int(l)
            total_d += int(d)
            total_pts += float(pts)
            row = f"  {tag:12s} ({tc:6s}): {g:>4s}g | {pct:>5s}% ({w}W/{l}L/{d}D) | Elo {elo} +/- {err} | nElo {nelo} +/- {nerr}"
            print(row)
            summary_rows.append(row)
        else:
            print(out[-800:])
            sys.exit(proc.returncode or 1)

    agg_pct = (100.0 * total_pts / total_games) if total_games else 0.0
    print("\n================ 4-BUCKET TM SUITE SUMMARY ================")
    for r in summary_rows:
        print(r)
    print(f"  AGGREGATE          : {total_games:>4d}g | {agg_pct:5.2f}% ({total_w}W/{total_l}L/{total_d}D) | pts {total_pts:.1f}/{total_games}")
    print("===========================================================")


if __name__ == "__main__":
    main()
