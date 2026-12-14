# Zanak Update Plan (`v1.3.x` → `v1.4.0`)

This plan tracks the next wave of improvements for **Zanak** (ZAP — Zero-branching Accelerated Probe) while preserving its core architecture:
- **Zero alpha-beta / minimax routines** and **zero multi-ply branch trees**.
- **Linear greedy spines** (`ZapProbe.Trace` + stateless O(1) bitboard `ZapPolicy.TryGetQuickMove`).
- **Prioritized crosspoints** (`ZapWorkQueue`) + **asynchronous dual-role Refutation/Promotion squads** (`ZapWorkerPool`) splicing 1-ply sibling checks into `ZapSpineTree`.

> **Baseline Note:** `zanak-v1.3.0` (`+131 Elo` at `1+0.01`, `+35 Elo` at `5+0.05`, `~1439 nElo` vs calibrated Stockfish). `anak v1.2.20` NNUE tested near-flat in Zanak; `v1.2.21` (slightly tuned weights) is now in the tree as well (expected minimal impact on Zanak). Primary goal for `v1.4.0` is closing the **bullet → blitz (`5+0.05` / `10+0.1`) scaling gap** and increasing **NPS throughput**.

> **Status (`zanak-v1.3.11`, Anak NNUE `v1.3.14` tree):** Phase 1 (dead-edge eviction, atomic queue counters, `AllowsMateIn1` pre-check) and items 2.1–2.3 (principal-line pickup, 2-slot killers + quiet history in `ZapWorkerPool`, `HintMove` preservation) have landed (v1.3.9/v1.3.10); `MaxSiblingExploration` is now `2` (SPSA-tuned in v1.3.10). Item 2.4 and Phase 3 remain open. The Zanak NNUE evaluator now uses Anak's Shared-FT Dual-Head `anak.nnue` (arch `0x0005`).

---

## Phase 1: Throughput & Queue Hygiene (`v1.3.1` — Patch)

### 1.1 Evict Dead-Edge Crosspoints Inside `ZapWorkQueue`
- **Files:** `src/Zanak/Search/ZapWorkQueue.cs`, `src/Zanak/Search/ZapSpineTree.cs`
- **Problem:** Dead subspine edges (`!cp.TreeEdge.Live`) are currently skipped only in `ZapWorkerPool.ProcessBatch` *after* dequeueing, wasting lock acquisitions and charging `_spinePickCount[r]` (diversity penalty) against live roots.
- **Change:**
  - Make `ZapSpineTree.Edge.Live` a `volatile bool` for safe cross-lock visibility.
  - In `ZapWorkQueue.FindBestFromHeaps`, evict unpicked entries where `!item.HasBoard && item.TreeEdge is { Live: false }` cleanly (`item.Picked = true`, `_unpicked--`, `EvictedStaleCount++`, pop heap) without incrementing `_spinePickCount` or `DequeuedCount`.
  - **Transposition safety:** In `ZapWorkQueue.Enqueue`, if an existing entry has `!existing.HasBoard && existing.TreeEdge is { Live: false }` and an incoming entry is live (`crosspoint.HasBoard || crosspoint.TreeEdge is { Live: true }`), re-attach the live board/edge and reopen if `!existing.InFlight`.

### 1.2 Eliminate Per-Step Locking & Redundant TT Probes
- **Files:** `src/Zanak/Search/ZapWorkQueue.cs`, `src/Zanak/Search/ZapProbe.cs`
- **Changes:**
  - Track `_entries.Count` via an atomic counter (`Volatile.Read`) for `AtCapacity` and `AtOffLineSoftCap`, and batch `EnqueueSubspine` under a single lock acquisition instead of locking on every step.
  - Remove the redundant `tt.TryGet` before `tt.Store` in `ZapProbe.Trace` — `ZapTranspositionTable.Store` already protects same-search `Flags >= 2` entries internally.

### 1.3 Fast-Path `AllowsMateIn1` in `ZapRootFilter`
- **Files:** `src/Zanak/Search/ZapRootFilter.cs`, `src/Zanak/Search/ZapPolicy.cs`
- **Problem:** `ZapRootFilter.Filter` runs on every root and every new crosspoint batch, calling `ZapPolicy.AllowsMateIn1` on every non-check move even when the enemy has no plausible mate-in-1 geometry.
- **Change:** Guard `AllowsMateIn1` behind a cheap O(1) bitboard pre-check (e.g., `nullAllowsMate`, enemy queen/rook/minor/pawn proximity to our king ring, or moved piece vacating/exposing king-ring squares) while preserving 100% identical mate-in-1 detection.

