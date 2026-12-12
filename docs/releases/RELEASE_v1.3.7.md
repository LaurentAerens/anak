# Anak v1.3.7 Release Notes

**Release Date:** 2026-12-12  
**Category:** Move Ordering & History — Pawn-Threat + Dual-Table Quiet History (Patch Release)  
**Estimated Rating:** **3532 ± 8 Elo** (**`+0.78 ± 6.09` logistic Elo** / **`+1.38 ± 10.77` fastchess nElo** / **`+1.09 ± 7.61` normalized Elo** vs `v1.3.6` in 4,000 games at `5+0.05`, **`59.93%` LOS**)

---

## Summary

`v1.3.7` upgrades Anak's quiet butterfly history (`HistoryTable`) to a **dual-table pawn-threat-indexed architecture** with zero slider-attack NPS overhead.

### Key Changes

1. **O(1) Enemy Pawn Threat Computation (`src/Anak.Search/Minimax/History/HistoryTable.cs`)**
   - Added `ComputeEnemyPawnThreats(in Board board)` using two bitshifts (`WhitePawnEastAttacks | WhitePawnWestAttacks` / black equivalents) with zero loops or magic bitboard lookups, cached lazily per node in `MovePicker.GetEnemyThreats()`.
2. **Dual-Table Quiet History Blending (`HistoryTable.cs`, `MovePicker.cs`, `AlphaBetaEngine.cs`)**
   - Preserves the dense `[side][from][to]` base butterfly table (`16 KB`) alongside a `[side][fromPawnThreat][toPawnThreat][from][to]` table (`64 KB`), returning `(baseScore + threatScore) >> 1` and updating both tables with gravity damping.
   - Distinguishes escaping pawn attacks (`fromPawnThreat && !toPawnThreat`) from stepping onto pawn-attacked squares without starving rare moves of a dense prior.

---

## Validation

- **Unit Tests:** `dotnet test -c Release` — **437 / 437 passed** (`0` failed, `0` skipped).
- **Tier 1 Sanity (`3+0.03`, 250 games vs `v1.3.6`):** `130.5 / 250` (`52.20%`, `+57 -46 =147`, **`+15.30 ± 26.23` logistic Elo**, **`+25.20 ± 43.07` fastchess nElo**, **`87.42%` LOS**).
- **Tier 2 Blitz Validation (`5+0.05`, 64 MB hash, 1T, 4,000 games vs `v1.3.6`):** `2004.5 / 4000` (`50.11%`, `+878 -869 =2253`, `Ptnml(0-2): [40, 477, 955, 490, 38]`, **`+0.78 ± 6.09` logistic Elo**, **`+1.38 ± 10.77` fastchess nElo**, **`+1.09 ± 7.61` normalized Elo**, **`59.93%` LOS**, `LLR: +0.03`).
