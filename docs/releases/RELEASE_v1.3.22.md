# Anak v1.3.22 Release Notes

**Release Date:** 2026-12-15  
**Category:** Time Management — Phase-Aware Time Allocation Curve (Patch Release)  
**Estimated Rating:** **3566 ± 6 Elo** (**`+1.74 ± 4.27` logistic Elo** / **`+4.38 ± 10.77` fastchess nElo** / **`+7.59 ± 7.62` normalized Elo** vs `v1.3.21` in 4,000 games at `5+0.05`, **`78.73%` LOS**)

---

## Summary

`v1.3.22` replaces the flat `TimeMovesToGo = 36` horizon in `TimeManager.Init` with a **Phase-Aware Time Allocation Curve** driven by `board.FullmoveNumber` and `pieceCount`, conserving clock in the opening (`movesToGo = 42` when `fullmoveNumber <= 12 && pieceCount >= 26`) and allocating more time in low-piece endgames (`movesToGo = 28` when `pieceCount <= 12`).

### Key Changes

1. **Phase-Aware `movesToGo` (`src/Anak.Search/Time/TimeManager.cs`, `src/Anak.Search/Minimax/AlphaBetaEngine.cs`)**
   - Passed `board.FullmoveNumber` and `BitOperations.PopCount(board.Occupied)` into `TimeManager.Init`.
   - When `limits.MovesToGo <= 0`: uses `TimeMovesToGo + 6` (`42`) in opening, `Math.Max(22, TimeMovesToGo - 8)` (`28`) when `pieceCount <= 12`, and `TimeMovesToGo` (`36`) otherwise.

---

## Validation

- **Unit Tests:** `dotnet test -c Release` — **437 / 437 passed** (`0` failed, `0` skipped).
- **Tier 1 Sanity (`3+0.03`, 250 games vs `v1.3.21`):** `123.5 / 250` (`49.40%`, `+61 -64 =125`, **`-4.17 ± 20.58` logistic Elo**, **`34.55%` LOS**).
- **Tier 2 Blitz Validation (`5+0.05`, 64 MB hash, 1T, 4,000 games vs `v1.3.21`):** `2010.0 / 4000` (`50.25%`, `+892 -872 =2236`, `Ptnml(0-2): [12, 254, 1451, 268, 15]`, **`+1.74 ± 4.27` logistic Elo**, **`+4.38 ± 10.77` fastchess nElo**, **`+7.59 ± 7.62` normalized Elo**, **`78.73%` LOS**, `LLR: +0.22`).
