# Anak v1.3.16 Release Notes

**Release Date:** 2026-12-14  
**Category:** Move Ordering & Tactical Search — Check-Evasion History Ordering in Quiescence Search (Patch Release)  
**Estimated Rating:** **3550 ± 6 Elo** (**`+4.26 ± 5.86` logistic Elo** / **`+7.82 ± 10.77` fastchess nElo** vs `v1.3.15` in 4,000 games at `5+0.05`, **`92.28%` LOS**)

---

## Summary

`v1.3.16` introduces **Check-Evasion History Ordering** inside `QuiescenceSearch` (Idea 2.11), replacing unordered `0`-scored quiet check evasions and flat capture ordering with full Butterfly + 1-ply Continuation History for quiet evasions and MVV-LVA + `CaptureHistory` for capture evasions.

### Key Changes

1. **Quiescence Check-Evasion Scoring (`src/Anak.Search/Minimax/QuiescenceSearch.cs`, `src/Anak.Search/Minimax/AlphaBetaEngine.cs`)**
   - Passed the worker's `HistoryTable`, `CaptureHistory`, and `ContinuationHistory` into `QuiescenceSearch`.
   - When `inCheck` in Quiescence Search:
     - Capture evasions are scored with `MovePicker.GetMvvLva(moved, captured, m) + 50_000 + capHist`.
     - Quiet evasions are scored with `ButterflyHistory + 1-ply ContinuationHistory` instead of `0`.

---

## Validation

- **Unit Tests:** `dotnet test -c Release` — **437 / 437 passed** (`0` failed, `0` skipped).
- **Tier 1 Sanity (`3+0.03`, 250 games vs `v1.3.15`):** `133.0 / 250` (`53.20%`, `+67 -51 =132`, **`+22.27 ± 24.19` logistic Elo**, **`+39.82 ± 43.07` fastchess nElo**, **`96.50%` LOS**).
- **Tier 2 Blitz Validation (`5+0.05`, 64 MB hash, 1T, 4,000 games vs `v1.3.15`):** `2024.5 / 4000` (`50.61%`, `+911 -862 =2227`, `Ptnml(0-2): [27, 452, 1001, 485, 35]`, **`+4.26 ± 5.86` logistic Elo**, **`+7.82 ± 10.77` fastchess nElo**, **`92.28%` LOS**, `LLR: +0.45`).
