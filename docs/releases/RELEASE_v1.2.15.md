# Anak v1.2.15 Release Notes

**Release Date:** 2026-11-30  
**Category:** Search / Late Move Pruning (Patch Release)  
**Estimated Rating:** **3286 ± 5 Elo** (1T)

---

## Summary

`v1.2.15` extends **Late Move Pruning (LMP)** in `AlphaBetaEngine` from `depth <= 3` to `depth <= 4` using the existing quadratic, improving-aware move count threshold (`LmpBase + (improving ? LmpMultiplier : 1) * depth * depth`), pruning hopeless late quiet moves at depth 4 with zero overhead.

### Key Changes

1. **Extend LMP to `depth <= 4` (`src/Anak.Search/Minimax/AlphaBetaEngine.cs`)**
   - Changed `if (depth <= 3 && isQuiet)` to `if (depth <= 4 && isQuiet)` in the LMP pruning block.

---

## Validation

- **Unit Tests:** `dotnet test -c Release` — **420 / 420 passed** (0 failed, 0 skipped; `baseline_snapshots_64.json` regenerated for the updated LMP tree).
- **8,000-Game Self-Play (`v1.2.15` vs `v1.2.14` at `1+0.01`):** `4010.0 / 8000` (`50.12%`, `2547W / 2527L / 2926D`), **`+0.87 ± 5.73` logistic Elo** (`+1.15 ± 7.61` fastchess nElo, **`61.69%` LOS**, `Ptnml(0-2): [334, 912, 1493, 922, 339]`, `0` timeouts).
