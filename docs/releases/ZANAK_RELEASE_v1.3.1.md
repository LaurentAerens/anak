# Zanak `v1.3.1` — Lockless Queue Capacity Checks & TT Verified-Entry Protection

`zanak-v1.3.1` is a patch release for **Zanak** (ZAP — Zero-branching Accelerated Probe) removing lock contention on queue capacity checks and redundant transposition-table probes during linear spine tracing.

---

## Highlights in `v1.3.1`

* **Lockless Queue Capacity Checks (`ZapWorkQueue`):**
  * Replaced locked `AtCapacity`, `AtOffLineSoftCap`, and `TotalEntries` reads with `Volatile.Read(ref _entryCount)` updated under `_lock` on `Add` / `Clear`, eliminating two lock acquisitions per subspine step.
* **Internal TT `Flags >= 2` Protection (`ZapTranspositionTable`, `ZapProbe`):**
  * Protected agent-verified (`Flags >= 2`) transposition table entries directly inside `ZapTranspositionTable.Store` against unverified greedy probes (`flags == 1`), removing the redundant `tt.TryGet` probe before `tt.Store` in `ZapProbe.Trace`.

---

## Verification & Benchmarks (`Threads=1`, `Hash=64`, `openings.epd`, `concurrency 4`)

* **Unit Tests:** `dotnet test -c Release` — **420 / 420 passed** (`0` failed, `0` skipped).
* **Python Tests:** `pytest -q` — **20 / 20 passed**.
* **Tier 1 Sanity vs `zanak-v1.3.1-dev` (`1+0.01`, 250 games):**
  * **Score:** `128.5 / 250` (`51.40%`, `115W - 108L - 27D`, `Ptnml: [17, 16, 59, 9, 24]`)
  * **Elo:** `+9.73 ± 37.58` logistic Elo (`+11.20 ± 43.07` nElo), `69.49%` LOS
