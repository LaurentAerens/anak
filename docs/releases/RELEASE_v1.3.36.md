# Anak v1.3.36 — Core SPSA Search Retune (+4.60 Elo / +7.92 nElo)

**Release Date:** 2026-12-19  
**Category:** Search & Tuning Patch Release  
**Estimated Rating:** **3631 ± 8 Elo** (`+4.60 ± 6.26` logistic Elo / `+7.92 ± 10.77` fastchess nElo vs `v1.3.35` in 4,000 games at `5+0.05`, **`92.53%` LOS**)

## What Changed
- **Core Search SPSA Retune (`src/Anak.Search/Minimax/Pruning/SearchHeuristics.cs`):**
  - Tuned on the fresh `v1.3.35` 2B (SF + Leela T76) NNUE via 80 steps × 32 games/step (`2,560` games at `3+0.03`, `tools/tuning/spsa_core_v1335.json`):
    - `TunedLmrBase`: `81` → **`82`**
    - `TunedLmrDivision`: `226` → **`224`**
    - `TunedRfpImprovingMultiplier`: `109` → **`108`**
    - `TunedAspirationDelta`: `8` → **`12`** (now unified across main and helper searches)
    - `TunedRfpMargin`: `75` (unchanged), `TunedNmpBase`: `4` (unchanged)
- **Tuning Infrastructure Cleanup (zero behavior change at defaults):**
  - Removed dead/no-op UCI options (`ConthistReward`, `ConthistPenalty`, `HistoryBonusScale`).
  - Linked `AspirationDelta` between main search and helper threads.
  - Exposed fractional LMR, IIR, ProbCut, extended futility, QS SEE history, and history-dynamics parameters for staged SPSA tuning (`lmr`, `pruning`, `extensions`, `history`, `time`).
- **Snapshot Baseline (`tests/Anak.Tests/Search/baseline_snapshots_64.json`):**
  - Regenerated deterministic search snapshots for the retuned parameters.

## Validation (`Anak-Dev` vs `Anak v1.3.35`)
- **Tier 2 Blitz Validation (`5+0.05`, 64 MB hash, 1T, `openings.epd`, 4,000 games):**
  - **Score:** `2026.5 / 4000` (`50.66%`, `950W / 897L / 2153D`)
  - **Pentanomial Pairs:** `Ptnml(0-2): [39, 479, 926, 502, 54]` (`LLR: +0.46`, `PairsRatio: 1.07`)
  - **Elo:** `+4.60 ± 6.26` logistic Elo (`+7.92 ± 10.77` fastchess nElo, **`92.53%` LOS**)
  - **PGN:** [`anak_dev_vs_v1.3.35_20261219_222801.pgn`](../../tools/fastchess/results/anak_dev_vs_v1.3.35_20261219_222801.pgn)
- **Unit Tests:** `dotnet test -c Release` — **438 / 438 passed** (`0` failed, `0` skipped).
