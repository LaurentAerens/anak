"""Expanded v2 multi-TC, multi-opening, multi-hash, multi-thread telemetry datagen runner.

Covers Bullet, Blitz, Rapid, Sudden Death, Increment-Heavy, and Cyclic moves-to-go controls
using fastchess. Supports both Anak v2 telemetry collection and Stockfish macro clock-curve audits.

Usage:
  # Full v2 Anak telemetry (~20k-25k games):
  python training/time_nn/run_datagen.py --engine artifacts/anak_telemetry_v2/anak.exe --out training/data/time_telemetry_v2_full

  # Fast Stockfish vs Stockfish macro clock-curve audit:
  python training/time_nn/run_datagen.py --mode sf_audit --engine tools/fastchess/bin/stockfish.exe --out training/data/sf_audit

  # Smoke test / dry run:
  python training/time_nn/run_datagen.py --dry-run
"""

from __future__ import annotations

import argparse
import subprocess
import sys
from pathlib import Path

# (tag, tc, rounds, threads, hash_mb, opening_file, opening_fmt)
# Each round plays 2 games (color-reversed).
V2_BUCKETS: list[tuple[str, str, int, int, int, str, str]] = [
    # 1. Standard Fischer (~1% inc/base) — ~35%
    ("f_3p03_t1", "3+0.03", 900, 1, 64, "tools/fastchess/openings.epd", "epd"),
    ("f_5p05_pgn", "5+0.05", 1100, 1, 64, "tools/fastchess/8moves_v3.pgn", "pgn"),
    ("f_5p05_epd", "5+0.05", 700, 1, 128, "tools/fastchess/openings.epd", "epd"),
    ("f_10p1_t1", "10+0.1", 600, 1, 64, "tools/fastchess/8moves_v3.pgn", "pgn"),
    ("f_30p3_t1", "30+0.3", 200, 1, 128, "tools/fastchess/8moves_v3.pgn", "pgn"),
    # 2. Increment-Heavy (10%–67% inc/base: scaled equivalents of 5+0.5, 3+2, 10+5) — ~20%
    ("inc_3p3_t1", "3+0.3", 600, 1, 64, "tools/fastchess/8moves_v3.pgn", "pgn"),
    ("inc_2p1_t1", "2+1.0", 500, 1, 64, "tools/fastchess/openings.epd", "epd"),
    ("inc_18p12_t1", "1.8+1.2", 500, 1, 64, "tools/fastchess/8moves_v3.pgn", "pgn"),
    # 3. Sudden Death (inc = 0) — ~15%
    ("sd_15p0_t1", "15+0", 700, 1, 64, "tools/fastchess/8moves_v3.pgn", "pgn"),
    ("sd_60p0_t1", "60+0", 200, 1, 128, "tools/fastchess/openings.epd", "epd"),
    # 4. Cyclic moves-to-go (40/4 .. 90/40 normalized) — ~20%
    ("cyc_40in10", "40/10", 700, 1, 64, "tools/fastchess/8moves_v3.pgn", "pgn"),
    ("cyc_40in20", "40/20", 300, 1, 128, "tools/fastchess/openings.epd", "epd"),
    ("cyc_20in10", "20/10", 500, 1, 64, "tools/fastchess/openings.epd", "epd"),
    # 5. Bullet / Scramble — ~10%
    ("b_1p01_t1", "1+0.01", 600, 1, 32, "tools/fastchess/8moves_v3.pgn", "pgn"),
    ("b_2p02_t1", "2+0.02", 600, 1, 64, "tools/fastchess/openings.epd", "epd"),
    # Multi-core Lazy SMP (Threads=2 and Threads=4)
    ("smp_5p05_t2", "5+0.05", 500, 2, 64, "tools/fastchess/8moves_v3.pgn", "pgn"),
    ("smp_3p3_t2", "3+0.3", 300, 2, 64, "tools/fastchess/openings.epd", "epd"),
    ("smp_40in10_t2", "40/10", 300, 2, 128, "tools/fastchess/8moves_v3.pgn", "pgn"),
    ("smp_10p1_t4", "10+0.1", 300, 4, 128, "tools/fastchess/8moves_v3.pgn", "pgn"),
]

