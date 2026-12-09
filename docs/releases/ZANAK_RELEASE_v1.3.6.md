# Zanak `v1.3.6` — O(1) Quiet & Tactical Scoring in Step 25 Fallback

`zanak-v1.3.6` upgrades Step 25 (`ZapPolicy.TryGetFallbackMove`) from returning the first safe move in `MoveGenerator` order (`legal[0]`) to ordering safe candidates by a zero-allocation O(1) quiet/tactical heuristic (`ScoreFallbackCandidate`). This delivers **+37.67 ± 35.76 Elo** (`98.16%` LOS) over `zanak-v1.3.5` and **+88.00 ± 42.64 Elo** (`100.00%` LOS) cumulatively over `zanak-v1.3.4`.

---

## Highlights in `v1.3.6`

* **O(1) Candidate Scoring in `ZapPolicy.TryGetFallbackMove`:**
  * Replaces arbitrary `MoveGenerator` order with a stack-allocated selection-ordered scan using `ScoreFallbackCandidate`:
    * **Centrality & Castling:** Reuses `ZapPolicy.ScoreQuietCentrality`.
    * **Rook Placement:** Bonuses for open files (`+18`), semi-open files (`+10`), and 7th-rank penetration (`+15`).
    * **Piece Development & King Safety:** Bonus for developing back-rank Knights/Bishops (`+12`), penalty for early Queen sorties with $\ge 2$ undeveloped minors (`-8`), middlegame non-castling King penalty (`-25`), and endgame King activation bonus (`+10`).
    * **Capture Tie-Breaking:** Orders `SEE >= 0` captures ahead (`+15`) and demotes `SEE < 0` captures (`-80`).
    * **Endgame King Fallback:** Allows safe King moves in endgames without deferring them behind arbitrary non-King moves.

---

## Verification & Benchmarks (`Hash=64`, `openings.epd`, `concurrency 8`, `Threads=1`)

* **Unit Tests:** `dotnet test -c Release` — **431 / 431 passed** (`0` failed, `0` skipped); `pytest` — **20 / 20 passed**.
* **250-Game Match vs `zanak-v1.3.5` (`1+0.01`, `Threads=1`):**
  * **Score:** `138.5 / 250` (**`55.40%`**, `128W - 101L - 21D`)
  * **Elo:** **`+37.67 ± 35.76`** logistic Elo (**`+45.89 ± 43.07`** nElo, **`98.16%` LOS**, `0` crashes)
* **250-Game Cumulative Match vs `zanak-v1.3.4` (`1+0.01`, `Threads=1`):**
  * **Score:** `156.0 / 250` (**`62.40%`**, `146W - 84L - 20D`)
  * **Elo:** **`+88.00 ± 42.64`** logistic Elo (**`+93.29 ± 43.07`** nElo, **`100.00%` LOS**, `0` crashes)
