# Zanak `v1.2.1` — Shared-Code Compatibility & Elo Validation Release

`zanak-v1.2.1` is a patch release for **Zanak** (ZAP — Zero-branching Accelerated Probe) validating full compatibility and Elo progression on top of recent shared Anak engine updates (`Anak.Core`, `Anak.Data`, `Anak.Search`).

---

## Highlights in `v1.2.1`

* **Shared Anak Engine Compatibility:**
  * Verified zero-regression integration with recent shared-library changes (`ITablebaseProber.TryProbeWdlNoCount`, `SyzygyTablebase.TryProbeWdlNoCount`, `SearchLimits.Ponder`, and `Anak.Search` / `Anak.Core` updates).
  * Bumped Zanak assembly/UCI version to `1.2.1` (`Zanak 1.2.1`).

---

## Verification & Benchmarks (`Threads=1`, `Hash=64`, `openings.epd`)

* **Unit Tests:** `dotnet test -c Release` — **414 / 414 passed** (`0` failures, `0` skipped).
* **Python Tests:** `pytest` — **20 / 20 passed**.
* **Self-Play Validation vs `zanak-v1.2.0` (`1+0.01`, `concurrency 4`, 250 games):**
  * **Score:** `137.5 / 250` (`55.00%`, `127W - 102L - 21D`, `0` timeouts)
  * **Elo:** `+34.86 ± 41.19` logistic Elo (`+36.87 ± 43.07` nElo), **`95.33%` LOS**
* **Calibrated Match vs `Stockfish-1320` (`UCI_LimitStrength=true`, `UCI_Elo=1320`, `1+0.01`, 400 games):**
  * **Score:** `226.5 / 400` (`56.62%`, `225W - 172L - 3D`)
  * **Elo:** `+46.31 ± 34.34` logistic Elo (**Est. ~1366 Elo**), **`99.49%` LOS**
