# Anak v1.3.33 — `opponentWorsening` Fractional LMR Nudge (+1.74 Elo / +3.09 nElo)

**Release Date:** 2026-12-18  
**Category:** Search & Reductions Patch Release (Idea 3.13 — Wave 3 Tweakeroo)  
**Estimated Elo:** **3592 ± 6** (`+1.74 ± 6.06` logistic Elo / `+3.09 ± 10.77` fastchess nElo vs `v1.3.32` in 4,000 games at `5+0.05`, `71.28%` LOS)

## What Changed
- **`opponentWorsening` Fractional LMR (`src/Anak.Search/Minimax/AlphaBetaEngine.cs`):**
  - Previously (Idea 3.13), applying `opponentWorsening` as a coarse `±1` integer ply shift regressed (`-9.12` Elo).
  - Re-introduced on top of `1024`-scaled fractional LMR (`v1.3.26`): computes `opponentWorsening = !inCheck && ply >= 1 && !_stack[ply - 1].InCheck && _stack[ply - 1].StaticEval != -Value.InfiniteValue && staticEval + _stack[ply - 1].StaticEval > 2` and applies `rScaled -= 256` (`-0.25` ply) to quiet moves.

## Validation (`Anak-Dev` vs `Anak v1.3.32`)
- **Time Control:** `5+0.05` (64 MB hash, 1T, `openings.epd`)
- **Score:** `2010.0 / 4000` (`50.25%`, `918W / 898L / 2184D`)
- **Pentanomial Pairs:** `LL: 23, LD: 232, DD/WL: 494, WD: 233, WW: 18` (`LLR: +0.14`)
- **Elo:** `+1.74 ± 6.06` logistic Elo (`+3.09 ± 10.77` fastchess nElo, `71.28%` LOS)
- **PGN:** [`anak_dev_vs_v1.3.32_20261217_231252.pgn`](../../tools/fastchess/results/anak_dev_vs_v1.3.32_20261217_231252.pgn)
