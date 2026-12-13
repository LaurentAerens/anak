# Anak v1.3.11 Release Notes

**Release Date:** 2026-12-13  
**Category:** Search & Pruning — Depth-Scaled LMP up to Depth 8 (Patch Release)  
**Estimated Rating:** **3541 ± 6 Elo** (**`+3.13 ± 5.98` logistic Elo** / **`+5.63 ± 10.77` fastchess nElo** vs `v1.3.10` in 4,000 games at `5+0.05`, **`84.73%` LOS**)

---

## Summary

`v1.3.11` extends Late Move Pruning (LMP) from `depth <= 4` up to `depth <= 8` using Anak's existing quadratic `lmpThreshold = LmpBase + (improving ? LmpMultiplier : 1) * depth * depth` formula, pruning late non-checking quiet moves in wide middlegame and endgame trees.

### Key Changes

1. **Depth-Scaled LMP (`src/Anak.Search/Minimax/AlphaBetaEngine.cs`)**
   - Raised the quiet-move LMP depth cap from `depth <= 4` to `depth <= 8`.

---

## Validation

- **Unit Tests:** `dotnet test -c Release` — **437 / 437 passed** (`0` failed, `0` skipped).
- **Tier 1 Sanity (`3+0.03`, 250 games vs `v1.3.10`):** `130.0 / 250` (`52.00%`, `+62 -52 =136`, **`+13.90 ± 23.38` logistic Elo**, **`+25.68 ± 43.07` fastchess nElo**, **`87.88%` LOS**).
- **Tier 2 Blitz Validation (`5+0.05`, 64 MB hash, 1T, 4,000 games vs `v1.3.10`):** `2018.0 / 4000` (`50.45%`, `+913 -877 =2210`, `Ptnml(0-2): [37, 450, 991, 484, 38]`, **`+3.13 ± 5.98` logistic Elo**, **`+5.63 ± 10.77` fastchess nElo**, **`84.73%` LOS**, `LLR: +0.31`).
