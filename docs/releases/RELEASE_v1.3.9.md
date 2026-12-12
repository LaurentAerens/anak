# Anak v1.3.9 Release Notes

**Release Date:** 2026-12-12  
**Category:** Move Ordering & History — Prior-Move Malus on Immediate TT Cutoff (Patch Release)  
**Estimated Rating:** **3536 ± 6 Elo** (**`+3.30 ± 5.98` logistic Elo** / **`+5.94 ± 10.77` fastchess nElo** vs `v1.3.8` in 4,000 games at `5+0.05`, **`86.04%` LOS**)

---

## Summary

`v1.3.9` adopts an Obsidian-inspired move-ordering refinement: when a non-PV node immediately fails high via the Transposition Table (`LowerBound`, `ttScore >= beta`), the opponent's previous quiet move walked straight into a known refutation and receives an immediate history malus so sibling nodes stop ordering it first.

### Key Changes

1. **TT Cutoff Prior-Move Malus (`src/Anak.Search/Minimax/AlphaBetaEngine.cs`)**
   - On immediate non-PV TT `LowerBound` cutoffs (`ttScore >= beta`), applies `-HistoryTable.CalculateMalus(depth) >> 1` to `_stack[ply - 1].CurrentMove` in both `HistoryTable` and 1-ply `ContinuationHistory`.

---

## Validation

- **Unit Tests:** `dotnet test -c Release` — **437 / 437 passed** (`0` failed, `0` skipped).
- **Tier 1 Sanity (`3+0.03`, 250 games vs `v1.3.8`):** `125.0 / 250` (`50.00%`, `+62 -62 =126`, `0.00 ± 25.60` Elo, `50.00%` LOS).
- **Tier 2 Blitz Validation (`5+0.05`, 64 MB hash, 1T, 4,000 games vs `v1.3.8`):** `2019.0 / 4000` (`50.48%`, `+901 -863 =2236`, `Ptnml(0-2): [36, 456, 976, 498, 34]`, **`+3.30 ± 5.98` logistic Elo**, **`+5.94 ± 10.77` fastchess nElo**, **`86.04%` LOS**, `LLR: +0.33`).
