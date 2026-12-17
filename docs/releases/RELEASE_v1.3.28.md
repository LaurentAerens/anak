# Anak v1.3.28 — High-Margin `depth+1` History Bonus (+1.39 Elo / +2.42 nElo)

**Release Date:** 2026-12-17  
**Category:** Search & History Patch Release (Idea 3.9b — Wave 1 Tweakeroo)  
**Estimated Elo:** **3574 ± 6** (`+1.39 ± 6.19` logistic Elo / `+2.42 ± 10.77` fastchess nElo vs `v1.3.27` in 4,000 games at `5+0.05`, `67.01%` LOS)

## What Changed
- **High-Margin `depth + 1` History Bonus (`src/Anak.Search/Minimax/AlphaBetaEngine.cs`):**
  - Previously (Idea 3.9b), awarding `depth + 1` history bonus at `score > beta + 80` fired too frequently on ordinary cutoffs (`-2.00` Elo).
  - Raised the threshold to `score > beta + 140` (`highMargin` parameter in `UpdateHistoriesOnCutoff`), boosting `bonus` to `HistoryTable.CalculateBonus(depth + 1)` while keeping quiet/capture malus at `depth`.

## Validation (`Anak-Dev` vs `Anak v1.3.27`)
- **Time Control:** `5+0.05` (64 MB hash, 1T, `openings.epd`)
- **Score:** `2008.0 / 4000` (`50.20%`, `910W / 894L / 2196D`)
- **Pentanomial Pairs:** `LL: 18, LD: 232, DD/WL: 486, WD: 244, WW: 20` (`LLR: +0.09`)
- **Elo:** `+1.39 ± 6.19` logistic Elo (`+2.48 ± 7.61` normalized Elo, `67.01%` LOS)
- **PGN:** [`anak_dev_vs_v1.3.27_20261217_084249.pgn`](../../tools/fastchess/results/anak_dev_vs_v1.3.27_20261217_084249.pgn)
