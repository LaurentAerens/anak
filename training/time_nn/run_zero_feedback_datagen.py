"""Stage 3 Part A (P2.8) — Zero-Feedback Analytical Baseline Telemetry Datagen.

Generates ~6,000 warm-TT games across all 4 regimes with `option.TimeNetFile=none`
and `option.TimeTelemetryJitterPct=40` so `log(t_actual / t_base)` is 100% free
of `v2.0.21` TimeNet self-imitation feedback bias.

Regime mix:
  - ShortFischer (0 < inc <= 100ms): 2+0.02, 5+0.05
  - LongFischer  (inc > 100ms):      10+0.15, 20+0.2, 3+0.3
  - SuddenDeath  (inc == 0, mtg=0):  10+0, 15+0
  - Cyclic       (mtg > 0):          40/8, 40/15, 20/8
"""

from __future__ import annotations

import argparse
import subprocess
import time
from pathlib import Path

BUCKETS = [
    # (name, tc, games, hash_mb, threads)
    ("zf_sf_2p02",    "2+0.02",   1200, 64, 1),
    ("zf_sf_5p05",    "5+0.05",   1200, 64, 1),
    ("zf_lf_3p30",    "3+0.3",     800, 64, 1),
    ("zf_lf_10p15",   "10+0.15",   600, 64, 1),
    ("zf_lf_20p2",    "20+0.2",    300, 128, 1),
    ("zf_sd_10p0",    "10+0",      800, 64, 1),
    ("zf_sd_15p0",    "15+0",      400, 64, 1),
    ("zf_cyc_40in8",  "40/8",      800, 64, 1),
    ("zf_cyc_40in15", "40/15",     400, 64, 1),
    ("zf_cyc_20in8",  "20/8",      400, 64, 1),
    ("zf_smp_5p05",   "5+0.05",    300, 64, 2),
]


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--engine", default="artifacts/anak_p28_tel/anak.exe")
    ap.add_argument("--fastchess", default="tools/fastchess/bin/fastchess.exe")
    ap.add_argument("--out", default="training/data/time_telemetry_zero_fb")
    ap.add_argument("--concurrency", type=int, default=12)
    ap.add_argument("--jitter-pct", type=int, default=40)
    ap.add_argument("--scale", type=float, default=1.0)
    args = ap.parse_args()

    out_dir = Path(args.out).resolve()
    out_dir.mkdir(parents=True, exist_ok=True)
    t0 = time.perf_counter()

    for name, tc, games, hash_mb, threads in BUCKETS:
        g = max(2, int(round(games * args.scale)) // 2 * 2)
        rounds = g // 2
        conc = max(1, args.concurrency // threads)
        prefix = str(out_dir / name)
        cmd = [
            args.fastchess,
            "-engine", f"cmd={args.engine}", "name=ZF_A",
            f"option.Hash={hash_mb}", f"option.Threads={threads}",
            "option.OwnBook=false", "option.TimeNetFile=none",
            f"option.TimeTelemetryPath={prefix}_A",
            f"option.TimeTelemetryJitterPct={args.jitter_pct}",
            "-engine", f"cmd={args.engine}", "name=ZF_B",
            f"option.Hash={hash_mb}", f"option.Threads={threads}",
            "option.OwnBook=false", "option.TimeNetFile=none",
            f"option.TimeTelemetryPath={prefix}_B",
            f"option.TimeTelemetryJitterPct={args.jitter_pct}",
            "-each", f"tc={tc}",
            "-rounds", str(rounds), "-repeat",
            "-concurrency", str(conc),
            "-openings", "file=tools/fastchess/8moves_v3.pgn", "format=pgn", "order=random",
            "-draw", "movenumber=40", "movecount=8", "score=10",
            "-resign", "movecount=4", "score=600",
            "-recover", "-log", "file=NUL",
        ]
        tb = time.perf_counter()
        print(f"[+] Bucket {name:14s} tc={tc:8s} games={g:4d} threads={threads} conc={conc}...", flush=True)
        res = subprocess.run(cmd, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        dt = time.perf_counter() - tb
        print(f"    done in {dt:.1f}s (rc={res.returncode})", flush=True)

    tbins = list(out_dir.glob("*.tbin"))
    total_bytes = sum(p.stat().st_size for p in tbins)
    print(f"\n=== ZERO-FEEDBACK DATAGEN COMPLETE in {(time.perf_counter()-t0)/60:.1f} min ===")
    print(f"    Shards: {len(tbins)} | Size: {total_bytes/1e6:.1f} MB | Records: {total_bytes//200:,}")


if __name__ == "__main__":
    main()
