"""Launches Bullet + Blitz + Sudden Death fastchess self-play telemetry datagen.

Requires the dedicated datagen binary built with:
  dotnet publish src/Anak.Protocol -c Release -p:TimeTelemetry=true -o artifacts/anak_telemetry
"""

from __future__ import annotations

import argparse
import subprocess
import sys
from pathlib import Path

BUCKETS = [
    ("tc2", "2+0.02", 750),   # 1,500 games
    ("tc5", "5+0.05", 750),   # 1,500 games
    ("tc10", "10+0.1", 600),  # 1,200 games
    ("tc30", "30+0.3", 300),  #   600 games
    ("tc60", "60+0", 200),    #   400 games
]


def main() -> None:
    parser = argparse.ArgumentParser(description="Run mixed-TC telemetry datagen via fastchess.")
    parser.add_argument("--engine", type=str, default="artifacts/anak_telemetry/anak.exe")
    parser.add_argument("--fastchess", type=str, default="tools/fastchess/bin/fastchess.exe")
    parser.add_argument("--openings", type=str, default="tools/fastchess/8moves_v3.pgn")
    parser.add_argument("--out", type=str, default="training/data/time_telemetry")
    parser.add_argument("--hash", type=int, default=64)
    parser.add_argument("--concurrency", type=int, default=10)
    parser.add_argument("--jitter-pct", type=int, default=40)
    parser.add_argument("--dry-run", action="store_true")
    args = parser.parse_args()

    out_dir = Path(args.out)
    out_dir.mkdir(parents=True, exist_ok=True)

    for tag, tc, rounds in BUCKETS:
        prefix = str(out_dir / tag)
        pgn_out = str(out_dir / f"{tag}.pgn")
        cmd = [
            args.fastchess,
            "-engine",
            f"cmd={args.engine}",
            "name=AnakA",
            f"option.Hash={args.hash}",
            "option.Threads=1",
            "option.OwnBook=false",
            f"option.TimeTelemetryPath={prefix}",
            f"option.TimeTelemetryJitterPct={args.jitter_pct}",
            "-engine",
            f"cmd={args.engine}",
            "name=AnakB",
            f"option.Hash={args.hash}",
            "option.Threads=1",
            "option.OwnBook=false",
            f"option.TimeTelemetryPath={prefix}",
            f"option.TimeTelemetryJitterPct={args.jitter_pct}",
            "-openings",
            f"file={args.openings}",
            "format=pgn",
            "order=random",
            "-each",
            f"tc={tc}",
            "-rounds",
            str(rounds),
            "-games",
            "2",
            "-repeat",
            "-concurrency",
            str(args.concurrency),
            "-recover",
            "-pgnout",
            f"file={pgn_out}",
        ]
        print(f"\n[+] Bucket {tag} (tc={tc}, games={rounds * 2}):")
        print("    " + " ".join(cmd))
        if not args.dry_run:
            proc = subprocess.run(cmd)
            if proc.returncode != 0:
                print(f"[!] Bucket {tag} exited with code {proc.returncode}", file=sys.stderr)
                sys.exit(proc.returncode)


if __name__ == "__main__":
    main()
