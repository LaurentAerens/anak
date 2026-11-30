# Anak v1.2.10 Release Notes

**Release Date:** 2026-11-30  
**Category:** Search / Shallow Pruning (Patch Release)  
**Estimated Rating:** **3274 ± 5 Elo** (1T)

---

## Summary

`v1.2.10` adds shallow **Razoring (`depth <= 2`)** in `AlphaBetaEngine`, dropping directly into `QuiescenceSearch` when static evaluation is far below `alpha` (`eval + 300 * depth < alpha`) on non-PV, non-check nodes.

### Key Changes

1. **Shallow Razoring (`src/Anak.Search/Minimax/AlphaBetaEngine.cs`)**
   - On non-PV, non-check nodes at `depth <= 2` (outside singular exclusion and mate bounds), when `eval + 300 * depth < alpha`, runs `QuiescenceSearch(alpha, alpha + 1)` and returns immediately if `razorScore <= alpha`.

---

## Validation

- **Unit Tests:** `dotnet test -c Release` — **420 / 420 passed** (0 failed, 0 skipped; `baseline_snapshots_64.json` regenerated for the updated shallow search tree).
- **8,000-Game Self-Play (`v1.2.10` vs `v1.2.9` at `1+0.01`):** `4021.0 / 8000` (`50.26%`, `2542W / 2500L / 2958D`), **`+1.82 ± 5.69` logistic Elo** (`+3.72 ± 5.38` normalized Elo / `+2.44 ± 7.61` fastchess nElo, `73.50%` LOS, `Ptnml(0-2): [329, 884, 1547, 896, 344]`).
