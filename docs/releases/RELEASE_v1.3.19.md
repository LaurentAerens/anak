# Anak v1.3.19 Release Notes

**Release Date:** 2026-12-14  
**Category:** Pruning & Search Selectivity — Extended LMR-Depth Futility Pruning (Patch Release)  
**Estimated Rating:** **3560 ± 6 Elo** (**`+3.91 ± 5.83` logistic Elo** / **`+7.22 ± 10.77` fastchess nElo** vs `v1.3.18` in 4,000 games at `5+0.05`, **`90.57%` LOS**)

---

## Summary

`v1.3.19` extends **Futility Pruning** beyond `depth <= 3` to `depth 4..8` using the post-LMR effective depth (`lmrDepth = Math.Max(0, depth - GetLmrReduction(depth, movesSearched))`), pruning non-checking quiet moves when `lmrDepth <= 6` and `eval + 120 + 90 * lmrDepth <= alpha`.

### Key Changes

1. **Extended LMR-Depth Futility Pruning (`src/Anak.Search/Minimax/AlphaBetaEngine.cs`)**
   - Added `depth >= 4 && depth <= 8` futility pruning for non-PV, non-check, non-checking quiet moves (`movesSearched > 0`, `bestScore > -TTEntry.MateBound`) gated on `lmrDepth <= 6 && eval + 120 + 90 * lmrDepth <= alpha`.

---

## Validation

- **Unit Tests:** `dotnet test -c Release` — **437 / 437 passed** (`0` failed, `0` skipped).
- **Tier 1 Sanity (`3+0.03`, 250 games vs `v1.3.18`):** `129.0 / 250` (`51.60%`, `+59 -51 =140`, **`+11.12 ± 24.04` logistic Elo**, **`+19.97 ± 43.07` fastchess nElo**, **`81.83%` LOS**).
- **Tier 2 Blitz Validation (`5+0.05`, 64 MB hash, 1T, 4,000 games vs `v1.3.18`):** `2022.5 / 4000` (`50.56%`, `+930 -885 =2185`, `Ptnml(0-2): [25, 453, 1010, 476, 36]`, **`+3.91 ± 5.83` logistic Elo**, **`+7.22 ± 10.77` fastchess nElo**, **`90.57%` LOS**, `LLR: +0.41`).
