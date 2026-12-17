# Anak v1.3.27 — Middlegame King-Ring Aggression LMR (+1.39 Elo / +2.58 nElo)

**Release Date:** 2026-12-17  
**Category:** Search & Reductions Patch Release (Idea 7.2 — Wave 1 Tweakeroo)  
**Estimated Elo:** **3573 ± 6** (`+1.39 ± 5.80` logistic Elo / `+2.58 ± 10.77` fastchess nElo vs `v1.3.26` in 4,000 games at `5+0.05`, `68.08%` LOS)

## What Changed
- **Middlegame King-Ring Aggression LMR (`src/Anak.Search/Minimax/AlphaBetaEngine.cs`):**
  - Previously (Idea 7.2), relaxing LMR for quiet moves into the enemy king ring was ungated and flat (`-0.69` Elo) because it fired in king-and-pawn endgames.
  - Gated on middlegame (`BitOperations.PopCount(board.Occupied) >= 16`) and using fractional `1024`-scaled LMR (`rScaled -= 512`, `-0.5` ply) for quiet moves targeting `Bitboard.GetKingAttacks(enemyKingSq)`.

## Validation (`Anak-Dev` vs `Anak v1.3.26`)
- **Time Control:** `5+0.05` (64 MB hash, 1T, `openings.epd`)
- **Score:** `2008.0 / 4000` (`50.20%`, `947W / 931L / 2122D`)
- **Pentanomial Pairs:** `LL: 9, LD: 242, DD/WL: 481, WD: 254, WW: 14` (`LLR: +0.10`)
- **Elo:** `+1.39 ± 5.80` logistic Elo (`+3.53 ± 7.61` normalized Elo, `68.08%` LOS)
- **PGN:** [`anak_dev_vs_v1.3.26_20261217_012839.pgn`](../../tools/fastchess/results/anak_dev_vs_v1.3.26_20261217_012839.pgn)