---

## Phase 2: Blitz & Deep-Horizon Scaling (`v1.4.0` — Core ZAP Search)

### 2.1 Dynamic Principal-Line Priority (Fix Stale `SpineGap`)
- **Files:** `src/Zanak/Search/ZapSpineTree.cs`, `src/Zanak/Search/ZapWorkQueue.cs`
- **Problem:** `SpineGap` is frozen when a subspine is enqueued. When later backups promote an off-line subspine to the principal line (or refute the old one), queue priorities stay stale.
- **Change:** Maintain a lightweight `OnPrincipalLine` / live gap signal on `ZapSpineTree.Edge` updated during `BackUp`, and factor it into `FindBestFromHeaps` so workers converge on the *current* principal line in longer searches.

### 2.2 Sibling Ordering Upgrade in `ProcessBatch`
- **Files:** `src/Zanak/Search/ZapWorkerPool.cs`
- **Problem:** `ProcessBatch` only traces `MaxSiblingExploration = 2` siblings per batch (was 4 when this plan was written) and breaks early on leader refutations (`work.BestScore < secondBestScore - 30`), but quiet sibling ordering only uses a 1-slot `_killerMoves[ply]` + static centrality.
- **Change (100% ZAP-native, does not touch `ZapPolicy`):**
  - Upgrade `_killerMoves` to **2 slots per ply**.
  - Add a zero-allocation per-search **quiet history table** (`int[2, 64, 64]`, cleared in `ResetDiagnostics`) rewarding quiet siblings that beat `work.BestScore` by `remainingHorizon * remainingHorizon` (and mildly penalizing earlier quiet siblings in the same batch that failed to improve).

### 2.3 Preserve Best Sibling Hint on Horizon Revision
- **Files:** `src/Zanak/Search/ZapWorkQueue.cs`, `src/Zanak/Search/ZapWorkerPool.cs`
- **Change:** When an existing crosspoint is reopened with a longer `RemainingHorizon`, preserve `existing.Work.BestMove` as an immediate top-priority sibling ordering hint instead of discarding all prior work.

### 2.4 Same-Square Recapture Extension in Probe Quiescence
- **Files:** `src/Zanak/Search/ZapProbe.cs`
- **Change:** Allow 1–2 extra quiescence plies beyond `QuiescenceMaxPlies = 2` *only* for `TryGetLvaRecapture` on `lastMove.To`, so 3–4 ply capture chains resolve cleanly without triggering false shock crosspoints.

---

## Phase 3: Policy Calibration & Retuning (`v1.4.x`)

### 3.1 Offline Policy Error Mining
- **Tools/Files:** `tools/zanak_policy/`, `src/Zanak/Search/ZapPolicy.cs`
- **Change:** Annotate a corpus of Zanak's middlegame/endgame spine positions using **Anak** (3326+ Elo; Stockfish also optional), rank the highest-repair-cost `ZapPolicy` deviations, and add 1–2 targeted O(1) bitboard rules.

### 3.2 Multi-TC SPSA Retune
- **Tools/Files:** `tools/tuning/spsa.py`, `src/Zanak/Search/ZapParams.cs`, `src/Zanak/Time/TimeParams.cs`
- **Change:** Run multi-TC (`1+0.01,3+0.03`) SPSA tuning via `python tools/tuning/spsa.py --engine zanak --batch zanak_search` (also `zanak_curve`, `zanak_pickup`, `zanak_time`) once Phase 1–2 land to rebalance deepening vs sibling batches.

---

## Validation Protocol (per `AGENTS.md`)
- **Phase 1 (Category A — Speed/Hygiene):** `dotnet test -c Release`, `pytest`, NPS/node check, and Tier 1 (`3+0.03`, 250 games) sanity gate.
- **Phase 2 & 3 (Category B — Search/Scaling):** Tier 1 (`3+0.03`, 250 games) → Tier 2 blitz SPRT `[0.0, 2.0]` at `5+0.05` → Tier 3 LTC (`20+0.2` / `30+0.3` or `nodes 100000`).
