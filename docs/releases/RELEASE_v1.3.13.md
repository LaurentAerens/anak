# Anak v1.3.13 Release Notes

**Release Date:** 2026-12-13  
**Category:** Search & Reductions — Hindsight Reductions & Extensions (Patch Release)  
**Estimated Rating:** **3543 ± 6 Elo** (**`+1.22 ± 6.03` logistic Elo** / **`+2.17 ± 10.77` fastchess nElo** vs `v1.3.12` in 4,000 games at `5+0.05`, **`65.37%` LOS**)

---

## Summary

`v1.3.13` adds Stockfish-style **Hindsight Reductions & Extensions** based on the parent-child static evaluation jump across LMR-reduced moves.

### Key Changes

1. **Hindsight Depth Adjustment (`src/Anak.Search/Minimax/SearchStack.cs`, `src/Anak.Search/Minimax/AlphaBetaEngine.cs`)**
   - Recorded `LmrReduction` on `SearchStack` for the LMR scout call (`AlphaBeta<NonPvNode>`).
   - At non-check child nodes where neither parent nor child is in check and both have valid `StaticEval`, computes `evalSum = staticEval + _stack[ply - 1].StaticEval`:
     - **Hindsight Extension (`depth++`):** when `parent.LmrReduction >= 3` and `evalSum <= -50` (the reduced move significantly improved the parent's position statically).
     - **Hindsight Reduction (`depth--`):** when `parent.LmrReduction >= 2`, `depth >= 2`, and `evalSum >= 120` (the reduced move worsened the parent's static eval).

---

## Validation

- **Unit Tests:** `dotnet test -c Release` — **437 / 437 passed** (`0` failed, `0` skipped).
- **Tier 1 Sanity (`3+0.03`, 250 games vs `v1.3.12`):** `125.5 / 250` (`50.20%`, `+54 -53 =143`, **`+1.39 ± 23.94` logistic Elo**, **`+2.50 ± 43.07` fastchess nElo**, **`54.54%` LOS**).
- **Tier 2 Blitz Validation (`5+0.05`, 64 MB hash, 1T, 4,000 games vs `v1.3.12`):** `2007.0 / 4000` (`50.18%`, `+874 -860 =2266`, `Ptnml(0-2): [37, 471, 971, 483, 38]`, **`+1.22 ± 6.03` logistic Elo**, **`+2.17 ± 10.77` fastchess nElo**, **`65.37%` LOS**, `LLR: +0.08`).
