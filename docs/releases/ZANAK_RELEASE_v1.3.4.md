# Zanak `v1.3.4` — Per-Thread Reusable Board & In-Place Make/Unmake

`zanak-v1.3.4` eliminates per-node, per-sibling, and per-step `Board` struct copies across **Zanak** (ZAP — Zero-branching Accelerated Probe) by giving each worker thread a single reusable `Board` mutated in-place via `MakeMove` / `UnmakeMove` and `MakeNullMove` / `UnmakeNullMove`. This delivers **+49.2% 1T NPS**, **+63.4% 4T NPS**, and **+96.94 ± 42.37 Elo** (`100.00%` LOS) over `zanak-v1.3.3`.

---

## Highlights in `v1.3.4`

* **One Reusable `Board` per Worker Thread (`ZapWorkerPool`, `ZapSearch`):**
  * Each worker thread in `ZapWorkerPool.WorkerLoop` allocates a single `Board workerBoard` (`Unsafe.SkipInit`) and passes it by `ref` into `ProcessCrosspoint` / `ProcessBatch`.
  * `TraceContinuation` mutates `ref Board` in place and unwinds all traced trajectory steps and the initial move via `UnmakeMove`, eliminating the per-sibling `Board` copy.
  * `CreditEarlierDecisions` reuses `ref board` after subspine enqueueing; `ZapSearch` reuses a single `callerBoard` across caller-thread `ProcessCrosspoint` calls and eliminates full 8.4 KB `Board` struct copies.
* **Zero-Copy In-Place `ZapPolicy` & `ZapRootFilter` (`ZapPolicy`, `ZapProbe`, `ZapRootFilter`):**
  * Added `*InPlace(ref Board ...)` hot paths (`TryGetQuickMoveInPlace`, `AllowsMateIn1InPlace`, `TryGetImmediateMateIn1InPlace`, `TryGetWinningCaptureInPlace`, `ZapRootFilter.FilterInPlace`) using `MakeMove`/`UnmakeMove` and `MakeNullMove`/`UnmakeNullMove`.
  * Eliminated all 16 per-node/per-candidate `Board` copies in `ZapPolicy` (including 5 full 8.4 KB struct copies) and both `Board` copies in `ZapRootFilter`, while preserving all public `in Board` overloads.
* **Zero-Copy Subspine Enqueueing & Shallow Rebuilds (`ZapWorkQueue`, `ZapCrosspoint`, `ZapSpineTree`):**
  * Added `ZapWorkQueue.EnqueueSubspineInPlace(ref Board ...)` to walk subspines in place and unwind via `UnmakeMove`, removing the per-step `Board nextBoard = default;` 8.4 KB stack zero-init and double `CopyShallow`.
  * Updated `EnqueueTrajectory` to advance a single `Board` in place using split `ComputeBeforeTacticalFeatures` / `FinalizeTacticalPriority` helpers.
  * Added `ZapCrosspoint.CopyBoardTo(out Board dst)` (`CopyShallow`) and switched `ZapSpineTree.TryRebuildBoard` to `Unsafe.SkipInit` + `Board.CopyShallow`.

---

## Verification & Benchmarks (`Hash=64`, `openings.epd`, `concurrency 8`)

* **Unit Tests:** `dotnet test -c Release` — **431 / 431 passed** (`0` failed, `0` skipped).
* **NPS (`go infinite` 1.5s × 3 positions: `startpos`, Kiwipete, middlegame):**
  * `Threads=1`: `260,216` (`zanak-v1.3.3`) &rarr; **`388,205` NPS** (**+49.2%**)
  * `Threads=4`: `384,317` (`zanak-v1.3.3`) &rarr; **`627,810` NPS** (**+63.4%**)
* **250-Game Match vs `zanak-v1.3.3` (`1+0.01`, `Threads=1`):**
  * **Score:** `159.0 / 250` (**`63.60%`**, `149W - 81L - 20D`, `Ptnml(0-2): [13, 5, 51, 13, 43]`)
  * **Elo:** **`+96.94 ± 42.37`** logistic Elo (**`+104.36 ± 43.07`** nElo, **`100.00%` LOS**, `0` crashes)
