# Zanak `v1.3.12` — Smaller Sibling Batches (+10.43 Elo)

`zanak-v1.3.12` reduces `MaxSiblingExploration` from 2 to 1. The existing 250-game and 500-game bullet matches against the immediately preceding Zanak build show a positive result: 50.80% at 250 games and 51.50% at 500 games.

This release also includes the protocol-hygiene cleanup and documentation additions that preceded the positive search change: stale no-op UCI parameters were removed, Zanak architecture findings were documented, and project/tooling documentation was refreshed.

---

## Highlights

* **One-Sibling Agent Batches:**
  * `MaxSiblingExploration` changed from 2 to 1 in `ZapParams`.
  * Agent workers now trace one new sibling before yielding through the resumable queue, allowing faster pivoting toward newly prioritized crosspoints.
  * The direct greedy `ZapPolicy` spine behavior remains unchanged.
* **UCI Parameter Hygiene:**
  * Removed the advertised but unused `ContenderPromotionMargin`, `WorkerPruneMargin`, and `SpineAbandonThreshold` options and fields.
  * Added UCI coverage asserting these stale options are no longer advertised.
* **Documentation:**
  * Added the Zanak architecture research report.
  * Added the Zanak v1.3.12 release notes.
  * Added project and tooling documentation indexes.

---

## Verification

* **Unit Tests:** `dotnet test -c Release` — **439 / 439 passed**.
* **250-Game Bullet Match vs `zanak-v1.3.11`-equivalent local baseline (`1+0.01`, 1T, 64 MB):**
  * Score: `127.0 / 250` (`50.80%`)
  * Logistic Elo: **`+5.56 ± 42.05`**
* **500-Game Bullet Match vs `zanak-v1.3.11`-equivalent local baseline (`1+0.01`, 1T, 64 MB):**
  * Score: `257.5 / 500` (`51.50%`)
  * Logistic Elo: **`+10.43 ± 29.07`**
  * LOS: **74.67%**
  * Crashes: 0; Timeouts: 1
