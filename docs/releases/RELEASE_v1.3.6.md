# Anak v1.3.6 Release Notes

**Release Date:** 2026-12-12  
**Category:** Search & Pruning — Endgame Openness LMR/NMP Fix (Patch Release)  
**Estimated Rating:** **3531 ± 7 Elo** (**`+2.08 ± 5.11` logistic Elo** / **`+4.40 ± 10.77` fastchess nElo** vs `v1.3.5` in 4,000 games at `5+0.05`, **`78.82%` LOS**)

---

## Summary

`v1.3.6` fixes an endgame search-depth bottleneck identified by the Weakness Finder DuckDB analytics: `AdjustLmr` and `GetNmpReduction` previously subtracted `-1` ply whenever `openness >= 0.55f`. Because pawn trading in endgames naturally pushes `openness` above `0.55f` (often `0.70–1.00`), every open endgame was penalized by `-1` ply in both LMR and NMP, contributing to a `-4.9` to `-7.5` ply depth deficit against top opponents.

### Key Changes

1. **Endgame Openness Clamping (`src/Anak.Search/Minimax/AlphaBetaEngine.cs`)**
   - Clamped `effectiveOpenness` to `0.50f` when `BitOperations.PopCount(board.Occupied) <= 16` at the root LMR, NMP, and main-search LMR sites.
   - Closed endgames (`openness < 0.40f`) retain their `+1` reduction bonus, and open middlegames (`> 16` pieces, `openness >= 0.55f`) retain their `-1` tactical relief, while open endgames (`<= 16` pieces) no longer lose search depth.

---

## Validation

- **Unit Tests:** `dotnet test -c Release` — **437 / 437 passed** (`0` failed, `0` skipped).
- **Tier 1 Sanity (`3+0.03`, 250 games vs `v1.3.5`):** `126.0 / 250` (`50.40%`, `+53 -51 =146`, `+2.78 ± 22.82` logistic Elo, `+5.25 ± 43.07` fastchess nElo, `59.45%` LOS).
- **Tier 2 Blitz Validation (`5+0.05`, 64 MB hash, 1T, 4,000 games vs `v1.3.5`):** `2012.0 / 4000` (`50.30%`, `+927 -903 =2170`, `Ptnml(0-2): [20, 358, 1220, 382, 20]`, **`+2.08 ± 5.11` logistic Elo**, **`+4.40 ± 10.77` fastchess nElo**, **`78.82%` LOS**, `LLR: +0.29`).
