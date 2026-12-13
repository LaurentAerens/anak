# Anak v1.3.14 Release Notes

**Release Date:** 2026-12-13  
**Category:** Evaluation & Search — 2-Ply Continuation Correction History (Patch Release)  
**Estimated Rating:** **3544 ± 6 Elo** (**`+0.87 ± 5.83` logistic Elo** / **`+1.60 ± 10.77` fastchess nElo** / **`+0.95 ± 7.61` normalized Elo** vs `v1.3.13` in 4,000 games at `5+0.05`, **`61.48%` LOS**)

---

## Summary

`v1.3.14` expands `CorrectionHistory` with a **2-Ply Continuation Correction History** table (`_cont2Table`, 4 KB), keyed by the side-to-move's own previous move (`prev2Piece, prev2To`), complementing the existing 1-ply opponent-move continuation correction table.

### Key Changes

1. **2-Ply Continuation Correction History (`src/Anak.Search/Minimax/History/CorrectionHistory.cs`, `src/Anak.Search/Minimax/AlphaBetaEngine.cs`)**
   - Added `_cont2Table` (`short[2 * 16 * 64]`) with half-weight blending (`cont2Corr >> 1`) in `GetCorrection` and half-weight EMA updates (`weight >> 1`) in `Update`.
   - Passed `prev2Piece, prev2To` into `GetAdjustedEval` and both `Update` call sites in `AlphaBeta<TNode>`.

---

## Validation

- **Unit Tests:** `dotnet test -c Release` — **437 / 437 passed** (`0` failed, `0` skipped).
- **Tier 1 Sanity (`3+0.03`, 250 games vs `v1.3.13`):** `126.0 / 250` (`50.40%`, `+65 -63 =122`, **`+2.78 ± 28.63` logistic Elo**, **`+4.19 ± 43.07` fastchess nElo**, **`57.56%` LOS**).
- **Tier 2 Blitz Validation (`5+0.05`, 64 MB hash, 1T, 4,000 games vs `v1.3.13`):** `2005.0 / 4000` (`50.12%`, `+865 -855 =2280`, `Ptnml(0-2): [37, 444, 1018, 474, 27]`, **`+0.87 ± 5.83` logistic Elo**, **`+1.60 ± 10.77` fastchess nElo**, **`+0.95 ± 7.61` normalized Elo**, **`61.48%` LOS**, `LLR: +0.04`).