SF_AUDIT_BUCKETS: list[tuple[str, str, int, int, int, str, str]] = [
    ("sf_5p05", "5+0.05", 100, 1, 64, "tools/fastchess/openings.epd", "epd"),
    ("sf_10p1", "10+0.1", 80, 1, 64, "tools/fastchess/8moves_v3.pgn", "pgn"),
    ("sf_30p3", "30+0.3", 40, 1, 128, "tools/fastchess/8moves_v3.pgn", "pgn"),
    ("sf_60p0", "60+0", 25, 1, 128, "tools/fastchess/openings.epd", "epd"),
    ("sf_40in10", "40/10", 60, 1, 64, "tools/fastchess/8moves_v3.pgn", "pgn"),
]


def main() -> None:
    parser = argparse.ArgumentParser(description="Run expanded v2 mixed-TC telemetry datagen via fastchess.")
    parser.add_argument("--mode", choices=["anak", "sf_audit"], default="anak")
    parser.add_argument("--engine", type=str, default="artifacts/anak_telemetry_v2/anak.exe")
    parser.add_argument("--fastchess", type=str, default="tools/fastchess/bin/fastchess.exe")
    parser.add_argument("--out", type=str, default="training/data/time_telemetry_v2_full")
    parser.add_argument("--concurrency", type=int, default=12)
    parser.add_argument("--jitter-pct", type=int, default=40)
    parser.add_argument("--scale", type=float, default=1.0, help="Multiply round counts (e.g. 0.25 for quick run)")
    parser.add_argument("--only", type=str, default="", help="Comma-separated tag substrings to filter buckets")
    parser.add_argument("--dry-run", action="store_true")
    args = parser.parse_args()

    out_dir = Path(args.out)
    out_dir.mkdir(parents=True, exist_ok=True)
    buckets = V2_BUCKETS if args.mode == "anak" else SF_AUDIT_BUCKETS
    filters = [s.strip() for s in args.only.split(",") if s.strip()]

    total_games = 0
    for tag, tc, base_rounds, threads, hash_mb, op_file, op_fmt in buckets:
        if filters and not any(f in tag for f in filters):
            continue
        rounds = max(1, int(round(base_rounds * args.scale)))
        total_games += rounds * 2
        conc = max(1, args.concurrency // threads)
        pgn_out = str(out_dir / f"{tag}.pgn")

        eng_opts = [
            f"option.Hash={hash_mb}",
            f"option.Threads={threads}",
        ]
        if args.mode == "anak":
            prefix = str(out_dir / tag)
            eng_opts.extend([
                "option.OwnBook=false",
                f"option.TimeTelemetryPath={prefix}",
                f"option.TimeTelemetryJitterPct={args.jitter_pct}",
            ])

        cmd = [
            args.fastchess,
            "-engine",
            f"cmd={args.engine}",
            "name=EngA",
            *eng_opts,
            "-engine",
            f"cmd={args.engine}",
            "name=EngB",
            *eng_opts,
            "-openings",
            f"file={op_file}",
            f"format={op_fmt}",
            "order=random",
            "-each",
            f"tc={tc}",
            "-rounds",
            str(rounds),
            "-games",
            "2",
            "-repeat",
            "-concurrency",
            str(conc),
            "-recover",
            "-pgnout",
            f"file={pgn_out}",
            "nodes=false",
            "seldepth=false",
            "nps=false",
            "hashfull=false",
            "tbhits=false",
        ]
        print(f"\n[+] Bucket {tag} (tc={tc}, games={rounds * 2}, threads={threads}, hash={hash_mb}MB, conc={conc}):")
        if args.dry_run:
            print("    " + " ".join(cmd))
            continue
        proc = subprocess.run(cmd)
        if proc.returncode != 0:
            print(f"[!] Bucket {tag} exited with code {proc.returncode}", file=sys.stderr)
            sys.exit(proc.returncode)

    print(f"\n[+] Complete: {total_games:,} scheduled games ({'DRY RUN' if args.dry_run else 'DONE'})")


if __name__ == "__main__":
    main()
