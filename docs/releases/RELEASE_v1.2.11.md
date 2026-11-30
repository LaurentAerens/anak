# Anak v1.2.11 Release Notes

**Release Date:** 2026-11-30  
**Category:** Search / Late Move Reductions (Patch Release)  
**Estimated Rating:** **3277 ± 5 Elo** (1T)

---

## Summary

`v1.2.11` adds **`ttCapture` +1 LMR** in `AlphaBetaEngine`: when the transposition table best move is a capture (`!ttMove.IsNull && ttMove.IsCapture`), late quiet moves receive an extra `+1` ply Late Move Reduction because tactical positions with a capture as the TT move rarely fail high on late quiet moves.

### Key Changes

1. **`ttCapture` LMR Reduction (`src/Anak.Search/Minimax/AlphaBetaEngine.cs`)**
   - Tracks `bool ttCapture = !ttMove.IsNull && ttMove.IsCapture` before the move loop and adds `r++` to quiet-move LMR when `ttCapture` is true.

---

## Validation

- **Unit Tests:** `dotnet test -c Release` — **420 / 420 passed** (0 failed, 0 skipped; `baseline_snapshots_64.json` regenerated for the updated LMR tree).
- **8,000-Game Self-Play (`v1.2.11` vs `v1.2.10` at `1+0.01`):** `4039.5 / 8000` (`50.49%`, `2584W / 2505L / 2911D`), **`+3.43 ± 5.74` logistic Elo** (`+4.55 ± 7.61` fastchess nElo, **`87.93%` LOS**, `Ptnml(0-2): [341, 853, 1551, 896, 359]`).
