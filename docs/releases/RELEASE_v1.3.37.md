# Anak v1.3.37 — Fractional LMR SPSA Retune (+1.30 Elo / +2.28 nElo)

**Release Date:** 2026-12-20  
**Category:** Search & Reductions Patch Release  
**Estimated Rating:** **3632 ± 8 Elo** (`+1.30 ± 6.16` logistic Elo / `+2.28 ± 10.77` fastchess nElo vs `v1.3.36` in 4,000 games at `5+0.05`, **`66.09%` LOS**)

## What Changed
- **Fractional 1024-Scaled LMR SPSA Retune (`src/Anak.Search/Minimax/Pruning/SearchHeuristics.cs`):**
  - Tuned via 80 steps × 32 games/step (`2,560` games at `3+0.03`, `tools/tuning/spsa_lmr_v1336.json`):
    - `TunedLmrBase`: `82` → **`84`**
    - `TunedLmrDivision`: `224` → **`225`**
    - `TunedLmrPv`: `1024` → **`1000`**
    - `TunedLmrImproving`: `1024` → **`1039`**
    - `TunedLmrCutNode`: `1024` → **`1014`**
    - `TunedLmrTtCapture`: `1024` → **`1050`**
    - `TunedLmrCounterMove`: `1024` → **`1026`**
    - `TunedLmrKingRing`: `512` → **`536`**
    - `TunedLmrOpponentWorsening`: `256` → **`248`**
    - `TunedLmrStatDiv`: `8` → **`9`**
- **Snapshot Baseline (`tests/Anak.Tests/Search/baseline_snapshots_64.json`):**
  - Regenerated deterministic search snapshots for the updated LMR weights.

## Validation (`Anak-Dev` vs `Anak v1.3.36`)
- **Tier 2 Blitz Validation (`5+0.05`, 64 MB hash, 1T, `openings.epd`, 4,000 games):**
  - **Score:** `2007.5 / 4000` (`50.19%`, `909W / 894L / 2197D`)
  - **Pentanomial Pairs:** `Ptnml(0-2): [45, 461, 978, 466, 50]` (`LLR: +0.08`, `PairsRatio: 1.02`)
  - **Elo:** `+1.30 ± 6.16` logistic Elo (`+2.28 ± 10.77` fastchess nElo, **`66.09%` LOS**)
  - **PGN:** [`anak_dev_vs_v1.3.36_20261220_001731.pgn`](../../tools/fastchess/results/anak_dev_vs_v1.3.36_20261220_001731.pgn)
- **Unit Tests:** `dotnet test -c Release` — **438 / 438 passed** (`0` failed, `0` skipped).
