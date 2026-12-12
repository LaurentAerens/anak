# Anak v1.3.8 Release Notes

**Release Date:** 2026-12-12  
**Category:** Time Management — Winning Position Time-Cut Threshold (`150 -> 450 cp`) (Patch Release)  
**Estimated Rating:** **3533 ± 7 Elo** (**`+0.78 ± 4.31` logistic Elo** / **`+1.95 ± 10.77` fastchess nElo** vs `v1.3.7` in 4,000 games at `5+0.05`, **`63.89%` LOS**)

---

## Summary

`v1.3.8` fixes a winning-conversion time-management leak identified in the Weakness Finder DuckDB analytics: `GetTargetSearchTime` previously contracted soft time to `85%` as soon as `score >= 150 cp` (`+1.5` pawns) with `StableMoveDepths >= 3`, starving conversion accuracy in fragile `+1.5` to `+4.5` pawn positions.

### Key Changes

1. **Winning Early Time-Cut Threshold (`src/Anak.Search/Minimax/AlphaBetaEngine.cs`)**
   - Raised the `GetTargetSearchTime` early-exit score threshold from `150` cp to `450` cp (`>= +4.5` pawns) so Anak allocates its full soft time budget when converting `+1.5` to `+4.5` pawn advantages.

---

## Validation

- **Unit Tests:** `dotnet test -c Release` — **437 / 437 passed** (`0` failed, `0` skipped).
- **Tier 1 Sanity (`3+0.03`, 250 games vs `v1.3.7`):** `128.0 / 250` (`51.20%`, `+65 -59 =126`, **`+8.34 ± 21.09` logistic Elo**, **`+17.06 ± 43.07` fastchess nElo**, **`78.13%` LOS**).
- **Tier 2 Blitz Validation (`5+0.05`, 64 MB hash, 1T, 4,000 games vs `v1.3.7`):** `2004.5 / 4000` (`50.11%`, `+878 -869 =2253`, `Ptnml(0-2): [13, 264, 1437, 273, 13]`, **`+0.78 ± 4.31` logistic Elo**, **`+1.95 ± 10.77` fastchess nElo**, **`63.89%` LOS**, `LLR: +0.06`).
