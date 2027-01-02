# Anak v2.1.0 — The Crazy Ideas Worked (3583 ± 16 CCRL)

> **Version:** `v2.1.0` *(Minor milestone release consolidating all changes from `v2.0.0` through `v2.0.36`)*  
> **Previous Grounded Milestone:** `v2.0.0` (`3515 ± 19` CCRL, 1,400 games at `5+0.05`)  
> **Grounded Strength:** **`3583 ± 16` CCRL** *(+68 CCRL Elo over `v2.0.0`; 95% CI logistic MLE across 2,100 games at `10+0.1`, `128 MB` hash against Seer-2.4.0, Ethereal-13.00, Berserk-8, Koivisto-8.0, Clover-6.2, Alexandria-7.0.0, and unthrottled Stockfish; 6-engine bracket excluding Stockfish fits `3593 ± 17`)*

---

In the [`v2.0.0` release notes](RELEASE_v2.0.0.md), I closed by saying I wanted to give myself permission to go back to **crazy ideas**—experiments that take way too long to get barely working and would probably end up giving little to no Elo gain at all.

Well, `v2.1.0` is what happened next—and somehow, the crazy ideas didn't just work, they turned Anak into a **four-network neural-augmented search engine** and pushed its grounded CCRL strength up by **+68 Elo** to **`3583 ± 16` CCRL**.

---

## The Three "Crazy" Neural Experiments (`v2.0.0` → `v2.1.0`)

### 1. TimeNet (ATMN v1 → v3) — The Experiment I Expected to Fail
Replacing classical chess clock formulas with a neural network sounded like a textbook failure waiting to happen: one bad prediction and you flag on move 25. Instead, **TimeNet** became one of the most rewarding surprises of the entire project:
* **v2.0.1 – v2.0.6:** Embedded a zero-allocation MLP (`64×32`) predicting move-level time allocation and volatility-adaptive aspiration priors (`+32 Elo` initial prototype at `10+0.1`, followed by `+5.6`, `+4.0`, and `+3.3 Elo` refinements with **0 timeouts**).
* **v2.0.10 – v2.0.15:** Unified feature extraction, removed legacy analytical UCI clock knobs, dropped `TimeNetFastPathMs` to `0` (`+5.2 Elo` at `3+0.03`), added a bounded emergency crisis hard-limit valve (`+1.0 Elo / +8.0 nElo`), and warm-TT SPSA tuned its clamps and scaling weights (`+1.4 Elo`).
* **v2.0.21 – v2.0.23:** Evolved into **ATMN v3 — a 4-head Regime Mixture-of-Experts** (Bullet, Blitz, LongFischer, and Cyclic `movestogo` heads) with ponder-hit time banking and an SF-blended LongFischer head to eliminate out-of-distribution LTC blowups.

### 2. StopNet (ASPN v1 → v2) — Knowing When to Stop Thinking
Once TimeNet was setting the budget before a search, the next wild question was: *can a second tiny neural network decide after every iterative deepening ply whether starting the next ply is worth it?*
* **v2.0.16 – v2.0.19:** Built Stage-2 per-iteration **StopNet**, then systematically ablated and tightened it (`+4.3 → +7.8 → +3.5 → +4.7 Elo` across four consecutive releases), discovering that Head 1 (doomed-iteration prediction using node-ratio EBF) is a pure goldmine when paired with TimeNet.
* **v2.0.32:** Re-engaged StopNet's `ChangeProbability` head in a completely different way—scaling the **next-ply aspiration window** (`0.85 + P(change)`, clamped `[0.85, 1.45]`) for another **`+1.48 Elo` / `+2.79 nElo`** at `0%` NPS cost.

### 3. PruneNet (APRN v1 → v3) — Neural Pruning Inside the Alpha-Beta Tree
Putting a neural network directly inside the search tree without tanking NPS was the third dare:
* **v2.0.27:** Shipped **PruneNet (APRN) Guarded Extended RFP** at `depth 7..8` (`+4.52 Elo / +8.63 nElo`, `+52` net wins in 4,000 games, `94.2%` LOS, **`0%` NPS tax**).
* **v2.0.29 – v2.0.30:** Upgraded to **PruneNet v2 & v3** using Stockfish-teacher exact-beta supervision and a Round-2 retrain (`+3.21 Elo / +6.14 nElo` in `v2.0.29`, followed by further exact-beta calibration in `v2.0.30`).

---

## Major Engine Fixes, Search Guards & Pure-NPS Engineering

Alongside the neural pipeline, `v2.0.x` uncovered some huge bugs and landed several clean search and speed wins:

* **Critical Persistence & Stability Fixes:**
  * **`v2.0.8` (+92 Elo at `5+0.05`, +96 Elo at `3+0.03`, 100% LOS):** Fixed a long-standing UCI bug where the Transposition Table was being wiped across `isready` pings!
  * **`v2.0.9` (+36.6 Elo, 99.6% LOS):** Persisted move histories across moves while resetting `CorrectionHistory` cleanly per search.
  * **`v2.0.20`:** Fixed a `CorrectionHistory` runaway feedback loop via residual gravity updates.
  * **`v2.0.24` & `v2.0.25`:** Fixed move-1 depth-0 aborts caused by uninitialized TimeNet `stackalloc` features and fixed the Syzygy root DTZ 50-move draw boundary (`dtz + halfmove == 100`).
