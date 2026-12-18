# Anak v1.3.34 — Leela T76 + Stockfish 1B Dual-Head NNUE Fine-Tune (+21.57 Elo / +36.93 nElo)

**Release Date:** 2026-12-18  
**Category:** NNUE Training & Data Mixing Patch Release  
**Estimated Rating:** **3614 ± 8 Elo** (`+21.57 ± 6.31` logistic Elo / `+36.93 ± 10.77` fastchess nElo vs `v1.3.33` in 4,000 games at `5+0.05`, **`100.00%` LOS**)

## What Changed
- **Leela T76 (`farseerT76`) + Stockfish 1B Combo Fine-Tune (`networks/anak.nnue`):**
  - Unpacked 1B clean quiet positions from `official-stockfish/master-binpacks` (`farseerT76.binpack`, ODbL) and rescaled 500M positions from `K = 280` (`1.607×`) to match `v2_train_1b.v2bin`'s `K = 450` WDL-to-score scale (`leela_t76_500m_k450.v2bin`).
  - Warm-started from `v1.3.5` (`networks/anak.nnue`) on `1B Stockfish + 500M Leela T76` (`1.498B` records/epoch) for 2 epochs (`LR 1e-4 -> 5e-6`, `WDL = 0.35`, `scale = 400`, `SkipAux = 0.20`, `LossPower = 2.5`), reaching `0.004742` EMA Val Loss.
- **Snapshot Baseline (`tests/Anak.Tests/Search/baseline_snapshots_64.json`):**
  - Regenerated deterministic static eval and search snapshots for the updated network.

## Validation (`Anak-Dev` vs `Anak v1.3.33`)
- **Tier 1 Fixed-Node Sanity (`--nodes 50000`, 250 games):** `133.0 / 250` (`53.20%`, `77W / 61L / 112D`, `+22.27 ± 26.56` logistic Elo / `+36.27 ± 43.07` fastchess nElo, `95.06%` LOS).
- **Tier 2 Blitz Validation (`5+0.05`, 64 MB hash, 1T, `openings.epd`, 4,000 games):**
  - **Score:** `2124.0 / 4000` (`53.10%`, `1085W / 837L / 2078D`)
  - **Pentanomial Pairs:** `Ptnml(0-2): [34, 397, 929, 567, 73]` (`LLR: +2.36`, `PairsRatio: 1.48`)
  - **Elo:** `+21.57 ± 6.31` logistic Elo (`+36.93 ± 10.77` fastchess nElo, **`100.00%` LOS**)
  - **PGN:** [`anak_dev_vs_v1.3.33_20261218_181645.pgn`](../../tools/fastchess/results/anak_dev_vs_v1.3.33_20261218_181645.pgn)
- **Unit Tests:** `dotnet test -c Release` — **438 / 438 passed** (`0` failed, `0` skipped).
