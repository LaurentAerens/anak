# Zanak `v1.3.2` — Dynamic Principal-Line Priority & Sibling Ordering

`zanak-v1.3.2` is a patch release for **Zanak** (ZAP — Zero-branching Accelerated Probe) adding dynamic principal-line tracking in `ZapSpineTree`/`ZapWorkQueue` and 2-slot killer + quiet history sibling ordering in `ZapWorkerPool`.

---

## Highlights in `v1.3.2`

* **Dynamic Principal-Line Priority (`ZapSpineTree`, `ZapWorkQueue`, `ZapWorkerPool`):**
  * Added live `IsBest` and `Gap` tracking on `ZapSpineTree.Edge` updated during `Recompute` / `BackUp`.
  * Added `ZapWorkQueue.PromoteEdge` to re-rank unpicked subspine entries when a branch becomes `node.Best`, and factored live `IsBest` / `Gap` into `FindBestFromHeaps`.
* **2-Slot Killer & Quiet History Sibling Ordering (`ZapWorkerPool`):**
  * Replaced the single `_killerMoves[ply]` slot with 2 killer slots per ply (`_killer0`, `_killer1`) plus a per-search quiet history table (`_quietHistory[2, 64, 64]`) updated when quiet siblings beat `work.BestScore` in `ProcessBatch` (with a mild malus to earlier non-improving quiet siblings).
  * Preserves `ZapPolicy.TryGetQuickMove` as 100% stateless single-move bitboard selection.

---

## Verification & Benchmarks (`Threads=1`, `Hash=64`, `openings.epd`, `concurrency 4–8`)

* **Unit Tests:** `dotnet test -c Release` — **420 / 420 passed** (`0` failed, `0` skipped).
* **Python Tests:** `pytest -q` — **20 / 20 passed**.
* **Combined Match vs `zanak-v1.3.1` (`1+0.01`, 502 games):**
  * **Score:** `286.0 / 502` (**`56.97%`**, `265W - 195L - 42D`)
  * **Elo:** **`+48.76 ± 27.95`** logistic Elo (**`+53.84 ± 30.39`** nElo)
* **Blitz Check (`2.1` alone vs `zanak-v1.3.1`, `3+0.03`, 100 games):**
  * **Score:** `55.5 / 100` (`55.50%`, `53W - 42L - 5D`, `+38.37 ± 66.43` Elo, `87.61%` LOS)
