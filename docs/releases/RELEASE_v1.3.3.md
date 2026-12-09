# Anak v1.3.3 Release Notes

**Release Date:** 2026-12-09  
**Category:** Pure-NPS Engine Optimization Overhaul (Patch Release)  
**Estimated Rating:** **3476 ± 7 Elo** (**`+22.14 ± 6.42` logistic Elo** / **`+44.04 ± 12.73` fastchess nElo** vs `v1.3.1` in 2,862 games at `5+0.05`, **`100.00%` LOS**, SPRT `[0.00, 3.00]` H1 accepted)

---

## Summary

`v1.3.3` delivers a comprehensive, 100% search-tree-identical C# / SIMD / CPU / memory optimization pass across `Anak.Core`, `Anak.Data`, `Anak.Search`, and `Anak.Protocol` — increasing single-threaded `bench 14` throughput by **+27.4% NPS** (`1,404,268` → `1,788,424 nps` on the exact same `1,555,929` nodes), translating to **+22.14 Elo** in timed blitz play (`5+0.05`).

### Key Changes

1. **NNUE & Syzygy (`Anak.Data`)**
   - Added `[module: SkipLocalsInit]` to `Anak.Data` (and cleared `stackalloc int[6]` counters in `SyzygyTable.FromName`/`Recalc`).
   - **Fused Single-Pass Register-Blocked Finny Diff + Dual Store (`NnueFinnyTable.cs`):** Replaced multi-pass per-piece `AddFeature16`/`SubFeature16` + `Buffer.MemoryCopy` with a single 8-register tiled SIMD pass writing both `cachedAcc` and `dstAcc`.
   - **Interleaved Accumulator Stack (`MultiTierNnueEvaluator.cs`):** Merged separate `_stackWhite`/`_stackBlack` allocations into a single `[ply][2][dim]` 64-byte-aligned buffer (eliminating 4K/64K cache-set aliasing), removed per-node `volatile` `_parent` reads during search, and made `ScaleByHalfmoveClock` branchless.
   - **SIMD Inference & Accumulator (`NnueInference.cs`, `NnueAccumulator.cs`, `NnueWeights.cs`):** Added AVX-VNNI (`vpdpwssd`) path, split-stream 4× unrolling in `DotPairwiseDualV2`, int32 epilogue pre-summing before `long` widen, `nuint` indexing, balanced dependency trees in `SubSubAdd*`, pinned output biases, and cached `IsV2Pairwise`.

2. **Search Loop, MovePicker, TT & History (`Anak.Search`)**
   - **Stack Frame & Hot-Loop Cleanup (`AlphaBetaEngine.cs`, `SearchStack.cs`, `QuiescenceSearch.cs`):** Extracted ProbCut into `[NoInlining]` `TryProbCut` (-516B/ply), shrank `SearchStack` from 24B to 16B (4 plies per cache line), shrank QS `candidateScores` to `ScoreBuffer128` (-512B/ply), hoisted move-loop invariants, added Syzygy TB-first guard, passed `knownInCheck` to singular search, and specialized `AlphaBeta<TNode>` (`PvNode` vs `NonPvNode`).
   - **Tie-Preserving Swap-to-Front Selection Sort (`MovePicker.cs`, `QuiescenceSearch.cs`):** Packed `(score << 8) | (255 - slot)` for exact tie-preserving partial selection sort with unchecked `InlineArray` access, hoisted history null checks, and fixed double time-check + delegate overhead in `QuiescenceSearch`.
   - **Transposition Table & History (`TranspositionTable.cs`, `TTEntry.cs`, `History/*.cs`):** Native 64-bit volatile loads/stores on x86-64 in `TTRawSlot`, skip unchanged `UpdateSlot` writes, single-branch `ScoreToTt`/`ScoreFromTt`, constant-divisor fast path in `CorrectionHistory.Update` (eliminating 4× hardware `idiv`), `HistoryTable` index aligned with `Move.RawValue & 0xFFF`, `CaptureHistory` direct indexing, and `ContinuationHistory` branchless zero-slice pointers.

3. **Core & Build (`Anak.Core`, `Anak.Protocol`)**
   - **Pinned Raw Pointers & Branchless Tables (`Bitboard.cs`, `MagicBitboards.cs`, `Zobrist.cs`):** Pinned hot lookup tables via `GC.AllocateArray(..., pinned: true)` with raw pointers and added a unified branchless 128-entry `PawnAttacks` table.
   - **Board, MoveGen & SEE (`Board.cs`, `MoveGenerator.cs`, `Move.cs`, `MoveList.cs`, `SEE.cs`):** Register-cached `ZobristKey` + branchless non-pawn keys & unchecked `_history`/`CastlingMask` in `MakeMove`/`MakeNullMove`, unchecked `IsRepetition`, `blsr` `HasInsufficientMaterial`, zero-magic slider checks & ray pre-filters in `IsLegal`, bounds-check-free `Bitboard.Get*Attacks` + king/pawn capture filters + X-ray pinner skip in `MoveGenerator`, X-ray `~attackers` filter + fast/slow split in `SEE`, and single bit-test `Move.IsQuiet`/`IsTactical`/`IsCastling`/`IsEnPassant`.
   - **NativeAOT ISA Profiles:** Defaulted local AOT builds to `<IlcInstructionSet>native</IlcInstructionSet>` and added `apple-m1` / `base,lse,crc` to ARM64 publish profiles.

---

## Validation

- **Unit Tests:** `dotnet test -c Release` — **436 / 436 passed** (`0` failed, `0` skipped).
- **Search Equivalence:** Exact `1,555,929 / 1,555,929` nodes on `bench 14` with **+27.4% NPS** (`1,404,268` → `1,788,424 nps`).
- **Blitz SPRT (`5+0.05`, 64 MB hash, 1T vs `v1.3.1`):** **H1 Accepted** (`LLR: +2.96`, `2,862` games, `1522.0 / 2862 = 53.18%`, `+752 -570 =1540`, `Ptnml(0-2): [14, 208, 821, 356, 31]`, **`+22.14 ± 6.42` logistic Elo**, **`+44.04 ± 12.73` nElo**, **`100.00%` LOS**).
