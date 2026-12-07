# Anak v1.3.1 — Cut-Node Tracking & Extra Cut-Node LMR

**Release Date:** 2026-12-07  
**Tag:** `v1.3.1`  
**Previous Version:** `v1.3.0` (CCRL-Anchored 3449 &plusmn; 17 Elo)  
**Estimated Elo:** **3454 &plusmn; 6 Elo** (`+4.95 ± 6.31` logistic Elo / `+8.46 ± 10.77` fastchess nElo over `v1.3.0` at `5+0.05`, `93.81%` LOS)

---

## Summary
First isolated search patch on the `v1.3.x` blitz-driven improvement track (following the 4,200-game `10+0.1` Blitz Weakness-Finder audit). Adds `cutNode` state tracking across `SearchRoot` and `AlphaBeta` and applies an extra `+1` ply Late Move Reduction (LMR) to quiet moves searched at expected cut-nodes.

---

## Technical Changes
- **`src/Anak.Search/Minimax/AlphaBetaEngine.cs`:**
  - Added `bool cutNode` parameter to `AlphaBeta(...)` and propagated node polarity through `SearchRoot`, PVS probes/re-searches, Null Move Pruning (`!cutNode`), ProbCut (`!cutNode`), and Singular Extensions (`cutNode`).
  - Applied `if (cutNode) r++;` to quiet moves in LMR (`depth >= 3`, `movesSearched > (isPv ? 2 : 1)`, `!inCheck`).
- **`tests/Anak.Tests/Search/baseline_snapshots_64.json`:**
  - Updated depth-6 search snapshot baseline for `v1.3.1`.

---

## Validation (`5+0.05` Blitz STC vs `v1.3.0`, 1T, `64 MB` Hash)
- **Games:** `4,000` (`2,000` opening pairs)
- **Score:** `2028.5 / 4000` (**`50.71%`**)
- **W / L / D:** `963 / 906 / 2131` (`Draw Rate: 53.3%`)
- **Pentanomial (1000 pairs):** `[LL: 17, LD: 254, DD/WL: 463, WD: 243, WW: 23]`
- **Elo:** **`+4.95 ± 6.31` logistic Elo** (`+8.46 ± 10.77` fastchess nElo, **`93.81%` LOS**)
- **Unit Tests:** `dotnet test -c Release` — **420 / 420 passed**.
