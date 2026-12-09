# Zanak `v1.3.10` — SPSA-Tuned Crosspoint Pickup Weights & Smaller Sibling Batches

`zanak-v1.3.10` exposes all 12 live crosspoint pickup weights to UCI (`ZapParams` / `UciHandler`) and retunes them via 60-step SPSA (`1,920` games at `1.5+0.015`, `zanak_pickup` batch) following the `v1.3.9` dual-role heap & principal-line pickup overhaul. The primary driver is tightening `MaxSiblingExploration` from `4` to `2` alongside refined pickup priority weights, delivering **+25.06 ± 42.52 Elo** (`89.32%` LOS) at `3+0.03` and **+5.56 ± 29.41 Elo** (`64.64%` LOS) at `1+0.01` over `zanak-v1.3.9`.

---

## Highlights in `v1.3.10`

* **UCI-Tunable Crosspoint Pickup Weights (`ZapParams`, `ZapWorkQueue`, `UciHandler`, `tools/tuning/spsa.py`):**
  * Promoted `LeaderRefutationBoost`, `ContenderPromotionBoost`, `PrincipalLineBoost`, and `MultiSpineBonus` into `ZapParams` and exposed all 12 live crosspoint pickup parameters as UCI spin options.
  * Added the dedicated `zanak_pickup` SPSA batch in `tools/tuning/spsa.py`.
* **SPSA-Tuned Defaults (`ZapParams`):**
  * `MaxSiblingExploration`: `4 → 2` (faster batch turnarounds let workers pivot immediately to newly promoted principal-line crosspoints)
  * `CrosspointDeltaWeight`: `100 → 96`, `CrosspointSpineEvalWeight`: `50 → 49`
  * `CrosspointDiversityPenalty`: `40 → 43`, `CrosspointSubspineGapWeight`: `100 → 102`
  * `ImmediateRefutationBonus`: `350 → 353`, `CrosspointAboveShockMalusWeight`: `100 → 103`
  * `ContenderPromotionBoost`: `25 → 27`, `PrincipalLineBoost`: `35 → 36`, `MultiSpineBonus`: `40 → 39`

---

## Verification & Benchmarks (`Hash=64`, `openings.epd`, `concurrency 8`, `Threads=1`)

* **Unit Tests:** `dotnet test -c Release` — **435 / 435 passed** (`0` failed, `0` skipped); `pytest` — **20 / 20 passed**.
* **500-Game Bullet Match vs `zanak-v1.3.9` (`1+0.01`, `Threads=1`):**
  * **Score:** `254.0 / 500` (**`50.80%`**, `236W - 228L - 36D`)
  * **Elo:** **`+5.56 ± 29.41`** logistic Elo (**`+5.84 ± 30.45`** nElo, **`64.64%` LOS**, `0` crashes)
* **250-Game Blitz Match vs `zanak-v1.3.9` (`3+0.03`, `Threads=1`):**
  * **Score:** `134.0 / 250` (**`53.60%`**, `129W - 111L - 10D`)
  * **Elo:** **`+25.06 ± 42.52`** logistic Elo (**`+27.33 ± 43.07`** nElo, **`89.32%` LOS**, `0` crashes)
