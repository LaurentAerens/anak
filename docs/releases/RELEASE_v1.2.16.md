# Anak v1.2.16 Release Notes

**Release Date:** 2026-11-30  
**Category:** Search / Transposition Table & IIR (Patch Release)  
**Estimated Rating:** **3298 ± 5 Elo** (1T)

---

## Summary

`v1.2.16` fixes a major Transposition Table move-pollution bug on fail-low (`UpperBound`) nodes in `AlphaBetaEngine`. Previously, because fail-soft negamax sets `bestMove` to whichever move had the highest fail-low score, storing `bestMove` on `UpperBound` nodes overwrote existing valid TT moves and prevented Internal Iterative Reductions (IIR) from firing on re-visited ALL-nodes. Passing `Move.Null` on `UpperBound` preserves any previously known TT move via `TranspositionTable.UpdateSlot` while leaving new fail-low entries move-less so IIR and `MovePicker` operate cleanly.

### Key Changes

1. **Store `Move.Null` on TT `UpperBound` (`src/Anak.Search/Minimax/AlphaBetaEngine.cs`)**
   - Changed `Move storeMove = !bestMove.IsNull ? bestMove : ttMove;` to `Move storeMove = (flag == TTFlags.Exact) ? bestMove : Move.Null;`.

---

## Validation

- **Unit Tests:** `dotnet test -c Release` — **420 / 420 passed** (0 failed, 0 skipped; `baseline_snapshots_64.json` regenerated for the updated TT/IIR tree).
- **SPRT `[0.00, 3.00]` Self-Play (`v1.2.16` vs `v1.2.15` at `1+0.01`):** **H1 ACCEPTED** in 7,818 games — `4047.5 / 7818` (`51.77%`, `2507W / 2230L / 3081D`), **`+12.32 ± 5.68` logistic Elo** (**`+16.71 ± 7.70` fastchess nElo**, **`100.00%` LOS**, `LLR: +2.95`, `Ptnml(0-2): [265, 861, 1453, 992, 338]`, `0` timeouts).
