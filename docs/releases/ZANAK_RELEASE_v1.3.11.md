# Zanak `v1.3.11` — UCI `go nodes` Refusal (Protocol Hygiene Patch)

`zanak-v1.3.11` is a protocol-hygiene patch release (non-functional for playing strength / no Elo change). Previously, `go nodes <N>` was silently ignored and fell back to Zanak's default clock budget; Zanak now explicitly rejects `go nodes` using UCI-compliant `info string error:` + `bestmove 0000` so GUIs and harnesses fail fast instead of silently running a timed search or hanging.

---

## Highlights in `v1.3.11`

* **Explicit UCI `go nodes` Rejection (`UciHandler`):**
  * Detects `nodes` tokens in `go` commands and immediately emits:
    * `info string error: 'go nodes' is not supported by Zanak (ZAP uses time/depth budgets, not node limits)`
    * `bestmove 0000`
* **Unit Test Coverage (`ZapSearchTests`):**
  * Added `Uci_GoNodes_RefusesWithInfoStringAndNullBestMove`.

---

## Verification

* **Unit Tests:** `dotnet test -c Release` — **436 / 436 passed** (`0` failed, `0` skipped); `pytest` — **20 / 20 passed**.
* **Elo Impact:** None (protocol-only patch release).
