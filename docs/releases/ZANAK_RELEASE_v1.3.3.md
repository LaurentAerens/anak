# Zanak `v1.3.3` — NPS, Cache & TT Throughput Overhaul

`zanak-v1.3.3` is a zero-regression patch release for **Zanak** (ZAP — Zero-branching Accelerated Probe) delivering **+12.1% 1T NPS** (`280,911` &rarr; `314,862` NPS) and **+4.8% 4T NPS** (`540,677` &rarr; `566,620` NPS) through shared post-move boards, capture SEE caching, O(1) spine-tree node caching, cache-line padding, and `Math.BigMul` TT indexing.

---

## Highlights in `v1.3.3`

* **Shared Post-Move Board & Magic Bitboard Reuse (`ZapPolicy`):**
  * Refactored `IsLvaCandidateValid` and `TryGetCheckEvasion` to execute `Board.CopyShallow` + `MakeMove` once per candidate via `*After` helpers (`IsDestinationSafeAfter`, `HasNonLosingDestinationAfter`, `IntroducesHigherPieceLossAfter`, `AllowsMateIn1After`), keeping `IsLvaCandidateValid` at `AggressiveOptimization` to prevent `TryGetQuickMove` stack-frame bloat.
  * Reused Bishop/Rook `MagicBitboards` masks for Queens in `TryGetLvaCaptureWithMode`.
  * Moved `CenterScoreTable` into `ZapTables` with bounds-check-free `Unsafe.Add` lookup (`ZapTables.GetCenterScore`).
* **Capture SEE & `BestCaptureGain` Forwarding (`ZapRootFilter`, `ZapSearch`, `ZapWorkerPool`, `ZapCrosspoint`, `ZapWorkQueue`):**
  * Added `captureSeeOut` in `ZapRootFilter.Filter` so capture SEE values are reused inside `Filter` and during move ordering in `ZapSearch` and `ZapWorkerPool`.
  * Carried `prevBestCaptureGain` forward across steps in `EnqueueTrajectory` and `EnqueueSubspine`, cutting `BestCaptureGain` calls in half.
  * Replaced remaining 8.3 KB `Board` struct copies in `ZapWorkQueue` and `ZapSearch` with `Board.CopyShallow`.
* **O(1) Tree Cache, Cache-Line Padding & `Math.BigMul` TT (`ZapSpineTree`, `ZapWorkerPool`, `ZapTranspositionTable`):**
  * Cached `FirstExpanded` (`HasCachedFirst`, `CachedFirstNode`, `CachedFirstAt`) on `ZapSpineTree.Edge` and pooled `_scratchAdded`, `_scratchChanged`, and `_scratchPending` under `_lock`.
  * Shrunk `ZapWorkerPool._quietHistory` from `int[2, 64, 64]` (32 KB) to `short[2 * 64 * 64]` (16 KB), batched `_siblingsTraced` updates per batch, and isolated `Interlocked` counters into 64-byte `PaddedInt` / `PaddedLong` structs.
  * Switched `ZapTranspositionTable` cluster indexing and `Prefetch` to `Math.BigMul(key, _clusterCount, out _)` for 100% RAM utilization on any `Hash` MB size.

---

## Verification & Benchmarks (`Hash=64`, `openings.epd`, `concurrency 8`)

* **Unit Tests:** `dotnet test -c Release` — **431 / 431 passed** (`0` failed, `0` skipped).
* **Python Tests:** `pytest -q` — **20 / 20 passed**.
* **NPS (`go movetime 1000`, `startpos`):**
  * `Threads=1`: `280,911` (`zanak-v1.3.2`) &rarr; **`314,862` NPS** (**+12.1%**)
  * `Threads=4`: `540,677` (`zanak-v1.3.2`) &rarr; **`566,620` NPS** (**+4.8%**)
* **500-Game Match vs `zanak-v1.3.2` (`1+0.01`, `Threads=1`):**
  * **Score:** `251.5 / 500` (**`50.30%`**, `229W - 226L - 45D`, `Ptnml(0-2): [57, 15, 100, 24, 54]`)
  * **Elo:** **`+2.08 ± 30.01`** logistic Elo (**`+2.12 ± 30.45`** nElo, **`55.43%` LOS**, `0` crashes)
