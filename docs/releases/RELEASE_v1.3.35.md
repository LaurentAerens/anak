# Anak v1.3.35 — 20-Epoch Fresh 2B (1B Stockfish + 1B Leela T76) Dual-Head NNUE (+8.77 Elo / +14.42 nElo)

**Release Date:** 2026-12-19  
**Category:** NNUE Training Release (From Scratch)  
**Estimated Rating:** **3625 ± 8 Elo** (`+8.77 ± 6.55` logistic Elo / `+14.42 ± 10.77` fastchess nElo vs `v1.3.34` in 4,000 games at `5+0.05`, **`99.57%` LOS**)

## What Changed
- **20-Epoch Fresh 2B Dual-Head NNUE (`networks/anak.nnue`):**
  - Trained from scratch (`train_v3.cu`, `0x0005` Shared-FT Dual-Head) on **`1B Stockfish (v2_train_1b.v2bin) + 1B Leela T76 (leela_t76_1b_k450.v2bin)`** (`1.998B` records/epoch, `1:1` ratio) for **20 epochs** (**40B position-views**, `3h 14m 30s` on RTX 4090 at up to `4.11M pos/s`).
  - Cosine LR `1e-3 -> 1e-5`, WDL annealing `0.15 -> 0.35`, `scale = 400`, `LossPower = 2.5`, `SkipAux = 0.20`, reaching best EMA Val Loss **`0.005061`** at Epoch 20.
- **Snapshot Baseline (`tests/Anak.Tests/Search/baseline_snapshots_64.json`):**
  - Regenerated deterministic static eval and search snapshots for the updated network.

## Validation (`Anak-Dev` vs `Anak v1.3.34`)
- **Tier 1 Fixed-Node Sanity (`--nodes 50000`, 250 games):** `130.0 / 250` (`52.00%`, `76W / 66L / 108D`, `+13.90 ± 31.57` logistic Elo / `+19.04 ± 43.07` fastchess nElo, `80.69%` LOS).
- **Tier 2 Blitz Validation (`5+0.05`, 64 MB hash, 1T, `openings.epd`, 4,000 games):**
  - **Score:** `2050.5 / 4000` (`51.26%`, `1025W / 924L / 2051D`)
  - **Pentanomial Pairs:** `Ptnml(0-2): [46, 480, 875, 525, 74]` (`LLR: +0.89`, `PairsRatio: 1.14`)
  - **Elo:** `+8.77 ± 6.55` logistic Elo (`+14.42 ± 10.77` fastchess nElo, **`99.57%` LOS**)
  - **PGN:** [`anak_dev_vs_v1.3.34_20261219_131132.pgn`](../../tools/fastchess/results/anak_dev_vs_v1.3.34_20261219_131132.pgn)
- **Unit Tests:** `dotnet test -c Release` — **438 / 438 passed** (`0` failed, `0` skipped).
