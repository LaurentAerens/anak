# Anak v1.3.18 Release Notes

**Release Date:** 2026-12-14  
**Category:** Root Search & Aspiration Windows — Squared-Score Dynamic Window Delta (Patch Release)  
**Estimated Rating:** **3556 ± 6 Elo** (**`+4.08 ± 6.20` logistic Elo** / **`+7.10 ± 10.77` fastchess nElo** vs `v1.3.17` in 4,000 games at `5+0.05`, **`90.18%` LOS**)

---

## Summary

`v1.3.18` replaces the fixed aspiration window half-width at `currentDepth >= 6` with a **Squared-Score Dynamic Window** (`delta = 8 + (clampedPrev * clampedPrev) / 16384`), tightening aspiration windows in balanced positions while automatically widening them in lopsided positions.

### Key Changes

1. **Squared-Score Aspiration Window (`src/Anak.Search/Minimax/AlphaBetaEngine.cs`)**
   - At `currentDepth >= 6`, initializes `delta = 8 + (clampedPrev * clampedPrev) / 16384` (where `clampedPrev = Math.Clamp(prevScore, -3000, 3000)`).

---

## Validation

- **Unit Tests:** `dotnet test -c Release` — **437 / 437 passed** (`0` failed, `0` skipped).
- **Tier 1 Sanity (`3+0.03`, 250 games vs `v1.3.17`):** `128.0 / 250` (`51.20%`, `+65 -59 =126`, **`+8.34 ± 24.68` logistic Elo**, **`+14.59 ± 43.07` fastchess nElo**, **`74.66%` LOS**).
- **Tier 2 Blitz Validation (`5+0.05`, 64 MB hash, 1T, 4,000 games vs `v1.3.17`):** `2023.5 / 4000` (`50.59%`, `+928 -881 =2191`, `Ptnml(0-2): [34, 486, 930, 499, 51]`, **`+4.08 ± 6.20` logistic Elo**, **`+7.10 ± 10.77` fastchess nElo**, **`90.18%` LOS**, `LLR: +0.40`).
