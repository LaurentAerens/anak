# Anak v1.3.15 Release Notes

**Release Date:** 2026-12-13  
**Category:** Endgame & Search — Cuckoo Hashing Upcoming Repetition Detection (Patch Release)  
**Estimated Rating:** **3546 ± 6 Elo** (**`+1.65 ± 6.01` logistic Elo** / **`+2.96 ± 10.77` fastchess nElo** vs `v1.3.14` in 4,000 games at `5+0.05`, **`70.49%` LOS**)

---

## Summary

`v1.3.15` implements Marcel van Kervinck's **Cuckoo Hashing Upcoming Repetition Detection** (`CuckooRepetition`), proving 1-move repetition draws 1 ply earlier in O(ply) when `alpha < 0` and `HalfmoveClock >= 3`.

### Key Changes

1. **Cuckoo Hash Table (`src/Anak.Core/Board/CuckooRepetition.cs`)**
   - Precomputes an 8,192-entry double-hashed cuckoo table containing all 3,668 reversible 1-move Zobrist XOR deltas.
2. **Board & Search Integration (`src/Anak.Core/Board/Board.cs`, `src/Anak.Search/Minimax/AlphaBetaEngine.cs`)**
   - Added `Board.HasUpcomingRepetition(int searchPly)` checking for clear-path legal 1-move repetitions back to `searchRoot`.
   - When `alpha < 0 && board.HalfmoveClock >= 3 && board.HasUpcomingRepetition(ply)`, raises `alpha = 0` and returns `0` immediately on beta cutoff (`alpha >= beta`).

---

## Validation

- **Unit Tests:** `dotnet test -c Release` — **437 / 437 passed** (`0` failed, `0` skipped).
- **Tier 1 Sanity (`3+0.03`, 250 games vs `v1.3.14`):** `129.5 / 250` (`51.80%`, `+60 -51 =139`, **`+12.51 ± 24.49` logistic Elo**, **`+22.06 ± 43.07` fastchess nElo**, **`84.23%` LOS**).
- **Tier 2 Blitz Validation (`5+0.05`, 64 MB hash, 1T, 4,000 games vs `v1.3.14`):** `2009.5 / 4000` (`50.24%`, `+854 -835 =2311`, `Ptnml(0-2): [28, 495, 941, 502, 34]`, **`+1.65 ± 6.01` logistic Elo**, **`+2.96 ± 10.77` fastchess nElo**, **`70.49%` LOS**, `LLR: +0.13`).
