# Anak v1.2.12 Release Notes

**Release Date:** 2026-11-30  
**Category:** Search / Singular Extensions (Patch Release)  
**Estimated Rating:** **3279 ± 5 Elo** (1T)

---

## Summary

`v1.2.12` adds **Singular Negative Extensions** in `AlphaBetaEngine`: when a singular-extension check at `depth >= 6` shows the TT move is not singular (`sScore >= singularBeta`) despite `ttScore >= beta`, the TT move is reduced by `-1` ply (`singularExtension = -1`), saving search effort on redundant fail-highs with zero overhead.

### Key Changes

1. **Singular Negative Extensions (`src/Anak.Search/Minimax/AlphaBetaEngine.cs`)**
   - Added `else if (ttScore >= beta) singularExtension = -1;` inside the existing Singular Extensions block at `depth >= 6`.

---

## Validation

- **Unit Tests:** `dotnet test -c Release` — **420 / 420 passed** (0 failed, 0 skipped; `baseline_snapshots_64.json` regenerated for the updated singular extension tree).
- **8,000-Game Self-Play (`v1.2.12` vs `v1.2.11` at `1+0.01`):** `4025.0 / 8000` (`50.31%`, `2540W / 2490L / 2970D`), **`+2.17 ± 5.64` logistic Elo** (`+2.93 ± 7.61` fastchess nElo, **`77.48%` LOS**, `Ptnml(0-2): [325, 882, 1524, 956, 313]`).
