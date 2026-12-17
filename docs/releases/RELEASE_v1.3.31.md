# Anak v1.3.31 — Fail-Low Parent History Bonus (+4.86 Elo / +8.60 nElo)

**Release Date:** 2026-12-17  
**Category:** Search & History Patch Release (Idea 3.10 — Wave 2 Tweakeroo)  
**Estimated Elo:** **3587 ± 6** (`+4.86 ± 6.09` logistic Elo / `+8.60 ± 10.77` fastchess nElo vs `v1.3.30` in 4,000 games at `5+0.05`, `94.13%` LOS)

## What Changed
- **Fail-Low Parent History Bonus (`src/Anak.Search/Minimax/AlphaBetaEngine.cs`):**
  - When a node fails low (`bestScore <= alphaOrig`) at `ply >= 1` and the opponent's previous move (`_stack[ply - 1].CurrentMove`) was quiet, award a scaled history bonus (`HistoryTable.CalculateBonus(depth) >> 2`) to both `_history` and 1-ply `_continuationHistory` for that prior move.

## Validation (`Anak-Dev` vs `Anak v1.3.30`)
- **Time Control:** `5+0.05` (64 MB hash, 1T, `openings.epd`)
- **Score:** `2028.0 / 4000` (`50.70%`, `922W / 866L / 2212D`)
- **Pentanomial Pairs:** `LL: 13, LD: 223, DD/WL: 517, WD: 222, WW: 25` (`LLR: +0.50`)
- **Elo:** `+4.86 ± 6.09` logistic Elo (`+8.60 ± 10.77` fastchess nElo, `94.13%` LOS)
- **PGN:** [`anak_dev_vs_v1.3.30_20261217_131006.pgn`](../../tools/fastchess/results/anak_dev_vs_v1.3.30_20261217_131006.pgn)
