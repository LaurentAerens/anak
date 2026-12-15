# Anak v1.3.21 Release Notes

**Release Date:** 2026-12-15  
**Category:** Reductions & Search Selectivity — Heavy-Light Decomposition / Critical Chain Length LMR (Patch Release)  
**Estimated Rating:** **3564 ± 6 Elo** (**`+0.61 ± 5.91` logistic Elo** / **`+1.11 ± 10.77` fastchess nElo** / **`+4.23 ± 7.62` normalized Elo** vs `v1.3.20` in 4,000 games at `5+0.05`, **`57.99%` LOS**)

---

## Summary

`v1.3.21` implements **Critical Chain Length LMR** (inspired by Heavy-Light Decomposition in Reckless `#1124`): `SearchStack` tracks `CriticalChain` (the number of consecutive first-move `"heavy edges"` leading into a ply), and reduces quiet LMR by `1` ply when `CriticalChain >= 4`.

### Key Changes

1. **Critical Chain Tracking (`src/Anak.Search/Minimax/SearchStack.cs`, `src/Anak.Search/Minimax/AlphaBetaEngine.cs`)**
   - Added `CriticalChain` (`byte`) on `SearchStack`, incremented on `movesSearched == 0` and reset to `0` on `movesSearched > 0` or null move.
   - In quiet LMR, applies `r--` when `_stack[ply].CriticalChain >= 4`.

---

## Validation

- **Unit Tests:** `dotnet test -c Release` — **437 / 437 passed** (`0` failed, `0` skipped).
- **Tier 1 Sanity (`3+0.03`, 250 games vs `v1.3.20`):** `125.0 / 250` (`50.00%`, `+55 -55 =140`, **`+0.00 ± 25.89` logistic Elo**, **`+4.90 ± 30.34` normalized Elo**, **`50.00%` LOS**).
- **Tier 2 Blitz Validation (`5+0.05`, 64 MB hash, 1T, 4,000 games vs `v1.3.20`):** `2003.5 / 4000` (`50.09%`, `+899 -892 =2209`, `Ptnml(0-2): [31, 471, 993, 470, 35]`, **`+0.61 ± 5.91` logistic Elo**, **`+1.11 ± 10.77` fastchess nElo**, **`+4.23 ± 7.62` normalized Elo**, **`57.99%` LOS**, `LLR: +0.01`).
