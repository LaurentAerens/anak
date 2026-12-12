# Anak v1.3.10 Release Notes

**Release Date:** 2026-12-12  
**Category:** Search & Reductions — High-LMR Intermediate Re-Search Depth (Patch Release)  
**Estimated Rating:** **3538 ± 6 Elo** (**`+1.82 ± 5.69` logistic Elo** / **`+3.45 ± 10.77` fastchess nElo** / **`+4.97 ± 7.62` normalized Elo** vs `v1.3.9` in 4,000 games at `5+0.05`, **`73.49%` LOS**)

---

## Summary

`v1.3.10` adopts a Stormphrax-inspired LMR re-search optimization: when a heavily reduced quiet move (`r >= 5`) fails high in the initial LMR scout search, `reSearchDepth` is stepped down by `1` ply before jumping to full `nextDepth`, weeding out cheap shallow fail-highs without paying full-depth re-search cost.

### Key Changes

1. **High-LMR Re-Search Reduction (`src/Anak.Search/Minimax/AlphaBetaEngine.cs`)**
   - Adjusted `reSearchDepth` calculation to subtract `1` when `r >= 5`: `nextDepth + (doDeeperSearch ? 1 : 0) - (doShallowerSearch ? 1 : 0) - (r >= 5 ? 1 : 0)`.

---

## Validation

- **Unit Tests:** `dotnet test -c Release` — **437 / 437 passed** (`0` failed, `0` skipped).
- **Tier 1 Sanity (`3+0.03`, 250 games vs `v1.3.9`):** `128.0 / 250` (`51.20%`, `+67 -61 =122`, **`+8.34 ± 24.68` logistic Elo**, **`+14.59 ± 43.07` fastchess nElo**, **`74.66%` LOS**).
- **Tier 2 Blitz Validation (`5+0.05`, 64 MB hash, 1T, 4,000 games vs `v1.3.9`):** `2010.5 / 4000` (`50.26%`, `+856 -835 =2309`, `Ptnml(0-2): [22, 460, 1016, 479, 23]`, **`+1.82 ± 5.69` logistic Elo**, **`+3.45 ± 10.77` fastchess nElo**, **`+4.97 ± 7.62` normalized Elo**, **`73.49%` LOS**, `LLR: +0.16`).
