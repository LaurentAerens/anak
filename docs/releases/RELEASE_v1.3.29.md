# Anak v1.3.29 — Singular Search Multi-Cut Pruning (+3.21 Elo / +5.67 nElo)

**Release Date:** 2026-12-17  
**Category:** Search & Pruning Patch Release (Idea 2.10 — Wave 2 Tweakeroo)  
**Estimated Elo:** **3577 ± 6** (`+3.21 ± 6.11` logistic Elo / `+5.67 ± 10.77` fastchess nElo vs `v1.3.28` in 4,000 games at `5+0.05`, `84.89%` LOS)

## What Changed
- **Singular Search Multi-Cut (`src/Anak.Search/Minimax/AlphaBetaEngine.cs`):**
  - When the singular extension excluded-move verification search fails high (`sScore >= singularBeta`) AND `singularBeta >= beta`, return `singularBeta` immediately as a multi-cut beta cutoff rather than continuing the node or only applying a `-1` negative extension.

## Validation (`Anak-Dev` vs `Anak v1.3.28`)
- **Time Control:** `5+0.05` (64 MB hash, 1T, `openings.epd`)
- **Score:** `2018.5 / 4000` (`50.46%`, `905W / 868L / 2227D`)
- **Pentanomial Pairs:** `LL: 21, LD: 236, DD/WL: 472, WD: 250, WW: 21` (`LLR: +0.31`)
- **Elo:** `+3.21 ± 6.11` logistic Elo (`+5.67 ± 10.77` fastchess nElo, `84.89%` LOS)
- **PGN:** [`anak_dev_vs_v1.3.28_20261217_101524.pgn`](../../tools/fastchess/results/anak_dev_vs_v1.3.28_20261217_101524.pgn)
