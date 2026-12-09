# Zanak `v1.3.7` — O(1) Safe Pawn Fork Rule

`zanak-v1.3.7` adds a zero-allocation O(1) bitboard **Safe Pawn Fork** rule (`ZapPolicy.TryGetSafePawnFork`) immediately before Step 25 fallback, detecting quiet pawn pushes that simultaneously attack $\ge 2$ enemy non-pawn, non-king pieces safely. This delivers **+18.78 ± 28.65 Elo** (`90.15%` LOS) over `zanak-v1.3.6` across 500 games at `1+0.01`.

---

## Highlights in `v1.3.7`

* **O(1) Safe Pawn Fork (`ZapPolicy.TryGetSafePawnFork`):**
  * Runs only after Steps 1–24.5, avoiding full `MoveGenerator.GenerateLegalMoves` in Step 25 whenever a safe pawn fork is available.
  * Scans non-7th-rank pawns with an empty push square whose pawn attack mask hits $\ge 2$ enemy pieces (`theirPieces & ~Pawns & ~Kings`), then verifies legality, destination safety (`SEE <= -1`), `!AllowsMateIn1InPlace`, and `!IntroducesHigherPieceLoss`.

---

## Verification & Benchmarks (`Hash=64`, `openings.epd`, `concurrency 8`, `Threads=1`)

* **Unit Tests:** `dotnet test -c Release` — **431 / 431 passed** (`0` failed, `0` skipped); `pytest` — **20 / 20 passed**.
* **250-Game Match vs `zanak-v1.3.6` (`1+0.01`, `Threads=1`):**
  * **Score:** `130.0 / 250` (**`52.00%`**, `119W - 109L - 22D`)
  * **Elo:** **`+13.90 ± 41.13`** logistic Elo (`74.74%` LOS, `0` crashes)
* **500-Game Confirmation vs `zanak-v1.3.6` (`1+0.01`, `Threads=1`):**
  * **Score:** `263.5 / 500` (**`52.70%`**, `248W - 221L - 31D`)
  * **Elo:** **`+18.78 ± 28.65`** logistic Elo (**`+20.04 ± 30.45`** nElo, **`90.15%` LOS**, `0` crashes)
