# Zanak `v1.3.0` — `ZapSpineTree` Leaf Extension & Verified TT Protection

`zanak-v1.3.0` is a minor release for **Zanak** (ZAP — Zero-branching Accelerated Probe) delivering a **+131 Elo** jump in self-play and pushing Zanak past **~1439 nElo** against calibrated Stockfish while keeping ZAP's zero-minimax, linear greedy spine architecture intact.

---

## Highlights in `v1.3.0`

* **True `ZapSpineTree` Leaf Extension on Deepening (`ZapSpineTree`, `ZapSearch`):**
  * Added `ZapSpineTree.TryGetPrincipalLeaf` and `ZapSpineTree.ExtendLeafEdge`, plus `ZapSearch.TryExtendPrincipalLeaf`.
  * When deepening (`LeaderPromoteDeepen`, `LeaderEmptyQueueDeepen`, and contender deepening), Zanak now walks the existing verified Principal Line to its terminal unexpanded leaf edge, traces only the newly required plies (`extraPlies`), appends them to the leaf edge, backs the new evaluation up through all verified parent nodes, and enqueues only the newly added plies—preserving verified subtrees instead of replacing the root edge from Ply 1.
* **Depth- & Verification-Protected TT Replacement (`ZapTranspositionTable`, `ZapWorkerPool`):**
  * Introduced `flags == 3` for fully completed agent-verified crosspoints and protected same-search completed (`flags == 3`) and agent-verified (`flags == 2`) entries from being overwritten by shallower or unverified spine entries.
  * When all surviving siblings fail to beat `cp.OriginalMove`, `ProcessBatch` now marks `cp.OriginalMove` as completed (`flags: 3`) in the transposition table so future greedy spines reuse it.
* **Dead-Edge Skipping & Zero-Allocation Sibling Sorting (`ZapWorkerPool`):**
  * Skips subspine crosspoints whose `TreeEdge` is no longer `Live` in `ZapSpineTree`.
  * Replaced per-crosspoint `List<(Move, int)>` + LINQ sorting in `ProcessBatch` with `stackalloc` buffers and an in-place stable insertion sort.

---

## Verification & Benchmarks (`Threads=1`, `Hash=64`, `openings.epd`, `concurrency 4`)

* **Unit Tests:** `dotnet test -c Release` — **420 / 420 passed** (`0` failed, `0` skipped).
* **Python Tests:** `pytest -q` — **20 / 20 passed**.
* **Self-Play Validation vs `zanak-v1.2.1` (`1+0.01`, 250 games):**
  * **Score:** `170.0 / 250` (**`68.00%`**, `156W - 66L - 28D`, `Ptnml: [11, 9, 35, 19, 51]`)
  * **Elo:** **`+130.94 ± 45.85`** logistic Elo (**`+136.08 ± 43.07`** nElo), **`100.00%` LOS**
* **Self-Play Blitz Validation vs `zanak-v1.2.1` (`5+0.05`, 60 games):**
  * **Score:** `33.0 / 60` (**`55.00%`**, `30W - 24L - 6D`)
  * **Elo:** **`+34.86 ± 85.01`** logistic Elo (`+37.04 ± 87.91` nElo), **`79.55%` LOS**
* **Calibrated Match vs `Stockfish-1450` (`UCI_LimitStrength=true`, `UCI_Elo=1450`, `1+0.01`, 200 games):**
  * **Score:** `92.0 / 200` (`46.00%`, `89W - 105L - 6D`; `50.0%` as White)
  * **Estimated Elo:** **`1439 ± 34`** nElo (`1422 ± 48` logistic Elo; up from `~1366` in `zanak-v1.2.1`)
