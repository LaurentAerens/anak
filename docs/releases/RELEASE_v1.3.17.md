# Anak v1.3.17 Release Notes

**Release Date:** 2026-12-14  
**Category:** Move Ordering & History Heuristic — 4-Ply Continuation History (Patch Release)  
**Estimated Rating:** **3552 ± 6 Elo** (**`+1.91 ± 5.97` logistic Elo** / **`+3.45 ± 10.77` fastchess nElo** vs `v1.3.16` in 4,000 games at `5+0.05`, **`73.48%` LOS**)

---

## Summary

`v1.3.17` adds a **4-Ply Continuation History** (`_table4Ply`, 2 MB) weighted at `0.5x` (`>> 1`) in `MovePicker` and LMR `statScore`, correlating quiet moves with our own move from 4 plies earlier without overpowering 1-ply and 2-ply continuation signals.

### Key Changes

1. **4-Ply Continuation Table (`src/Anak.Search/Minimax/History/ContinuationHistory.cs`)**
   - Added `_table4Ply` (`16 * 64 * 16 * 64` `short[]`, 2 MB) with `Get4PlySliceOrZero`, `Get4PlyAt`, and gravity-damped `Update4Ply`.
2. **Move Ordering & LMR Integration (`src/Anak.Search/Minimax/MovePicker.cs`, `src/Anak.Search/Minimax/AlphaBetaEngine.cs`)**
   - Added `prev4Offset` to `MovePicker` (`PickBestContinuationMove` and `ScoreQuiets`), adding `(conthist4 >> 1)` to quiet move scores.
   - Added `(conthist4 >> 1)` into LMR `statScore` and updated 4-ply continuation history on quiet beta cutoffs (bonus) and failed quiets (malus).

---

## Validation

- **Unit Tests:** `dotnet test -c Release` — **437 / 437 passed** (`0` failed, `0` skipped).
- **Tier 1 Sanity (`3+0.03`, 250 games vs `v1.3.16`):** `123.5 / 250` (`49.40%`, `+54 -57 =139`, **`-4.17 ± 23.30` logistic Elo**, **`-7.72 ± 43.07` fastchess nElo**, **`36.27%` LOS**).
- **Tier 2 Blitz Validation (`5+0.05`, 64 MB hash, 1T, 4,000 games vs `v1.3.16`):** `2011.0 / 4000` (`50.28%`, `+916 -894 =2190`, `Ptnml(0-2): [28, 480, 974, 478, 40]`, **`+1.91 ± 5.97` logistic Elo**, **`+3.45 ± 10.77` fastchess nElo**, **`73.48%` LOS**, `LLR: +0.16`).
