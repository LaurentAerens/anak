# Anak v1.3.30 — Enhanced IIR on Cut/PV Nodes Only (+5.13 Elo / +8.97 nElo)

**Release Date:** 2026-12-17  
**Category:** Search & Reductions Patch Release (Idea 2.2 — Wave 2 Tweakeroo)  
**Estimated Elo:** **3582 ± 6** (`+5.13 ± 6.15` logistic Elo / `+8.97 ± 10.77` fastchess nElo vs `v1.3.29` in 4,000 games at `5+0.05`, `94.88%` LOS)

## What Changed
- **Enhanced Internal Iterative Reductions (`src/Anak.Search/Minimax/AlphaBetaEngine.cs`):**
  - Replaced `depth >= 3 && ttMove.IsNull` with `(isPv || cutNode) && depth >= 4 && (ttMove.IsNull || (ttHit && entry.Depth + 4 < depth))`.
  - Avoids over-reducing All-nodes at `depth == 3` while extending IIR to Cut/PV nodes with stale (`entry.Depth + 4 < depth`) TT entries.

## Validation (`Anak-Dev` vs `Anak v1.3.29`)
- **Time Control:** `5+0.05` (64 MB hash, 1T, `openings.epd`)
- **Score:** `2029.5 / 4000` (`50.74%`, `934W / 875L / 2191D`)
- **Pentanomial Pairs:** `LL: 23, LD: 214, DD/WL: 484, WD: 259, WW: 20` (`LLR: +0.53`)
- **Elo:** `+5.13 ± 6.15` logistic Elo (`+8.97 ± 10.77` fastchess nElo, `94.88%` LOS)
- **PGN:** [`anak_dev_vs_v1.3.29_20261217_114257.pgn`](../../tools/fastchess/results/anak_dev_vs_v1.3.29_20261217_114257.pgn)
