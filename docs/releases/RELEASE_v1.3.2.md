# Anak v1.3.2 Release Notes

**Release Date:** 2026-12-09  
**Category:** Throughput & Search-Equivalent NPS Optimization (Patch Release)  
**Estimated Rating:** **3454 ± 6 Elo** (1T — same Elo as `v1.3.1`, 100% search-equivalent)

---

## Summary

`v1.3.2` adds zero-regression NPS and cache optimizations in `Anak.Core` / `Anak.Search` (validated at **+8.0% NPS** with 100% identical search node counts on `v1.3.0`) and ports those primitives plus Phase 1 TT, NNUE, and queue optimizations into `Zanak`.

### Key Changes

1. **Early-Exit Legal Move Check (`MoveGenerator.HasAnyLegalMove`, `AlphaBetaEngine.cs`)**
   - Added `MoveGenerator.HasAnyLegalMove(in Board)` in `Anak.Core` (sharing `IsEnPassantLegal`), returning immediately on the first legal move found instead of generating the full legal move list.
   - Replaced `board.GenerateLegalMoves().Count > 0` on 50-move draw checks and `MoveGenerator.GenerateLegalMoves` + `replies.Count == 0` in `TryFilterRootSyzygyDraws`.

2. **Shallow Board Copy (`Board.CopyShallow`, `AlphaBetaEngine.cs`)**
   - Added `Board.CopyShallow(in Board src, out Board dst)` in `Anak.Core` to copy only the hot header fields plus the active `GamePly` entries of the 8 KB `RepetitionTable` buffer.
   - Used in `AlphaBetaEngine.TryFilterRootSyzygyDraws` and across `Zanak` (`ZapPolicy`, `ZapRootFilter`, `ZapCrosspoint`, `ZapWorkQueue`, `ZapWorkerPool`).

3. **Zanak Phase 1 Port & TT/NNUE Optimizations (`src/Zanak`)**
   - Ported `MoveGenerator.HasAnyLegalMove` and `Board.CopyShallow` into `ZapPolicy`, `ZapRootFilter`, `ZapCrosspoint`, `ZapWorkQueue`, and `ZapWorkerPool`.
   - Packed `ZapTTEntry` from 32 bytes to **16 bytes** (4 entries per 64-byte `ZapTTCluster`, doubling TT capacity) and added `ZapTranspositionTable.Prefetch` (`Sse.Prefetch0`) in `ZapProbe.Trace`.
   - Eliminated duplicate per-sibling NNUE `parentEval` / `childEval` evaluations in `ZapWorkerPool.TraceContinuation` and `ZapProbe.Trace`, and switched `ZapWorkQueue.ComputeResponsibility` to `stackalloc` `Span<int>`.

---

## Validation

- **Unit Tests:** `dotnet test -c Release` — **431 / 431 passed** (`0` failed, `0` skipped; includes 11 new `HasAnyLegalMove` & `CopyShallow` unit tests in `MoveGenTests.cs`).
- **Python Tests:** `pytest -q` — **20 / 20 passed**.
- **Search Equivalence:** `MoveGenerator.HasAnyLegalMove` and `Board.CopyShallow` preserve 100% identical search trees (`684,650 / 684,650` nodes on `v1.3.0` `bench 12 1 64` with `+8.0%` NPS).
