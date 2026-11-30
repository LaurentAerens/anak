# Anak v1.2.13 Release Notes

**Release Date:** 2026-11-30  
**Category:** Search / Check Extensions (Patch Release)  
**Estimated Rating:** **3281 ± 5 Elo** (1T)

---

## Summary

`v1.2.13` caps in-search check extensions at `ply < 2 * _rootDepth` in `AlphaBetaEngine`, preventing exponential tree explosions in deep checking sequences while preserving tactical accuracy near the root.

### Key Changes

1. **Check Extension Ply Cap (`src/Anak.Search/Minimax/AlphaBetaEngine.cs`)**
   - Guarded check extensions with `ply < 2 * _rootDepth` (`if (inCheck && depth < MaxSearchDepth && ply < 2 * _rootDepth) { depth++; }`).

---

## Validation

- **Unit Tests:** `dotnet test -c Release` — **420 / 420 passed** (0 failed, 0 skipped; `baseline_snapshots_64.json` regenerated for the updated check extension tree).
- **8,000-Game Self-Play (`v1.2.13` vs `v1.2.12` at `1+0.01`):** `4020.5 / 8000` (`50.26%`, `2541W / 2500L / 2959D`), **`+1.78 ± 5.35` logistic Elo** (`+2.54 ± 7.61` fastchess nElo, **`74.31%` LOS**, `Ptnml(0-2): [271, 867, 1683, 908, 271]`).
