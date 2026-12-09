# Zanak `v1.3.9` — Dual-Role Crosspoint Heaps, Dead-Edge Eviction & Principal-Line Pickup

![Zanak v1.3.9 Search Movie](../zanak-v1.3.9-demo.gif)

`zanak-v1.3.9` overhauls `ZapWorkQueue` crosspoint pickup scheduling so workers converge faster on the live principal line without wasting pickups on dead edges or hiding opposite-role work behind single-heap tops. This delivers **+71.89 ± 30.14 Elo** (`100.00%` LOS) across 500 bullet games (`1+0.01`) and **+115.23 ± 44.12 Elo** (`100.00%` LOS) across 250 blitz games (`3+0.03`) over `zanak-v1.3.8`.

---

## Highlights in `v1.3.9`

* **Dual-Role Heaps per Root Spine (`ZapWorkQueue`):**
  * Split per-root queues into 128 heaps indexed by `(root << 1) | roleBit` (`Refutation` vs `Promotion`) so high-static-priority work of one role never masks the other role beneath it.
  * Balanced live role boosts (`+40` for Leader/co-leader `Refutation`, `+25` for close Contender `Promotion` within `HardAspirationMarginCp`), bounded by `_maxEnqueuedRoot` to skip empty root slots.
* **Dead-Edge Eviction & Transposition Revival (`ZapWorkQueue`, `ZapSpineTree`):**
  * Made `ZapSpineTree.Edge.Live` `volatile` and evicted dead subspine crosspoints directly inside `FindBestFromHeaps` without inflating `DequeuedCount` or charging `_spinePickCount`.
  * Re-attaches and reopens previously dead entries in `Enqueue` when reached through a live board or live edge transposition.
* **Lazy Off-Line Demotion & Multi-Level Principal-Line Awareness (`ZapWorkQueue`):**
  * Lazily updates `SpineGap` (clamped to `short.MaxValue` for mate-scale gaps) and re-pushes demoted subspine edges at peek time so on-line work surfaces immediately.
  * Walks up to 4 hops of `Owner?.SourceEdge` to distinguish true principal-line edges (`+35`) from off-line local or ancestor branches (`-min(150, gap)`).
* **Multi-Spine Transposition Bonus, Single-Lock Snapshot & Horizon `HintMove` (`ZapWorkQueue`, `ZapSharedState`, `ZapCrosspoint`, `ZapWorkerPool`):**
  * Rewards crosspoints shared across multiple root spines (`+40` per extra linked root, capped at `+120`).
  * Added single-lock `ZapSharedState.SnapshotRootScores` to replace per-root lock round-trips during dequeue.
  * Preserves `existing.Work.BestMove` as `HintMove` across horizon revisions so resumed batches try the prior best sibling first.
* **Updated README Search Demo (`docs/zanak-v1.3.9-demo.gif`, `src/Zanak/README.md`):**
  * Regenerated the Italian Game `--all-lines` search movie showcasing Zanak's updated spine and crosspoint exploration.

---

## Verification & Benchmarks (`Hash=64`, `openings.epd`, `concurrency 8`, `Threads=1`)

* **Unit Tests:** `dotnet test -c Release` — **435 / 435 passed** (`0` failed, `0` skipped); `pytest` — **20 / 20 passed**.
* **500-Game Bullet Match vs `zanak-v1.3.8` (`1+0.01`, `Threads=1`):**
  * **Score:** `301.0 / 500` (**`60.20%`**, `285W - 183L - 32D`)
  * **Elo:** **`+71.89 ± 30.14`** logistic Elo (**`+75.69 ± 30.45`** nElo, **`100.00%` LOS**, `0` crashes)
* **250-Game Blitz Match vs `zanak-v1.3.8` (`3+0.03`, `Threads=1`):**
  * **Score:** `165.0 / 250` (**`66.00%`**, `157W - 77L - 16D`)
  * **Elo:** **`+115.23 ± 44.12`** logistic Elo (**`+125.31 ± 43.07`** nElo, **`100.00%` LOS**, `0` crashes)
