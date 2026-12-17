# Anak v1.3.32 — History-Modified Quiescence SEE Pruning (+3.13 Elo / +5.52 nElo)

**Release Date:** 2026-12-17  
**Category:** Search & Quiescence Patch Release (Idea 6.10b — Wave 2 Tweakeroo)  
**Estimated Elo:** **3590 ± 6** (`+3.13 ± 6.10` logistic Elo / `+5.52 ± 10.77` fastchess nElo vs `v1.3.31` in 4,000 games at `5+0.05`, `84.27%` LOS)

## What Changed
- **History-Modified QSearch SEE (`src/Anak.Search/Minimax/QuiescenceSearch.cs`):**
  - Replaced the fixed `if (see < 0) continue;` cutoff in quiescence capture pruning with `if (see < -(capHist >> 6)) continue;`.
  - Uses a gentle `capHist >> 6` tie-breaker so historically strong captures survive borderline negative SEE while historically failing `SEE == 0` captures are pruned cleanly.

## Validation (`Anak-Dev` vs `Anak v1.3.31`)
- **Time Control:** `5+0.05` (64 MB hash, 1T, `openings.epd`)
- **Score:** `2018.0 / 4000` (`50.45%`, `934W / 898L / 2168D`)
- **Pentanomial Pairs:** `LL: 15, LD: 249, DD/WL: 476, WD: 237, WW: 23` (`LLR: +0.30`)
- **Elo:** `+3.13 ± 6.10` logistic Elo (`+5.52 ± 10.77` fastchess nElo, `84.27%` LOS)
- **PGN:** [`anak_dev_vs_v1.3.31_20261217_160231.pgn`](../../tools/fastchess/results/anak_dev_vs_v1.3.31_20261217_160231.pgn)
