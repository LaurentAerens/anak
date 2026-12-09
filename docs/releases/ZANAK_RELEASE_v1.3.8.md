# Zanak `v1.3.8` — Skip Safe Checks in Winning Queenless Endgames

`zanak-v1.3.8` skips Step 26 (`ZapPolicy.TryGetSafeCheck`) in winning queenless endgames (`board.Queens == 0 && GetMaterialAdvantageCp(in board) >= 150`), letting the greedy spine prioritize simplifying piece trades (Step 28) and passed-pawn pushes (Step 29) instead of giving pointless checks that activate the enemy King. This delivers **+14.60 ± 30.44 Elo** (`82.73%` LOS) across 500 games (`+26.46 Elo` in the initial 250-game gate) over `zanak-v1.3.7`.

---

## Highlights in `v1.3.8`

* **Winning-Endgame Safe-Check Skip (`ZapPolicy`):**
  * When `board.Queens == 0 && GetMaterialAdvantageCp(in board) >= 150`, Step 26 (`TryGetSafeCheck`) is skipped.
  * Avoids `MakeMove` + `IsDestinationSafeAfter` + `AllowsMateIn1After` overhead on winning-endgame checks and routes the spine directly to Step 28 (`TryGetSimplifyingTrade`) and Step 29 (`TryGetSafePawnPush`).
* **Sequential Step Comment Cleanup (`ZapPolicy`):**
  * Removed all half-step labels and renumbered the spine comments sequentially (`1`–`32`).

---

## Verification & Benchmarks (`Hash=64`, `openings.epd`, `concurrency 8`, `Threads=1`)

* **Unit Tests:** `dotnet test -c Release` — **431 / 431 passed** (`0` failed, `0` skipped); `pytest` — **20 / 20 passed**.
* **250-Game Match vs `zanak-v1.3.7` (`1+0.01`, `Threads=1`):**
  * **Score:** `134.5 / 250` (**`53.80%`**, `123W - 104L - 23D`)
  * **Elo:** **`+26.46 ± 41.39`** logistic Elo (**`+27.76 ± 43.07`** nElo, **`89.68%` LOS**, `0` crashes)
* **500-Game Confirmation vs `zanak-v1.3.7` (`1+0.01`, `Threads=1`):**
  * **Score:** `260.5 / 500` (**`52.10%`**, `241W - 220L - 39D`)
  * **Elo:** **`+14.60 ± 30.44`** logistic Elo (**`+14.66 ± 30.45`** nElo, **`82.73%` LOS**, `0` crashes)
