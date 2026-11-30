# Anak v1.2.14 Release Notes

**Release Date:** 2026-11-30  
**Category:** Search / Internal Iterative Reductions (Patch Release)  
**Estimated Rating:** **3285 ± 5 Elo** (1T)

---

## Summary

`v1.2.14` lowers the **Internal Iterative Reductions (IIR)** trigger threshold in `AlphaBetaEngine` from `depth >= 4` to `depth >= 3` when no transposition table move is available (`ttMove.IsNull`). Reducing unvisited depth-3 nodes to depth 2 enables shallow razoring and tighter futility/LMP pruning with zero overhead.

### Key Changes

1. **IIR at `depth >= 3` (`src/Anak.Search/Minimax/AlphaBetaEngine.cs`)**
   - Changed `if (depth >= 4 && ttMove.IsNull) { depth--; }` to `if (depth >= 3 && ttMove.IsNull) { depth--; }`.

---

## Validation

- **Unit Tests:** `dotnet test -c Release` — **420 / 420 passed** (0 failed, 0 skipped; `baseline_snapshots_64.json` regenerated for the updated IIR tree).
- **8,000-Game Self-Play (`v1.2.14` vs `v1.2.13` at `1+0.01`):** `4050.5 / 8000` (`50.63%`, `2610W / 2509L / 2881D`), **`+4.39 ± 5.79` logistic Elo** (`+5.77 ± 7.61` fastchess nElo, **`93.13%` LOS**, `Ptnml(0-2): [346, 871, 1472, 958, 353]`).