* **Zero-Cost LMR Tension Guards:**
  * **`v2.0.28` (+2.00 Elo / +3.84 nElo):** `CorrectionHistory` volatility LMR guard (`0%` NPS cost).
  * **`v2.0.31` (+3.82 Elo / +7.26 nElo, 90.7% LOS):** NNUE `|mlpRaw|` nonlinear-tension LMR guard—using the Dual-Head MLP residual (`fullCp - skipCp`) to ease reductions in tactically nonlinear positions (`0%` NPS cost).
* **Bit-Exact NPS & Memory Overhaul (`v2.0.26`, +3.5% NPS):**
  * Lazy NNUE evaluation, 64-bit NNZ L1 accumulation, `MovePicker` / `SearchStack` / LMR table footprint reductions, `QSearch<TIsRoot>` specialization, and zero-allocation Syzygy probing—plus `v2.0.7` removing unused `TopMoves` LINQ/PV allocations in UCI search.

---

## Pre-2.1.0 Batched SPSA Retuning Sweep (`v2.0.33` → `v2.0.36`)

Before grounding `v2.1.0`, every live tunable parameter in Anak (49 UCI spin options across 8 isolated batches) was retuned via SPSA (`3+0.03`) and validated in strict isolation with 4,000-game Tier 2 Blitz SPRT (`5+0.05`, `64 MB` hash):

| Batch | Verdict | Release | Blitz SPRT (`5+0.05`, 4,000g) | Key Changes |
| :--- | :---: | :---: | :---: | :--- |
| 1. `core` | **Accepted** | `v2.0.33` | `+2.35 ± 5.88 Elo` (`+4.29 nElo`, 78.3% LOS) | `LmrBase 84→83`, `LmrDivision 225→220`, `RfpMargin 75→76`, `NmpBase 4→5`, `AspirationDelta 12→11` |
| 2. `lmr` | Reverted | — | `-4.08 ± 5.77 Elo` (8.3% LOS) | Cleanly reverted |
| 3. `pruning` | **Accepted** | `v2.0.34` | `+4.17 ± 5.73 Elo` (`+7.84 nElo`, 92.3% LOS) | Futility D1/D2/D3, LMP (`4/3 → 3/4`), SEE capture/quiet, Razor, ProbCut, QS margins |
| 4. `extensions` | **Accepted** | `v2.0.35` | **`+10.08 ± 5.76 Elo`** (`+18.86 nElo`, **99.97% LOS**) | `IirMinDepth 4→3`, `SingularMargin 6→4` |
| 5. `history` | **Accepted** | `v2.0.36` | `+2.61 ± 5.74 Elo` (`+4.89 nElo`, 81.3% LOS) | History slope/offset/caps, `CorrHistDivisor 2031→2015`, `CorrHistMax 126→131`, `HistoryThreshold 2139→2125` |
| 6. `prunenet` | Reverted | — | `-1.48 ± 5.78 Elo` (30.8% LOS) | Cleanly reverted |
| 7. `timenet` | Reverted | — | `-3.56 ± 5.60 Elo` (10.6% LOS) | Cleanly reverted |
| 8. `stopnet` | Reverted | — | `-2.87 ± 5.59 Elo` (15.7% LOS) | Cleanly reverted |

Total isolated SPSA sweep gain: **+19.2 Elo** (`v2.0.32 → v2.0.36`).

---

## Grounded CCRL Blitz Gauntlet (`10+0.1`, 128 MB Hash, 2,100 Games)

| Opponent Engine | CCRL Elo | Games | Score % | W - L - D | vs `v2.0.0` |
| :--- | :---: | :---: | :---: | :---: | :---: |
| **Seer-2.4.0** | 3454 | 300 | **73.2%** | `161 - 22 - 117` | +9.7% |
| **Ethereal-13.00** | 3487 | 300 | **79.2%** | `194 - 19 - 87` | +15.2% |
| **Berserk-8** | 3554 | 300 | **58.2%** | `107 - 58 - 135` | +14.7% *(flipped from 43.5%)* |
| **Koivisto-8.0** | 3591 | 300 | **47.8%** | `63 - 76 - 161` | +11.3% *(now dead even)* |
| **Clover-6.2** | 3658 | 300 | **31.3%** | `26 - 138 - 136` | +13.0% |
| **Alexandria-7.0.0** | 3694 | 300 | **26.7%** | `10 - 150 - 140` | +10.7% |
| **Stockfish** | 3770 | 300 | **17.3%** | `1 - 197 - 102` | *1 win + 102 draws vs unthrottled SF!* |
| **TOTAL GAUNTLET** | — | **2,100** | **47.7%** | **`562 - 660 - 878`** | **`3515 → 3583 CCRL (+68 Elo)`** |

*Anchored Rating:* **`3583 ± 16` CCRL** (all 7 engines, 95% CI logistic MLE; `3593 ± 17` across the 6-engine bracket excluding Stockfish).

---

## Milestone Progression

* `v0.0.1` (2026-10-19): **~1616 Elo** — MCTS + early NNUE bootstrap
* `v1.0.0` (2026-10-27): **~2261 Elo** — Original 2000+ goal cleared
* `v1.1.0` (2026-11-17): **~2965 Elo** — CCRL-anchored milestone
* `v1.2.0` (2026-11-24): **~3264 Elo** — `ArchV2` unified NNUE & Finny tables
* `v1.3.0` (2026-12-02): **~3449 Elo** — 5-engine CCRL gauntlet re-anchor
* `v2.0.0` (2026-12-20): **`3515 ± 19` CCRL** — Dual-Head NNUE & 7-engine CCRL anchor
* `v2.1.0` (2027-01-02): **`3583 ± 16` CCRL** — TimeNet, StopNet, PruneNet, TT/history fixes, NPS overhaul & full SPSA sweep (**+68 CCRL Elo**)
