# Anak & Zanak Version Benchmark

Builds every released version of **Anak** (`v*`) and **Zanak** (`zanak-v*`) from git tags (via `git archive`, leaving your working tree untouched), caches the compiled Release binaries in `artifacts/version_bench/bin/`, and runs all of them on any FEN position with identical UCI settings.

## Usage

```bash
# Run all Anak & Zanak releases on a FEN (default: 1000ms, Threads=1, Hash=64MB)
python tools/version_bench/version_bench.py --fen "r3k2r/p1ppqpb1/bn2pnp1/3PN3/1p2P3/2N2Q1p/PPPBBPPP/R3K2R w KQkq - 0 1"

# Fixed-node comparison (hardware independent)
python tools/version_bench/version_bench.py --fen "r3k2r/p1ppqpb1/bn2pnp1/3PN3/1p2P3/2N2Q1p/PPPBBPPP/R3K2R w KQkq - 0 1" --nodes 100000

# Game clock mode (exercises each version's TimeManager)
python tools/version_bench/version_bench.py --fen "r2q1rk1/pp2bppp/2n1pn2/2pp4/3P4/2PBPN2/PP1N1PPP/R1BQ1RK1 w - - 0 9" --wtime 60000 --btime 60000 --winc 600 --binc 600

# Filter to specific versions or engine family
python tools/version_bench/version_bench.py --engine zanak --movetime 500
python tools/version_bench/version_bench.py --versions "v0.0.1,v1.0.0,v1.1.0,v1.2.2" --include-current
```

An interactive HTML report with Depth, NPS, and Eval charts is automatically written to `artifacts/version_bench/reports/latest.html`.

## Bullet Round-Robin Tournament (`version_tournament.py`)

Builds every released version of **Anak** and **Zanak** (reusing `artifacts/version_bench/bin/`) and runs a `fastchess` bullet round-robin tournament (default: 2 rounds per pairing, no set openings — standard starting position):

```bash
# Full Anak + Zanak bullet round-robin (2 rounds, 1+0.01, no set openings)
python tools/version_bench/version_tournament.py

# Subset of versions or faster time control
python tools/version_bench/version_tournament.py --versions "v1.2.*,zanak-v1.*" --tc 1+0.01 --rounds 2
```

Generates `standings.json`, `standings.csv`, `tournament.pgn`, and an interactive leaderboard + crosstable HTML report at `artifacts/version_bench/reports/tournament_latest.html`.
