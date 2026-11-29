# Anak v1.2.9 Release Notes

**Release Date:** 2026-11-29  
**Category:** Search Correctness / Time Safety / UCI Compliance (Patch Release)  
**Estimated Rating:** **3272 ± 5 Elo** (1T)

---

## Summary

`v1.2.9` fixes four P0 correctness and time-safety issues uncovered by the 189,709-game real-engine Weakness Finder campaign: periodic clock polling inside `QuiescenceSearch`, a minimum-depth guard on time-crunch early exits, root aspiration fail-high PV/`bestmove` synchronization, and Syzygy tablebase TT ply normalization.

### Key Changes

1. **Periodic Hard-Time Polling in `QuiescenceSearch` (`src/Anak.Search/Minimax/QuiescenceSearch.cs`)**
   - Polls `_engine.IsTimeUp()` on `_engine.TimeManager.CheckMask` inside `QuiescenceSearch.Search(...)` so deep capture/check QS explosions cannot overrun the clock under low-time or CPU-contention conditions.

2. **Minimum-Depth Guard on Time-Crunch Early Cutoff (`src/Anak.Search/Minimax/AlphaBetaEngine.cs`)**
   - Prevents iterative deepening from exiting early at `currentDepth <= 4` while at least 30% of the hard time budget remains, preventing shallow depth-3 mate walks in low-time positions.

3. **Root Aspiration Fail-High PV / `bestmove` Sync (`src/Anak.Search/Minimax/AlphaBetaEngine.cs`)**
   - Tracks `failHighBestMove` only at full `currentDepth` and emits a synchronized UCI `info ... pv` update if search stops during a fail-high re-search, eliminating `1,034` fastchess PV/bestmove mismatch warnings (`1,034 → 0` across 8,000 games).

4. **Syzygy Tablebase TT Ply Normalization (`src/Anak.Search/Transposition/TTEntry.cs`)**
   - Added `TTEntry.TbBound = 19000` and extended `ScoreToTt` / `ScoreFromTt` to normalize `±(20000 - ply)` Syzygy tablebase scores across plies just like mate scores.

---

## Validation

- **Unit Tests:** `dotnet test -c Release` — **420 / 420 passed** (0 failed, 0 skipped; added `TTEntry_ScoreToTtAndFromTt_NormalizesSyzygyTablebaseScoresAcrossPlies`).
- **8,000-Game Self-Play (`v1.2.9` vs `v1.2.8` at `1+0.01`):** `4004.5 / 8000` (`50.06%`, `2606W / 2597L / 2797D`), **`+0.39 ± 5.80` logistic Elo** (`+1.94 ± 5.38` normalized Elo, `55.25%` LOS, `Ptnml(0-2): [342, 912, 1521, 845, 380]`).
- **Protocol & Time Hygiene (8,000 games):** `0` PV/bestmove warnings (vs. `1,034` in `v1.2.8`), `0` time forfeits.
