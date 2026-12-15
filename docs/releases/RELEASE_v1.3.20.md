# Anak v1.3.20 Release Notes

**Release Date:** 2026-12-15  
**Category:** Reductions & History Heuristic — Post-LMR False Fail-High Continuation History Malus (Patch Release)  
**Estimated Rating:** **3563 ± 6 Elo** (**`+3.21 ± 6.16` logistic Elo** / **`+5.62 ± 10.77` fastchess nElo** vs `v1.3.19` in 4,000 games at `5+0.05`, **`84.66%` LOS**)

---

## Summary

`v1.3.20` adds a **Post-LMR False Fail-High Continuation History Malus** in `AlphaBetaEngine`: when an LMR-reduced quiet move fails high (`score > alpha`) at reduced depth and then fails low (`score <= alpha`) on the full re-search, its 1-ply and 2-ply continuation history entries immediately receive a half-malus (`-HistoryTable.CalculateMalus(nextDepth) >> 1`).

### Key Changes

1. **Post-LMR Continuation History Malus (`src/Anak.Search/Minimax/AlphaBetaEngine.cs`)**
   - After an LMR re-search (`reSearchDepth > searchDepth`), if `!_engine._stopped && score <= alpha && !move.IsCapture && !move.IsPromotion`, updates `_continuationHistory.Update1Ply` and `Update2Ply` with `-(HistoryTable.CalculateMalus(nextDepth) >> 1)`.

---

## Validation

- **Unit Tests:** `dotnet test -c Release` — **437 / 437 passed** (`0` failed, `0` skipped).
- **Tier 1 Sanity (`3+0.03`, 250 games vs `v1.3.19`):** `135.5 / 250` (`54.20%`, `+74 -53 =123`, **`+29.25 ± 29.03` logistic Elo**, **`+43.71 ± 43.07` fastchess nElo**, **`97.66%` LOS**).
- **Tier 2 Blitz Validation (`5+0.05`, 64 MB hash, 1T, 4,000 games vs `v1.3.19`):** `2018.5 / 4000` (`50.46%`, `+918 -881 =2201`, `Ptnml(0-2): [38, 469, 965, 474, 54]`, **`+3.21 ± 6.16` logistic Elo**, **`+5.62 ± 10.77` fastchess nElo**, **`84.66%` LOS**, `LLR: +0.31`).
