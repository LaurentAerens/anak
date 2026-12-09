# Zanak `v1.3.5` — Value-Tiered LVA Recaptures & Spine Safety Guards

`zanak-v1.3.5` fixes recapture preemption and closes `AllowsMateIn1` / `IntroducesHigherPieceLoss` safety gaps across the 25-step greedy spine in `ZapPolicy`. This delivers **+43.30 ± 40.21 Elo** (250 games, `98.39%` LOS) and **+17.26 ± 25.64 Elo** (564 games, `90.73%` LOS) at `1+0.01` over `zanak-v1.3.4`.

---

## Highlights in `v1.3.5`

* **Value-Tiered `TryGetLvaRecapture` (`ZapPolicy`):**
  * Replaced the single Step 4.5 `TryGetLvaRecapture` call (which previously recaptured pawns ahead of winning a hanging Rook/Queen or saving our own Rook) with value-tiered recaptures via `TryGetSafeLvaRecaptureForMask`:
    * **Step 4.5:** Queen recaptures
    * **Step 9.5:** Rook recaptures
    * **Step 15.5:** Minor-piece (Bishop/Knight) recaptures
    * **Step 20.5:** Pawn recaptures
  * Every tiered recapture verifies `!AllowsMateIn1InPlace` and `!IntroducesHigherPieceLoss`.
* **Spine Safety Guards (`ZapPolicy`):**
  * Added `!AllowsMateIn1InPlace` and `!IntroducesHigherPieceLoss` checks to:
    * `TryGetSafePawnPush` (passed pawn pushes on relative ranks 1–4, matching ranks 5–6)
    * `TryGetSafeCastling` (kingside/queenside)
    * `TryGetSafeMinorDevelopment` (home-rank Knights/Bishops)
    * `TryGetSafeCentralPawnPush` (d/e-file advances)
    * `TryGetSafeEndgameKingMove` (endgame king activation)
    * `TryGetSimplifyingTrade` (equal piece trades when ahead $\ge +200\text{ cp}$)

---

## Verification & Benchmarks (`Hash=64`, `openings.epd`, `concurrency 8`, `Threads=1`)

* **Unit Tests:** `dotnet test -c Release` — **431 / 431 passed** (`0` failed, `0` skipped); `pytest` — **20 / 20 passed**.
* **250-Game Match vs `zanak-v1.3.4` (`1+0.01`, `Threads=1`):**
  * **Score:** `140.5 / 250` (**`56.20%`**, `131W - 100L - 19D`)
  * **Elo:** **`+43.30 ± 40.21`** logistic Elo (**`+47.08 ± 43.07`** nElo, **`98.39%` LOS**, `0` crashes)
* **564-Game Continuation vs `zanak-v1.3.4` (`1+0.01`, `Threads=1`):**
  * **Score:** `296.0 / 564` (**`52.48%`**, `275W - 247L - 42D`)
  * **Elo:** **`+17.26 ± 25.64`** logistic Elo (**`+19.37 ± 28.67`** nElo, **`90.73%` LOS**)
