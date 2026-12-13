# Anak v1.3.12 Release Notes

**Release Date:** 2026-12-13  
**Category:** Search & Pruning — ProbCut MVV-LVA Capture Sorting (Patch Release)  
**Estimated Rating:** **3542 ± 6 Elo** (**`+1.30 ± 5.99` logistic Elo** / **`+2.34 ± 10.77` fastchess nElo** vs `v1.3.11` in 4,000 games at `5+0.05`, **`66.50%` LOS**)

---

## Summary

`v1.3.12` adds MVV-LVA capture ordering inside `TryProbCut` so ProbCut tests the highest-value captures first rather than iterating over `GenerateLegalCaptures` in raw move-generator order.

### Key Changes

1. **ProbCut MVV-LVA Ordering (`src/Anak.Search/Minimax/AlphaBetaEngine.cs`)**
   - When `TryProbCut` generates multiple captures (`pcMoves.Count > 1`), scores them with `MovePicker.GetMvvLva` and orders them descending before running the shallow ProbCut verification searches.

---

## Validation

- **Unit Tests:** `dotnet test -c Release` — **437 / 437 passed** (`0` failed, `0` skipped).
- **Tier 1 Sanity (`3+0.03`, 250 games vs `v1.3.11`):** `125.0 / 250` (`50.00%`, `+52 -52 =146`, **`0.00 ± 21.12` logistic Elo**, **`0.00 ± 43.07` fastchess nElo**, **`50.00%` LOS**).
- **Tier 2 Blitz Validation (`5+0.05`, 64 MB hash, 1T, 4,000 games vs `v1.3.11`):** `2007.5 / 4000` (`50.19%`, `+892 -877 =2231`, `Ptnml(0-2): [41, 460, 971, 499, 29]`, **`+1.30 ± 5.99` logistic Elo**, **`+2.34 ± 10.77` fastchess nElo**, **`66.50%` LOS**, `LLR: +0.09`).
