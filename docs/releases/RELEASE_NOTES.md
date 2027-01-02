# Anak Chess Engine — Official Release Notes

This document provides a consolidated history of all official releases, validated optimizations, benchmark results, and architectural advancements in the Anak Chess Engine.

> **Current Active Version:** `v2.1.0` (Grounded Rating: **3583 ± 16 CCRL (1T)** — Minor milestone consolidating `v2.0.0` → `v2.0.36`: TimeNet, StopNet, PruneNet, TT/history fixes, NPS overhaul, and full SPSA retune, grounded via 2,100-game `10+0.1` 7-engine CCRL gauntlet)  
> **Benchmark Archive & Progression:** [`BENCHMARKS.md`](../BENCHMARKS.md)  
> **Benchmarking Protocol:** [`docs/BENCHMARKING_POLICY.md`](../BENCHMARKING_POLICY.md)  
> **Failed Experiments & Archive:** [`docs/FAILED_IDEAS.md`](../FAILED_IDEAS.md)

---

## 🌟 Releases & Optimization History

### `v2.1.0` (2027-01-02) — The Crazy Ideas Worked: Neural Time, Stop & Prune Pipeline (3583 ± 16 CCRL, +68 CCRL vs v2.0.0)
- **Category:** Minor Milestone Release (Full Notes: [`RELEASE_v2.1.0.md`](RELEASE_v2.1.0.md))
- **Grounded CCRL Elo:** **`3583 ± 16` CCRL** (`3593 ± 17` excluding Stockfish; 95% CI logistic MLE across 2,100 games at `10+0.1`, `128 MB` hash against Seer-2.4.0, Ethereal-13.00, Berserk-8, Koivisto-8.0, Clover-6.2, Alexandria-7.0.0, and Stockfish — **+68 CCRL Elo** over `v2.0.0`'s `3515 ± 19`).
- **Highlights (`v2.0.0` → `v2.1.0`):**
  - **TimeNet (ATMN v1 → v3):** 4-head Regime-MoE neural time manager (Bullet, Blitz, LongFischer, Cyclic) with zero-allocation inference, ponder-hit time banking, volatility-adaptive aspiration priors, and 0 timeouts.
  - **StopNet (ASPN v1 → v2):** Stage-2 per-iteration neural network predicting doomed plies before wasting clock budget + `ChangeProbability`-adaptive next-ply aspiration window scaling (`v2.0.16`–`v2.0.19`, `v2.0.32`).
  - **PruneNet (APRN v1 → v3):** Embedded in-tree neural network for Guarded Extended RFP at depth 7–8, trained with exact-beta Stockfish-teacher supervision (`v2.0.27`, `v2.0.29`, `v2.0.30`).
  - **Major Engine Fixes & Guards:** TT persistence across `isready` (`v2.0.8`, **+92 Elo**), move-history persistence & `CorrectionHistory` per-search reset (`v2.0.9`, **+36.6 Elo**), `CorrectionHistory` residual gravity fix (`v2.0.20`), `CorrectionHistory` volatility LMR guard (`v2.0.28`, +2.00 Elo), NNUE `|mlpRaw|` nonlinear-tension LMR guard (`v2.0.31`, +3.82 Elo), and Syzygy DTZ 50-move / TimeNet move-1 fixes (`v2.0.24`–`v2.0.25`).
  - **Throughput & SPSA Sweep:** `+3.5%` bit-exact NPS & memory overhaul (`v2.0.26`) + full 8-batch pre-2.1.0 SPSA retuning sweep (`v2.0.33`–`v2.0.36`, **+19.2 Elo** across `core`, `pruning`, `extensions`, and `history`).

### `v2.0.0` (2026-12-20) — Major Milestone Release (3515 ± 19 CCRL)
- **Category:** Major Milestone Release (Full Notes: [`RELEASE_v2.0.0.md`](RELEASE_v2.0.0.md))
- **Grounded CCRL Elo:** **`3515 ± 19` CCRL** (95% CI logistic MLE across 1,400 games at `5+0.05` against Clover-3.1, Seer-2.4.0, Ethereal-13.00, Berserk-8, Koivisto-8.0, Clover-6.2, and Alexandria-7.0.0; top-5 closer bracket fits `3539 ± 22`).
- **Highlights:**
  - Milestone consolidating everything from `v1.0.0` through `v1.3.38` (~2261 Elo → **3515 ± 19 CCRL**, no separate search/eval changes over `v1.3.38`).
  - Re-anchored `ratings.json` from drifted self-play (`3635`) back to CCRL (`3515 ± 19`).
  - Retuned and conservatively pruned `book.bin` from 1,200 fresh from-startpos games against `Ethereal-13.00` (82.6%), `Berserk-8` (54.5%), and `Koivisto-8.0` (36.4%) — `97,197` entries, zero drawing lines deleted.

### `v1.3.38` (2026-12-20) — Multi-TC Time Management SPSA Retune (+2.43 Elo / +4.82 nElo)
- **Category:** Time Management Patch Release (Full Notes: [`RELEASE_v1.3.38.md`](RELEASE_v1.3.38.md))
- **Estimated Elo:** **3635 &plusmn; 8** (**`+2.43 ± 5.43` logistic Elo** / **`+4.82 ± 10.77` fastchess nElo** vs `v1.3.37` in 4,000 games at `5+0.05`, **`81.00%` LOS**)
- **Validation (`v1.3.38` vs `v1.3.37`, 4,000 games at `5+0.05`, `64 MB` hash, 1T):** `2014.0 / 4000` (`50.35%`, `931W / 903L / 2166D`, `Ptnml(0-2): [29, 377, 1162, 401, 31]`, `LLR: +0.25`).
- **Highlights:**
  - **Multi-TC Time Retune (`TimeManager.cs`):** `TimeMovesToGo: 36->30`, `TimeIncFactor: 78->81`, `TimeHardMultiplier: 183->180`, `TimeSoftHardRatio: 60->57`, `TimeFlipScale: 149->154`, `TimeStableScale: 76->72`, `TimeScoreDropScale: 134->139`, `TimeFailLowScale: 142->138`, `ScoreDropThreshold: 45->41`.

### `v1.3.37` (2026-12-20) — Fractional LMR SPSA Retune (+1.30 Elo / +2.28 nElo)
- **Category:** Search & Reductions Patch Release (Full Notes: [`RELEASE_v1.3.37.md`](RELEASE_v1.3.37.md))
- **Estimated Elo:** **3632 &plusmn; 8** (**`+1.30 ± 6.16` logistic Elo** / **`+2.28 ± 10.77` fastchess nElo** vs `v1.3.36` in 4,000 games at `5+0.05`, **`66.09%` LOS**)
- **Validation (`v1.3.37` vs `v1.3.36`, 4,000 games at `5+0.05`, `64 MB` hash, 1T):** `2007.5 / 4000` (`50.19%`, `909W / 894L / 2197D`, `Ptnml(0-2): [45, 461, 978, 466, 50]`, `LLR: +0.08`).
- **Highlights:**
  - **Fractional LMR Retune (`SearchHeuristics.cs`):** `LmrBase: 82->84`, `LmrDivision: 224->225`, `LmrPv: 1024->1000`, `LmrImproving: 1024->1039`, `LmrCutNode: 1024->1014`, `LmrTtCapture: 1024->1050`, `LmrCounterMove: 1024->1026`, `LmrKingRing: 512->536`, `LmrOpponentWorsening: 256->248`, `LmrStatDiv: 8->9`.

### `v1.3.36` (2026-12-19) — Core SPSA Search Retune (+4.60 Elo / +7.92 nElo)
- **Category:** Search & Tuning Patch Release (Full Notes: [`RELEASE_v1.3.36.md`](RELEASE_v1.3.36.md))
- **Estimated Elo:** **3631 &plusmn; 8** (**`+4.60 ± 6.26` logistic Elo** / **`+7.92 ± 10.77` fastchess nElo** vs `v1.3.35` in 4,000 games at `5+0.05`, **`92.53%` LOS**)
- **Validation (`v1.3.36` vs `v1.3.35`, 4,000 games at `5+0.05`, `64 MB` hash, 1T):** `2026.5 / 4000` (`50.66%`, `950W / 897L / 2153D`, `Ptnml(0-2): [39, 479, 926, 502, 54]`, `LLR: +0.46`).
- **Highlights:**
  - **Core SPSA Retune (`SearchHeuristics.cs`):** `LmrBase: 81 -> 82`, `LmrDivision: 226 -> 224`, `RfpImprovingMultiplier: 109 -> 108`, `AspirationDelta: 8 -> 12` (unified main + helper threads).

### `v1.3.35` (2026-12-19) — 20-Epoch Fresh 2B (SF + Leela T76) NNUE (+8.77 Elo / +14.42 nElo)
- **Category:** NNUE Training Release (Full Notes: [`RELEASE_v1.3.35.md`](RELEASE_v1.3.35.md))
- **Estimated Elo:** **3625 &plusmn; 8** (**`+8.77 ± 6.55` logistic Elo** / **`+14.42 ± 10.77` fastchess nElo** vs `v1.3.34` in 4,000 games at `5+0.05`, **`99.57%` LOS**)
- **Validation (`v1.3.35` vs `v1.3.34`, 4,000 games at `5+0.05`, `64 MB` hash, 1T):** `2050.5 / 4000` (`51.26%`, `1025W / 924L / 2051D`, `Ptnml(0-2): [46, 480, 875, 525, 74]`, `LLR: +0.89`).
- **Highlights:**
  - **20-Epoch Fresh 2B NNUE (`networks/anak.nnue`):** Trained from scratch on `1B Stockfish + 1B Leela farseerT76 (K=450)` for 20 epochs (`40B` views, `LR 1e-3 -> 1e-5`, `WDL 0.15 -> 0.35`, best EMA Val Loss `0.005061`).

### `v1.3.34` (2026-12-18) — Leela T76 + Stockfish 1B NNUE Fine-Tune (+21.57 Elo / +36.93 nElo)
- **Category:** NNUE Training & Data Mixing Patch Release (Full Notes: [`RELEASE_v1.3.34.md`](RELEASE_v1.3.34.md))
- **Estimated Elo:** **3614 &plusmn; 8** (**`+21.57 ± 6.31` logistic Elo** / **`+36.93 ± 10.77` fastchess nElo** vs `v1.3.33` in 4,000 games at `5+0.05`, **`100.00%` LOS**)
- **Validation (`v1.3.34` vs `v1.3.33`, 4,000 games at `5+0.05`, `64 MB` hash, 1T):** `2124.0 / 4000` (`53.10%`, `1085W / 837L / 2078D`, `Ptnml(0-2): [34, 397, 929, 567, 73]`, `LLR: +2.36`).
- **Highlights:**
  - **Leela T76 + Stockfish 1B Fine-Tune (`networks/anak.nnue`):** Warm-started from `v1.3.5` for 2 epochs on `1B Stockfish + 500M Leela farseerT76` rescaled to `K=450` (`1.498B` records/epoch, `LR 1e-4 -> 5e-6`, `WDL = 0.35`, `scale = 400`).

### `v1.3.33` (2026-12-18) — `opponentWorsening` Fractional LMR Nudge (+1.74 Elo / +3.09 nElo)
- **Category:** Search & Reductions Patch Release (Full Notes: [`RELEASE_v1.3.33.md`](RELEASE_v1.3.33.md))
- **Estimated Elo:** **3592 &plusmn; 6** (**`+1.74 ± 6.06` logistic Elo** / **`+3.09 ± 10.77` fastchess nElo** vs `v1.3.32` in 4,000 games at `5+0.05`, **`71.28%` LOS**)
- **Validation (`v1.3.33` vs `v1.3.32`, 4,000 games at `5+0.05`, `64 MB` hash, 1T):** `2010.0 / 4000` (`50.25%`, `918W / 898L / 2184D`, `Ptnml(0-2): [42, 457, 981, 479, 41]`, `LLR: +0.14`).
- **Highlights:**
  - **`opponentWorsening` Fractional LMR (`AlphaBetaEngine.cs`):** Reduces quiet LMR by `-256` (`-0.25` ply) when `staticEval + _stack[ply - 1].StaticEval > 2`.

### `v1.3.32` (2026-12-17) — History-Modified Quiescence SEE Pruning (+3.13 Elo / +5.52 nElo)
- **Category:** Search & Quiescence Patch Release (Full Notes: [`RELEASE_v1.3.32.md`](RELEASE_v1.3.32.md))
- **Estimated Elo:** **3590 &plusmn; 6** (**`+3.13 ± 6.10` logistic Elo** / **`+5.52 ± 10.77` fastchess nElo** vs `v1.3.31` in 4,000 games at `5+0.05`, **`84.27%` LOS**)
- **Validation (`v1.3.32` vs `v1.3.31`, 4,000 games at `5+0.05`, `64 MB` hash, 1T):** `2018.0 / 4000` (`50.45%`, `934W / 898L / 2168D`, `Ptnml(0-2): [34, 476, 955, 490, 45]`, `LLR: +0.30`).
- **Highlights:**
  - **History-Modified QSearch SEE (`QuiescenceSearch.cs`):** Uses `see < -(capHist >> 6)` in quiescence capture pruning so `CaptureHistory` acts as a gentle tie-breaker on borderline SEE captures.

### `v1.3.31` (2026-12-17) — Fail-Low Parent History Bonus (+4.86 Elo / +8.60 nElo)
- **Category:** Search & History Patch Release (Full Notes: [`RELEASE_v1.3.31.md`](RELEASE_v1.3.31.md))
- **Estimated Elo:** **3587 &plusmn; 6** (**`+4.86 ± 6.09` logistic Elo** / **`+8.60 ± 10.77` fastchess nElo** vs `v1.3.30` in 4,000 games at `5+0.05`, **`94.13%` LOS**)
- **Validation (`v1.3.31` vs `v1.3.30`, 4,000 games at `5+0.05`, `64 MB` hash, 1T):** `2028.0 / 4000` (`50.70%`, `922W / 866L / 2212D`, `Ptnml(0-2): [33, 462, 972, 482, 51]`, `LLR: +0.50`).
- **Highlights:**
  - **Fail-Low Parent History Bonus (`AlphaBetaEngine.cs`):** Awards `CalculateBonus(depth) >> 2` to `_history` and 1-ply `_continuationHistory` for the opponent's prior quiet move when a node fails low (`bestScore <= alphaOrig`).

### `v1.3.30` (2026-12-17) — Enhanced IIR on Cut/PV Nodes Only (+5.13 Elo / +8.97 nElo)
- **Category:** Search & Reductions Patch Release (Full Notes: [`RELEASE_v1.3.30.md`](RELEASE_v1.3.30.md))
- **Estimated Elo:** **3582 &plusmn; 6** (**`+5.13 ± 6.15` logistic Elo** / **`+8.97 ± 10.77` fastchess nElo** vs `v1.3.29` in 4,000 games at `5+0.05`, **`94.88%` LOS**)
- **Validation (`v1.3.30` vs `v1.3.29`, 4,000 games at `5+0.05`, `64 MB` hash, 1T):** `2029.5 / 4000` (`50.74%`, `934W / 875L / 2191D`, `Ptnml(0-2): [42, 452, 957, 503, 46]`, `LLR: +0.53`).
- **Highlights:**
  - **Enhanced IIR (`AlphaBetaEngine.cs`):** Applies `depth--` on `(isPv || cutNode) && depth >= 4` when `ttMove.IsNull` or `ttHit && entry.Depth + 4 < depth`.

### `v1.3.29` (2026-12-17) — Singular Search Multi-Cut Pruning (+3.21 Elo / +5.67 nElo)
- **Category:** Search & Pruning Patch Release (Full Notes: [`RELEASE_v1.3.29.md`](RELEASE_v1.3.29.md))
- **Estimated Elo:** **3577 &plusmn; 6** (**`+3.21 ± 6.11` logistic Elo** / **`+5.67 ± 10.77` fastchess nElo** vs `v1.3.28` in 4,000 games at `5+0.05`, **`84.89%` LOS**)
- **Validation (`v1.3.29` vs `v1.3.28`, 4,000 games at `5+0.05`, `64 MB` hash, 1T):** `2018.5 / 4000` (`50.46%`, `905W / 868L / 2227D`, `Ptnml(0-2): [40, 461, 965, 490, 44]`, `LLR: +0.31`).
- **Highlights:**
  - **Singular Search Multi-Cut (`AlphaBetaEngine.cs`):** Returns `singularBeta` immediately when the excluded-move verification search fails high (`sScore >= singularBeta`) and `singularBeta >= beta`.

### `v1.3.28` (2026-12-17) — High-Margin `depth+1` History Bonus (+1.39 Elo / +2.42 nElo)
- **Category:** Search & History Patch Release (Full Notes: [`RELEASE_v1.3.28.md`](RELEASE_v1.3.28.md))
- **Estimated Elo:** **3574 &plusmn; 6** (**`+1.39 ± 6.19` logistic Elo** / **`+2.42 ± 10.77` fastchess nElo** vs `v1.3.27` in 4,000 games at `5+0.05`, **`67.01%` LOS**)
- **Validation (`v1.3.28` vs `v1.3.27`, 4,000 games at `5+0.05`, `64 MB` hash, 1T):** `2008.0 / 4000` (`50.20%`, `910W / 894L / 2196D`, `Ptnml(0-2): [41, 487, 930, 499, 43]`, `LLR: +0.09`).
- **Highlights:**
  - **High-Margin History Bonus (`AlphaBetaEngine.cs`):** Awards `HistoryTable.CalculateBonus(depth + 1)` on beta cutoffs where `score > beta + 140`.

### `v1.3.27` (2026-12-17) — Middlegame King-Ring Aggression LMR (+1.39 Elo / +2.58 nElo)
- **Category:** Search & Reductions Patch Release (Full Notes: [`RELEASE_v1.3.27.md`](RELEASE_v1.3.27.md))
- **Estimated Elo:** **3573 &plusmn; 6** (**`+1.39 ± 5.80` logistic Elo** / **`+2.58 ± 10.77` fastchess nElo** vs `v1.3.26` in 4,000 games at `5+0.05`, **`68.08%` LOS**)
- **Validation (`v1.3.27` vs `v1.3.26`, 4,000 games at `5+0.05`, `64 MB` hash, 1T):** `2008.0 / 4000` (`50.20%`, `947W / 931L / 2122D`, `Ptnml(0-2): [27, 463, 1005, 477, 28]`, `LLR: +0.10`).
- **Highlights:**
  - **Middlegame King-Ring LMR (`AlphaBetaEngine.cs`):** Applies `-512` (`-0.5` ply) fractional LMR reduction for quiet moves targeting the enemy king ring when `PopCount(board.Occupied) >= 16`.

### `v1.3.26` (2026-12-16) — Fractional Fixed-Point LMR (`1024`-Scaled) (+0.17 Elo / +0.31 nElo)
- **Category:** Reductions & Infrastructure Patch Release (Full Notes: [`RELEASE_v1.3.26.md`](RELEASE_v1.3.26.md))
- **Estimated Elo:** **3572 &plusmn; 6** (**`+0.17 ± 6.07` logistic Elo** / **`+0.31 ± 10.77` fastchess nElo** vs `v1.3.25` in 4,000 games at `5+0.05`, **`52.24%` LOS**)
- **Validation (`v1.3.26` vs `v1.3.25`, 4,000 games at `5+0.05`, `64 MB` hash, 1T):** `2001.0 / 4000` (`50.02%`, `918W / 916L / 2166D`, `Ptnml(0-2): [39, 481, 955, 489, 36]`, `LLR: -0.05`).
- **Highlights:**
  - **1024-Scaled Fractional LMR (`AlphaBetaEngine.cs`):** Stores `Math.Round(reduction * 1024.0)` in `_lmrTable`, accumulates topology/history (`statScore >> 3`) in fixed-point units, and rounds `(rScaled + 512) >> 10`.

### `v1.3.25` (2026-12-16) — Lazy SMP Thread Diversity (+0.87 Elo / +1.60 nElo @ 4T)
- **Category:** Multi-Threading / SMP Patch Release (Full Notes: [`RELEASE_v1.3.25.md`](RELEASE_v1.3.25.md))
- **Estimated Elo:** **3572 &plusmn; 6** (**`+0.87 ± 8.29` logistic Elo** / **`+1.60 ± 15.23` fastchess nElo** vs `v1.3.24` in 2,000 games at `5+0.05` 4T, **`58.13%` LOS**)
- **Validation (`v1.3.25` vs `v1.3.24`, 2,000 games at `5+0.05`, `64 MB` hash, 4T):** `1002.5 / 2000` (`50.12%`, `444W / 439L / 1117D`, `Ptnml(0-2): [11, 244, 491, 237, 17]`, `LLR: +0.02`). Tier 1 (`3+0.03`, 4T, 250g): `125.0 / 250` (`50.00%`).
- **Highlights:**
  - **Per-Thread RFP & LMR Diversity (`AlphaBetaEngine.cs`):** Helper threads (`Id > 0`) apply `±8` cp/depth RFP margin offsets and `±1` ply LMR offsets (when `r >= 2`) to explore distinct subtrees.

### `v1.3.24` (2026-12-15) — Winning-Position Checking-Move LMR Reduction (+2.08 Elo / +4.78 nElo)
- **Category:** Reductions & Conversion Patch Release (Full Notes: [`RELEASE_v1.3.24.md`](RELEASE_v1.3.24.md))
- **Estimated Elo:** **3571 &plusmn; 6** (**`+2.08 ± 4.70` logistic Elo** / **`+4.78 ± 10.77` fastchess nElo** vs `v1.3.23` in 4,000 games at `5+0.05`, **`80.77%` LOS**)
- **Validation (`v1.3.24` vs `v1.3.23`, 4,000 games at `5+0.05`, `64 MB` hash, 1T):** `2012.0 / 4000` (`50.30%`, `880W / 856L / 2264D`, `Ptnml(0-2): [20, 293, 1346, 325, 16]`, `LLR: +0.25`). Tier 1 (`3+0.03`, 250g): `135.5 / 250` (`54.20%`, `+29.25 ± 20.46` Elo, `99.76%` LOS).
- **Highlights:**
  - **Mate-Conversion Check LMR (`AlphaBetaEngine.cs`):** Reduces quiet LMR by `2` plies on checking moves when `eval >= 400` to accelerate forced mate discovery and endgame conversion.

### `v1.3.23` (2026-12-15) — Root Node-Distribution Shannon Entropy Time Management (+2.87 Elo / +7.49 nElo)
- **Category:** Time Management Patch Release (Full Notes: [`RELEASE_v1.3.23.md`](RELEASE_v1.3.23.md))
- **Estimated Elo:** **3569 &plusmn; 6** (**`+2.87 ± 4.12` logistic Elo** / **`+7.49 ± 10.77` fastchess nElo** vs `v1.3.22` in 4,000 games at `5+0.05`, **`91.35%` LOS**)
- **Validation (`v1.3.23` vs `v1.3.22`, 4,000 games at `5+0.05`, `64 MB` hash, 1T):** `2016.5 / 4000` (`50.41%`, `862W / 829L / 2309D`, `Ptnml(0-2): [14, 220, 1500, 251, 15]`, `LLR: +0.43`). Tier 1 (`3+0.03`, 250g): `131.5 / 250` (`52.60%`, `+18.08 ± 20.76` Elo, `95.66%` LOS).
- **Highlights:**
  - **Root Shannon Entropy TM (`AlphaBetaEngine.cs`):** Computes normalized Shannon entropy of `_rootMoveNodes` across root candidates at `depth >= 6` and scales `nodeScale` by `Clamp(0.85 + normEntropy * 0.45, 0.85, 1.30)`.

### `v1.3.22` (2026-12-15) — Phase-Aware Time Allocation Curve (+1.74 Elo / +4.38 nElo)
- **Category:** Time Management Patch Release (Full Notes: [`RELEASE_v1.3.22.md`](RELEASE_v1.3.22.md))
- **Estimated Elo:** **3566 &plusmn; 6** (**`+1.74 ± 4.27` logistic Elo** / **`+4.38 ± 10.77` fastchess nElo** / **`+7.59 ± 7.62` normalized Elo** vs `v1.3.21` in 4,000 games at `5+0.05`, **`78.73%` LOS**)
- **Validation (`v1.3.22` vs `v1.3.21`, 4,000 games at `5+0.05`, `64 MB` hash, 1T):** `2010.0 / 4000` (`50.25%`, `892W / 872L / 2236D`, `Ptnml(0-2): [12, 254, 1451, 268, 15]`, `LLR: +0.22`). Tier 1 (`3+0.03`, 250g): `123.5 / 250` (`49.40%`).
- **Highlights:**
  - **Phase-Aware `movesToGo` (`TimeManager.cs`, `AlphaBetaEngine.cs`):** Uses `42` in opening (`fullmoveNumber <= 12 && pieceCount >= 26`), `28` in endgames (`pieceCount <= 12`), and `36` in middlegame.

### `v1.3.21` (2026-12-15) — Heavy-Light Decomposition / Critical Chain Length LMR (+0.61 Elo / +1.11 nElo)
- **Category:** Reductions & Search Selectivity Patch Release (Full Notes: [`RELEASE_v1.3.21.md`](RELEASE_v1.3.21.md))
- **Estimated Elo:** **3564 &plusmn; 6** (**`+0.61 ± 5.91` logistic Elo** / **`+1.11 ± 10.77` fastchess nElo** / **`+4.23 ± 7.62` normalized Elo** vs `v1.3.20` in 4,000 games at `5+0.05`, **`57.99%` LOS**)
- **Validation (`v1.3.21` vs `v1.3.20`, 4,000 games at `5+0.05`, `64 MB` hash, 1T):** `2003.5 / 4000` (`50.09%`, `899W / 892L / 2209D`, `Ptnml(0-2): [31, 471, 993, 470, 35]`, `LLR: +0.01`). Tier 1 (`3+0.03`, 250g): `125.0 / 250` (`50.00%`).
- **Highlights:**
  - **Critical Chain LMR (`SearchStack.cs`, `AlphaBetaEngine.cs`):** Tracks consecutive first-move `"heavy edges"` (`CriticalChain`) and reduces quiet LMR by `1` ply when `CriticalChain >= 4`.

### `v1.3.20` (2026-12-15) — Post-LMR False Fail-High Continuation History Malus (+3.21 Elo / +5.62 nElo)
- **Category:** Reductions & History Heuristic Patch Release (Full Notes: [`RELEASE_v1.3.20.md`](RELEASE_v1.3.20.md))
- **Estimated Elo:** **3563 &plusmn; 6** (**`+3.21 ± 6.16` logistic Elo** / **`+5.62 ± 10.77` fastchess nElo** vs `v1.3.19` in 4,000 games at `5+0.05`, **`84.66%` LOS**)
- **Validation (`v1.3.20` vs `v1.3.19`, 4,000 games at `5+0.05`, `64 MB` hash, 1T):** `2018.5 / 4000` (`50.46%`, `918W / 881L / 2201D`, `Ptnml(0-2): [38, 469, 965, 474, 54]`, `LLR: +0.31`). Tier 1 (`3+0.03`, 250g): `135.5 / 250` (`54.20%`, `+29.25 ± 29.03` Elo, `97.66%` LOS).
- **Highlights:**
  - **Post-LMR ContHist Malus (`AlphaBetaEngine.cs`):** Penalizes 1-ply and 2-ply continuation history by half-malus when an LMR-reduced quiet move fails high at reduced depth and then fails low on re-search.

### `v1.3.19` (2026-12-14) — Extended LMR-Depth Futility Pruning (+3.91 Elo / +7.22 nElo)
- **Category:** Pruning & Search Selectivity Patch Release (Full Notes: [`RELEASE_v1.3.19.md`](RELEASE_v1.3.19.md))
- **Estimated Elo:** **3560 &plusmn; 6** (**`+3.91 ± 5.83` logistic Elo** / **`+7.22 ± 10.77` fastchess nElo** vs `v1.3.18` in 4,000 games at `5+0.05`, **`90.57%` LOS**)
- **Validation (`v1.3.19` vs `v1.3.18`, 4,000 games at `5+0.05`, `64 MB` hash, 1T):** `2022.5 / 4000` (`50.56%`, `930W / 885L / 2185D`, `Ptnml(0-2): [25, 453, 1010, 476, 36]`, `LLR: +0.41`). Tier 1 (`3+0.03`, 250g): `129.0 / 250` (`51.60%`, `+11.12 ± 24.04` Elo, `81.83%` LOS).
- **Highlights:**
  - **Extended Futility (`AlphaBetaEngine.cs`):** Added `depth 4..8` quiet futility pruning using post-LMR `lmrDepth <= 6` and margin `120 + 90 * lmrDepth`.

### `v1.3.18` (2026-12-14) — Squared-Score Aspiration Windows (+4.08 Elo / +7.10 nElo)
- **Category:** Root Search & Aspiration Windows Patch Release (Full Notes: [`RELEASE_v1.3.18.md`](RELEASE_v1.3.18.md))
- **Estimated Elo:** **3556 &plusmn; 6** (**`+4.08 ± 6.20` logistic Elo** / **`+7.10 ± 10.77` fastchess nElo** vs `v1.3.17` in 4,000 games at `5+0.05`, **`90.18%` LOS**)
- **Validation (`v1.3.18` vs `v1.3.17`, 4,000 games at `5+0.05`, `64 MB` hash, 1T):** `2023.5 / 4000` (`50.59%`, `928W / 881L / 2191D`, `Ptnml(0-2): [34, 486, 930, 499, 51]`, `LLR: +0.40`). Tier 1 (`3+0.03`, 250g): `128.0 / 250` (`51.20%`, `+8.34 ± 24.68` Elo, `74.66%` LOS).
- **Highlights:**
  - **Squared-Score Window (`AlphaBetaEngine.cs`):** Replaced fixed `AspirationDelta` at `currentDepth >= 6` with `8 + (clampedPrev * clampedPrev) / 16384`.

### `v1.3.17` (2026-12-14) — 4-Ply Continuation History (+1.91 Elo / +3.45 nElo)
- **Category:** Move Ordering & History Heuristic Patch Release (Full Notes: [`RELEASE_v1.3.17.md`](RELEASE_v1.3.17.md))
- **Estimated Elo:** **3552 &plusmn; 6** (**`+1.91 ± 5.97` logistic Elo** / **`+3.45 ± 10.77` fastchess nElo** vs `v1.3.16` in 4,000 games at `5+0.05`, **`73.48%` LOS**)
- **Validation (`v1.3.17` vs `v1.3.16`, 4,000 games at `5+0.05`, `64 MB` hash, 1T):** `2011.0 / 4000` (`50.28%`, `916W / 894L / 2190D`, `Ptnml(0-2): [28, 480, 974, 478, 40]`, `LLR: +0.16`). Tier 1 (`3+0.03`, 250g): `123.5 / 250` (`49.40%`, `-4.17 ± 23.30` Elo, `36.27%` LOS).
- **Highlights:**
  - **4-Ply Continuation History (`ContinuationHistory.cs`, `MovePicker.cs`, `AlphaBetaEngine.cs`):** Added `_table4Ply` (2 MB) weighted at `0.5x` (`>> 1`) in quiet move ordering and LMR `statScore`.

### `v1.3.16` (2026-12-14) — Check-Evasion History Ordering in Quiescence Search (+4.26 Elo / +7.82 nElo)
- **Category:** Move Ordering & Tactical Search Patch Release (Full Notes: [`RELEASE_v1.3.16.md`](RELEASE_v1.3.16.md))
- **Estimated Elo:** **3550 &plusmn; 6** (**`+4.26 ± 5.86` logistic Elo** / **`+7.82 ± 10.77` fastchess nElo** vs `v1.3.15` in 4,000 games at `5+0.05`, **`92.28%` LOS**)
- **Validation (`v1.3.16` vs `v1.3.15`, 4,000 games at `5+0.05`, `64 MB` hash, 1T):** `2024.5 / 4000` (`50.61%`, `911W / 862L / 2227D`, `Ptnml(0-2): [27, 452, 1001, 485, 35]`, `LLR: +0.45`). Tier 1 (`3+0.03`, 250g): `133.0 / 250` (`53.20%`, `+22.27 ± 24.19` Elo, `96.50%` LOS).
- **Highlights:**
  - **QS Check-Evasion Ordering (`QuiescenceSearch.cs`, `AlphaBetaEngine.cs`):** Ordered quiet check evasions by Butterfly + 1-ply Continuation History and capture evasions by MVV-LVA + `CaptureHistory`.

### `v1.3.15` (2026-12-13) — Cuckoo Hashing Upcoming Repetition Detection (+1.65 Elo / +2.96 nElo)
- **Category:** Endgame & Search Patch Release (Full Notes: [`RELEASE_v1.3.15.md`](RELEASE_v1.3.15.md))
- **Estimated Elo:** **3546 &plusmn; 6** (**`+1.65 ± 6.01` logistic Elo** / **`+2.96 ± 10.77` fastchess nElo** vs `v1.3.14` in 4,000 games at `5+0.05`, **`70.49%` LOS**)
- **Validation (`v1.3.15` vs `v1.3.14`, 4,000 games at `5+0.05`, `64 MB` hash, 1T):** `2009.5 / 4000` (`50.24%`, `854W / 835L / 2311D`, `Ptnml(0-2): [28, 495, 941, 502, 34]`, `LLR: +0.13`). Tier 1 (`3+0.03`, 250g): `129.5 / 250` (`51.80%`, `+12.51 ± 24.49` Elo, `84.23%` LOS).
- **Highlights:**
  - **Upcoming Repetition Detection (`CuckooRepetition.cs`, `Board.cs`, `AlphaBetaEngine.cs`):** 8,192-entry cuckoo hash table proving 1-move repetition draws 1 ply earlier when `alpha < 0` and `HalfmoveClock >= 3`.

### `v1.3.14` (2026-12-13) — 2-Ply Continuation Correction History (+0.87 Elo / +1.60 nElo)
- **Category:** Evaluation & Search Patch Release (Full Notes: [`RELEASE_v1.3.14.md`](RELEASE_v1.3.14.md))
- **Estimated Elo:** **3544 &plusmn; 6** (**`+0.87 ± 5.83` logistic Elo** / **`+1.60 ± 10.77` fastchess nElo** / **`+0.95 ± 7.61` normalized Elo** vs `v1.3.13` in 4,000 games at `5+0.05`, **`61.48%` LOS**)
- **Validation (`v1.3.14` vs `v1.3.13`, 4,000 games at `5+0.05`, `64 MB` hash, 1T):** `2005.0 / 4000` (`50.12%`, `865W / 855L / 2280D`, `Ptnml(0-2): [37, 444, 1018, 474, 27]`, `LLR: +0.04`). Tier 1 (`3+0.03`, 250g): `126.0 / 250` (`50.40%`, `+2.78 ± 28.63` Elo, `57.56%` LOS).
- **Highlights:**
  - **2-Ply ContCorrHist (`CorrectionHistory.cs`, `AlphaBetaEngine.cs`):** Added `_cont2Table` (4 KB) keyed by `(prev2Piece, prev2To)` with half-weight blending and EMA updates.

### `v1.3.13` (2026-12-13) — Hindsight Reductions & Extensions (+1.22 Elo / +2.17 nElo)
- **Category:** Search & Reductions Patch Release (Full Notes: [`RELEASE_v1.3.13.md`](RELEASE_v1.3.13.md))
- **Estimated Elo:** **3543 &plusmn; 6** (**`+1.22 ± 6.03` logistic Elo** / **`+2.17 ± 10.77` fastchess nElo** vs `v1.3.12` in 4,000 games at `5+0.05`, **`65.37%` LOS**)
- **Validation (`v1.3.13` vs `v1.3.12`, 4,000 games at `5+0.05`, `64 MB` hash, 1T):** `2007.0 / 4000` (`50.18%`, `874W / 860L / 2266D`, `Ptnml(0-2): [37, 471, 971, 483, 38]`, `LLR: +0.08`). Tier 1 (`3+0.03`, 250g): `125.5 / 250` (`50.20%`, `+1.39 ± 23.94` Elo, `54.54%` LOS).
- **Highlights:**
  - **Hindsight Depth Adjustment (`SearchStack.cs`, `AlphaBetaEngine.cs`):** Extends LMR-reduced (`r >= 3`) child nodes when `staticEval + parentStaticEval <= -50` and reduces (`r >= 2`, `depth >= 2`) when `>= 120`.

### `v1.3.12` (2026-12-13) — ProbCut MVV-LVA Capture Sorting (+1.30 Elo / +2.34 nElo)
- **Category:** Search & Pruning Patch Release (Full Notes: [`RELEASE_v1.3.12.md`](RELEASE_v1.3.12.md))
- **Estimated Elo:** **3542 &plusmn; 6** (**`+1.30 ± 5.99` logistic Elo** / **`+2.34 ± 10.77` fastchess nElo** vs `v1.3.11` in 4,000 games at `5+0.05`, **`66.50%` LOS**)
- **Validation (`v1.3.12` vs `v1.3.11`, 4,000 games at `5+0.05`, `64 MB` hash, 1T):** `2007.5 / 4000` (`50.19%`, `892W / 877L / 2231D`, `Ptnml(0-2): [41, 460, 971, 499, 29]`, `LLR: +0.09`). Tier 1 (`3+0.03`, 250g): `125.0 / 250` (`50.00%`, `0.00 ± 21.12` Elo, `50.00%` LOS).
- **Highlights:**
  - **ProbCut MVV-LVA Ordering (`AlphaBetaEngine.cs`):** Orders ProbCut captures by `MovePicker.GetMvvLva` so winning captures are tested first.

### `v1.3.11` (2026-12-13) — Depth-Scaled LMP up to Depth 8 (+3.13 Elo / +5.63 nElo)
- **Category:** Search & Pruning Patch Release (Full Notes: [`RELEASE_v1.3.11.md`](RELEASE_v1.3.11.md))
- **Estimated Elo:** **3541 &plusmn; 6** (**`+3.13 ± 5.98` logistic Elo** / **`+5.63 ± 10.77` fastchess nElo** vs `v1.3.10` in 4,000 games at `5+0.05`, **`84.73%` LOS**)
- **Validation (`v1.3.11` vs `v1.3.10`, 4,000 games at `5+0.05`, `64 MB` hash, 1T):** `2018.0 / 4000` (`50.45%`, `913W / 877L / 2210D`, `Ptnml(0-2): [37, 450, 991, 484, 38]`, `LLR: +0.31`). Tier 1 (`3+0.03`, 250g): `130.0 / 250` (`52.00%`, `+13.90 ± 23.38` Elo, `87.88%` LOS).
- **Highlights:**
  - **Depth-Scaled LMP (`AlphaBetaEngine.cs`):** Extended quiet-move Late Move Pruning from `depth <= 4` to `depth <= 8` using the existing quadratic `lmpThreshold`.

### `v1.3.10` (2026-12-12) — High-LMR Re-Search Reduction (+1.82 Elo / +3.45 nElo)
- **Category:** Search & Reductions Patch Release (Full Notes: [`RELEASE_v1.3.10.md`](RELEASE_v1.3.10.md))
- **Estimated Elo:** **3538 &plusmn; 6** (**`+1.82 ± 5.69` logistic Elo** / **`+3.45 ± 10.77` fastchess nElo** / **`+4.97 ± 7.62` normalized Elo** vs `v1.3.9` in 4,000 games at `5+0.05`, **`73.49%` LOS**)
- **Validation (`v1.3.10` vs `v1.3.9`, 4,000 games at `5+0.05`, `64 MB` hash, 1T):** `2010.5 / 4000` (`50.26%`, `856W / 835L / 2309D`, `Ptnml(0-2): [22, 460, 1016, 479, 23]`, `LLR: +0.16`). Tier 1 (`3+0.03`, 250g): `128.0 / 250` (`51.20%`, `+8.34 ± 24.68` Elo, `74.66%` LOS).
- **Highlights:**
  - **High-LMR Re-Search Reduction (`AlphaBetaEngine.cs`):** Subtracts `1` from `reSearchDepth` when `r >= 5` to prune shallow fail-high re-searches cleanly.

### `v1.3.9` (2026-12-12) — Prior-Move Malus on Immediate TT Cutoff (+3.30 Elo / +5.94 nElo)
- **Category:** Move Ordering & History Patch Release (Full Notes: [`RELEASE_v1.3.9.md`](RELEASE_v1.3.9.md))
- **Estimated Elo:** **3536 &plusmn; 6** (**`+3.30 ± 5.98` logistic Elo** / **`+5.94 ± 10.77` fastchess nElo** vs `v1.3.8` in 4,000 games at `5+0.05`, **`86.04%` LOS**)
- **Validation (`v1.3.9` vs `v1.3.8`, 4,000 games at `5+0.05`, `64 MB` hash, 1T):** `2019.0 / 4000` (`50.48%`, `901W / 863L / 2236D`, `Ptnml(0-2): [36, 456, 976, 498, 34]`, `LLR: +0.33`). Tier 1 (`3+0.03`, 250g): `125.0 / 250` (`50.00%`, `0.00 ± 25.60` Elo, `50.00%` LOS).
- **Highlights:**
  - **TT Cutoff Prior-Move Malus (`AlphaBetaEngine.cs`):** Applies `-malus / 2` to the opponent's previous quiet move in `HistoryTable` and 1-ply `ContinuationHistory` whenever a non-PV node immediately cuts off via a TT `LowerBound` (`ttScore >= beta`).

### `v1.3.8` (2026-12-12) — Winning Time-Cut Threshold `150 -> 450 cp` (+0.78 Elo / +1.95 nElo)
- **Category:** Time Management Patch Release (Full Notes: [`RELEASE_v1.3.8.md`](RELEASE_v1.3.8.md))
- **Estimated Elo:** **3533 &plusmn; 7** (**`+0.78 ± 4.31` logistic Elo** / **`+1.95 ± 10.77` fastchess nElo** vs `v1.3.7` in 4,000 games at `5+0.05`, **`63.89%` LOS**)
- **Validation (`v1.3.8` vs `v1.3.7`, 4,000 games at `5+0.05`, `64 MB` hash, 1T):** `2004.5 / 4000` (`50.11%`, `878W / 869L / 2253D`, `Ptnml(0-2): [13, 264, 1437, 273, 13]`, `LLR: +0.06`). Tier 1 (`3+0.03`, 250g): `128.0 / 250` (`51.20%`, `+8.34 ± 21.09` Elo, `78.13%` LOS).
- **Highlights:**
  - **Winning Early Time-Cut Fix (`AlphaBetaEngine.cs`):** Raised `GetTargetSearchTime` early-exit threshold from `150` cp to `450` cp so `+1.5` to `+4.5` pawn leads receive full soft time for accurate conversion.

### `v1.3.7` (2026-12-12) — Pawn-Threat + Dual-Table Quiet History (+0.78 Elo / +1.38 nElo)
- **Category:** Move Ordering & History Patch Release (Full Notes: [`RELEASE_v1.3.7.md`](RELEASE_v1.3.7.md))
- **Estimated Elo:** **3532 &plusmn; 8** (**`+0.78 ± 6.09` logistic Elo** / **`+1.38 ± 10.77` fastchess nElo** / **`+1.09 ± 7.61` normalized Elo** vs `v1.3.6` in 4,000 games at `5+0.05`, **`59.93%` LOS**)
- **Validation (`v1.3.7` vs `v1.3.6`, 4,000 games at `5+0.05`, `64 MB` hash, 1T):** `2004.5 / 4000` (`50.11%`, `878W / 869L / 2253D`, `Ptnml(0-2): [40, 477, 955, 490, 38]`, `LLR: +0.03`). Tier 1 (`3+0.03`, 250g): `130.5 / 250` (`52.20%`, `+15.30 ± 26.23` Elo, `87.42%` LOS).
- **Highlights:**
  - **O(1) Enemy Pawn-Threat History (`HistoryTable.cs`, `MovePicker.cs`, `AlphaBetaEngine.cs`):** Computes enemy pawn attacks in 2 bitshifts (`ComputeEnemyPawnThreats`) and blends the dense `[side][from][to]` table (`16 KB`) with `[side][fromPawnThreat][toPawnThreat][from][to]` (`64 KB`).

### `v1.3.6` (2026-12-12) — Endgame Openness LMR/NMP Fix (+2.08 Elo / +4.40 nElo)
- **Category:** Search & Pruning Patch Release (Full Notes: [`RELEASE_v1.3.6.md`](RELEASE_v1.3.6.md))
- **Estimated Elo:** **3531 &plusmn; 7** (**`+2.08 ± 5.11` logistic Elo** / **`+4.40 ± 10.77` fastchess nElo** vs `v1.3.5` in 4,000 games at `5+0.05`, **`78.82%` LOS**)
- **Validation (`v1.3.6` vs `v1.3.5`, 4,000 games at `5+0.05`, `64 MB` hash, 1T):** `2012.0 / 4000` (`50.30%`, `927W / 903L / 2170D`, `Ptnml(0-2): [20, 358, 1220, 382, 20]`, `LLR: +0.29`). Tier 1 (`3+0.03`, 250g): `126.0 / 250` (`50.40%`, `+2.78 ± 22.82` Elo, `59.45%` LOS).
- **Highlights:**
  - **Endgame Openness Clamping (`AlphaBetaEngine.cs`):** Clamped `openness` to `0.50f` when `pieceCount <= 16` at root LMR, NMP, and main LMR sites so pawn-depleted endgames stop losing `-1` ply of search reduction.

### `v1.3.5` (2026-12-12) — 1B GPU Hard-Example Mined Dual-Head Fine-Tune (+2.69 nElo)
- **Category:** NNUE Fine-Tuning & Hard-Example Mining Patch Release (Full Notes: [`RELEASE_v1.3.5.md`](RELEASE_v1.3.5.md))
- **Estimated Elo:** **3529 &plusmn; 8** (**`+2.69 ± 7.61` normalized Elo** / **`+1.07 ± 10.77` fastchess nElo** / **`+0.61 ± 6.10` logistic Elo** vs `v1.3.4` in 4,000 games at `5+0.05`, **`57.74%` LOS**)
- **Validation (`v1.3.5` vs `v1.3.4`, 4,000 games at `5+0.05`, `64 MB` hash, 1T):** `2003.5 / 4000` (`50.09%`, `908W / 901L / 2191D`, `Ptnml(0-2): [34, 494, 946, 483, 43]`, `LLR: -0.04`). Tier 1 (`3+0.03`, 250g): `141.0 / 250` (`56.40%`, `+44.72 ± 23.83` Elo, `99.99%` LOS).
- **Highlights:**
  - **Dual-Head GPU Miner (`mine_hard_examples.cu`):** Added `0x0005` Dual-Head CUDA inference kernel and mined **30M** fresh `v1.3.4` high-error positions (`15.12M` pos / `14.80M` neg, `min_prob_err=0.14`, `max_abs_cp=1200`) from `516.5M` scanned records of the 1B dataset in `85.95s`.
  - **1B-Anchored Fine-Tune (`networks/anak.nnue`):** Warm-started from `v1.3.4` on `1B` anchor + `30M×3` mined hard examples (`1,088M` records/epoch, 2 epochs, `LR 1.2e-4 -> 5e-6`, `WDL=0.35`, `SkipAux=0.20`, `0.004731` EMA Val Loss).

### `v1.3.4` (2026-12-12) — Shared-FT Dual-Head NNUE & 1B-Position Training (+50.18 Elo, 100% LOS)
- **Category:** NNUE Architecture & Training Scale Patch Release (Full Notes: [`RELEASE_v1.3.4.md`](RELEASE_v1.3.4.md))
- **Estimated Elo:** **3526 &plusmn; 13** (**`+50.18 ± 12.44` logistic Elo** / **`+83.57 ± 17.49` fastchess nElo** vs `v1.3.3` in 1,520 games at `5+0.05`, **`100.00%` LOS**, SPRT `[0.00, 3.00]` H1 accepted)
- **Validation (`v1.3.4` vs `v1.3.3`, 1,520 games at `5+0.05`, `64 MB` hash, 1T):** `869.0 / 1520` (`57.17%`, `494W / 276L / 750D`, `Ptnml(0-2): [6, 124, 324, 255, 49]`, `LLR: +2.96`).
- **Highlights:**
  - **Shared-FT Dual-Head Architecture (`0x0005`, `24.14 MB` L3-resident):** Keeps the `16×768 -> 1024` Feature Transformer inside a single 32 MB L3 cache CCD while attaching two co-calibrated heads: a fast `Skip (1024 -> 1)` head for lopsided/QSearch nodes (`|skipCp| >= MlpThreshold`, default `350`) and a nonlinear residual `MLP (1024 -> 16 -> 32 -> 1)` head for close/critical positions.
  - **Branchless NNZ + AVX-512BW Single-Register L1 (`NnueInference.cs`):** Computes 16-bit non-zero chunk bitmasks during Pairwise-Mul + Skip, then runs AVX-512BW (`Vector512<int>` holding all 16 L1 outputs in one register) over only non-zero chunks via `TrailingZeroCount` — cutting MLP latency 3× (`+48%` Full-MLP NPS, `+33%` Gated NPS).
  - **1B-Position Training (`train_v3.cu`):** Trained for 10 epochs (`10B` position-views) on 1,000,000,000 clean positions from all `d11`/`d10`/`d9` binpacks with WDL annealing (`0.15 -> 0.35`) and co-calibrated auxiliary skip-head loss (`0.20`), reaching `0.004714` EMA Val Loss.

### `v1.3.3` (2026-12-09) — Pure-NPS Engine Optimization Overhaul (+27.4% NPS, +22.14 Elo)
- **Category:** Throughput & Pure-NPS Patch Release (Full Notes: [`RELEASE_v1.3.3.md`](RELEASE_v1.3.3.md))
- **Estimated Elo:** **3476 &plusmn; 7** (**`+22.14 ± 6.42` logistic Elo** / **`+44.04 ± 12.73` fastchess nElo** vs `v1.3.1` in 2,862 games at `5+0.05`, **`100.00%` LOS**, SPRT `[0.00, 3.00]` H1 accepted)
- **Validation (`v1.3.3` vs `v1.3.1`, 2,862 games at `5+0.05`, `64 MB` hash, 1T):** `1522.0 / 2862` (`53.18%`, `752W / 570L / 1540D`, `Ptnml(0-2): [14, 208, 821, 356, 31]`, `LLR: +2.96`). Exact `1,555,929` `bench 14` nodes (`1,404,268` → `1,788,424 nps`, **+27.4% NPS**).
- **Highlights:**
  - **NNUE (`Anak.Data`):** `[module: SkipLocalsInit]`, fused single-pass register-blocked Finny diff + dual store, interleaved `[ply][2][dim]` accumulator stack (zero 4K/64K aliasing), AVX-VNNI + 4× split-stream + int32 epilogue in `NnueInference`, zero-volatile search eval, and pinned output biases.
  - **Search, MovePicker, TT & History (`Anak.Search`):** `AlphaBeta<TNode>` (`PvNode`/`NonPvNode`), `TryProbCut` extraction, 16B `SearchStack`, `ScoreBuffer128`, tie-preserving swap-to-front selection sort in `MovePicker`/`QS`, native 64-bit x86-64 `TTRawSlot`, constant-divisor `CorrectionHistory` (zero `idiv`), `HistoryTable`/`CaptureHistory`/`ContinuationHistory` zero-slice optimizations.
  - **Core & AOT (`Anak.Core`, `Anak.Protocol`):** Pinned raw pointers for `Bitboard`/`MagicBitboards`/`Zobrist` + branchless 128-entry `PawnAttacks`, `Board.MakeMove`/`IsRepetition`/`IsLegal`/`HasInsufficientMaterial`, `MoveGenerator` capture/pinner fast filters, `SEE` X-ray filter + fast/slow split, single bit-test `Move` predicates, and NativeAOT ISA defaults.

### `v1.3.2` (2026-12-09) — Search-Equivalent NPS & Shallow Copy / Legal-Check Optimization
- **Category:** Throughput & Zero-Regression Patch Release (Full Notes: [`RELEASE_v1.3.2.md`](RELEASE_v1.3.2.md))
- **Estimated Elo:** **3454 &plusmn; 6** (same Elo as `v1.3.1`; 100% search-equivalent NPS patch)
- **Highlights:**
  - Added `MoveGenerator.HasAnyLegalMove(in Board)` and `Board.CopyShallow(in Board, out Board)` in `Anak.Core`, integrated into `AlphaBetaEngine.cs`, and ported into `Zanak` (`ZapPolicy`, `ZapRootFilter`, `ZapCrosspoint`, `ZapWorkQueue`, `ZapWorkerPool`).
  - Packed `ZapTTEntry` to 16 bytes (4-way 64B cluster, 2× capacity), added `Sse.Prefetch0` in `ZapProbe.Trace`, removed duplicate per-sibling NNUE evaluations, and switched `ZapWorkQueue.ComputeResponsibility` to `stackalloc`.

### `v1.3.1` (2026-12-07) — Cut-Node Tracking & Extra Cut-Node LMR
- **Category:** Search / Selectivity (Patch Release; Full Notes: [`RELEASE_v1.3.1.md`](RELEASE_v1.3.1.md))
- **Estimated Elo:** **3454 &plusmn; 6** (**`+4.95 ± 6.31` logistic Elo** / **`+8.46 ± 10.77` fastchess nElo** vs `v1.3.0` in 4,000 games at `5+0.05`, **`93.81%` LOS**)
- **Validation (`v1.3.1` vs `v1.3.0`, 4,000 games at `5+0.05`, `64 MB` hash, 1T):** `2028.5 / 4000` (`50.71%`, `963W / 906L / 2131D`, `Ptnml(0-2): [17, 254, 463, 243, 23]`).
- **Highlights:**
  - **`cutNode` Propagation & Extra LMR (`AlphaBetaEngine.cs`):** Tracks expected `cutNode` status across `SearchRoot` and `AlphaBeta` (PV first child `cutNode: false`, non-PV/null-window probes `cutNode: true`, recursive children `!cutNode`) and applies `+1` ply extra LMR reduction on quiet moves at expected cut-nodes.

### `v1.3.0` (2026-12-02) — Milestone Release (`v1.2.0` → `v1.2.23` Consolidation & CCRL Re-Anchor)
- **Category:** Minor Milestone Release (Full Notes: [`RELEASE_v1.3.0.md`](RELEASE_v1.3.0.md))
- **Estimated Elo:** **3449 &plusmn; 17** (CCRL-anchored 5-engine gauntlet at `5+0.05`; **+70 Elo** cumulative chained 1T self-play gain since `v1.2.0` + **+6.69 Elo** at `Threads=4`)
- **Validation (1,000-Game 5-Engine CCRL Gauntlet at `5+0.05`, 1T, `64 MB`, `OwnBook=false`):** `614.0 / 1000` (`61.40%`, `439W / 211L / 350D`, `0` timeouts) — `Laser-1.7` (`74.5%`), `Weiss-2.0` (`73.5%`), `Stormphrax-1.0.0` (`63.5%`), `Clover-3.1` (`52.75%`), `Seer-2.4.0` (`42.75%`).
- **Highlights:**
  - **Consolidates 23 Patch Releases (`v1.2.1` → `v1.2.23`):** Converged 300M `ArchV2` NNUE + GPU hard-example mining (`+30 Elo`), search/TT/pruning/extension overhaul led by TT `UpperBound` `Move.Null` (`+12.32`), IIR `d>=3` (`+4.39`), `ttCapture` LMR (`+3.43`), GHI repetition TT guard (`+3.21`), Singular NegExt, Shallow Razoring, Check Cap, and 4-table QS `CorrHist` (`+31 Elo`), 15-param search SPSA + `RazorMargin` UCI (`+3.30`), multi-TC time management SPSA (`+3.30`), lockless XOR-checksummed TT & persistent SMP workers (`+6.69` @ 4T), and `+11.85%` zero-search-impact NPS.

### `v1.2.23` (2026-12-02) — Multi-TC SPSA Dynamic Time Management Retune
- **Category:** Time Management / Multi-TC SPSA (Patch Release; Full Notes: [`RELEASE_v1.2.23.md`](RELEASE_v1.2.23.md))
- **Estimated Elo:** **3334 &plusmn; 5** (**`+3.30 ± 5.20` logistic Elo** / **`+4.83 ± 7.61` fastchess nElo** vs `v1.2.22` in 8,000 games, **`89.34%` LOS**)
- **Validation (`v1.2.23` vs `v1.2.22`, 8,000 games at `1+0.01`):** `4038.0 / 8000` (`50.48%`, `2430W / 2354L / 3216D`, `Ptnml(0-2): [253, 829, 1746, 933, 239]`, `0` timeouts).
- **Highlights:**
  - **Multi-TC SPSA Time Management Retune (`TimeManager.cs`, `UciOption.cs`):** Tuned 9 time-management parameters across 200 steps (`9,600` games) cycling `1+0.01`, `3+0.03`, `6+0.06`, and sudden-death `3+0.0` (`TimeMovesToGo: 38→36`, `TimeIncFactor: 73→78`, `TimeHardMultiplier: 181→183`, `TimeScoreDropScale: 131→134`, `TimeFailLowScale: 140→142`).

### `v1.2.22` (2026-12-01) — SPSA 15-Parameter Search Retune & UCI `RazorMargin`
- **Category:** Search / SPSA Tuning (Patch Release; Full Notes: [`RELEASE_v1.2.22.md`](RELEASE_v1.2.22.md))
- **Estimated Elo:** **3331 &plusmn; 5** (**`+3.30 ± 5.62` logistic Elo** / **`+4.47 ± 7.61` fastchess nElo** vs `v1.2.21` in 8,000 games, **`87.53%` LOS**)
- **Validation (`v1.2.22` vs `v1.2.21`, 8,000 games at `1+0.01`):** `4038.0 / 8000` (`50.48%`, `2490W / 2414L / 3096D`, `Ptnml(0-2): [288, 943, 1507, 929, 333]`).
- **Highlights:**
  - **UCI `RazorMargin` Exposure & SPSA Retune (`SearchHeuristics.cs`, `AlphaBetaEngine.cs`, `UciOption.cs`):** Exposed `RazorMargin` as a tunable UCI option and ran a 15-parameter SPSA retune (`v1221_search`, 137 steps / `8,768` games) calibrated to the converged `v1.2.21` NNUE and `v1.2.9–v1.2.16` search heuristics (`NmpBase: 3→4`, `LmpMultiplier: 2→3`, `LmrBase: 83→81`, `LmrDivision: 228→226`, `RazorMargin: 300→301`, etc.).

### `v1.2.21` (2026-12-01) — GPU Hard-Example Mining on Converged `v1.2.20` Base
- **Category:** NNUE / Hard-Example Mining (Patch Release; Full Notes: [`RELEASE_v1.2.21.md`](RELEASE_v1.2.21.md))
- **Estimated Elo:** **3328 &plusmn; 5** (**`+2.35 ± 5.63` logistic Elo** / **`+3.17 ± 7.61` fastchess nElo** vs `v1.2.20` in 8,000 games, **`79.31%` LOS**)
- **Validation (`v1.2.21` vs `v1.2.20`, 8,000 games at `1+0.01`):** `4027.0 / 8000` (`50.34%`, `2477W / 2423L / 3100D`, `Ptnml(0-2): [299, 939, 1492, 949, 321]`).
- **Highlights:**
  - **Fresh GPU Hard-Example Mining on Converged Base (`networks/anak.nnue`):** Mined `250,000` top-1.35% highest-error quiet Stockfish positions from `18.5M` `v2_train_300m` records using `v1.2.20` itself, mixed at `1.70%` into `15M` records, and fine-tuned gently (`lr = 1.5e-5 → 3e-6`).

### `v1.2.20` (2026-12-01) — Extended Pure `v2_train_300m` NNUE Training (Exp 4 Control, 3 Epochs)
- **Category:** NNUE / Extended Training Convergence (Patch Release; Full Notes: [`RELEASE_v1.2.20.md`](RELEASE_v1.2.20.md))
- **Estimated Elo:** **3326 &plusmn; 5** (**`+8.56 ± 5.63` logistic Elo** / **`+11.58 ± 7.61` fastchess nElo** vs `v1.2.19` in 8,000 games, **`99.86%` LOS**)
- **Validation (`v1.2.20` vs `v1.2.19`, 8,000 games at `1+0.01`):** `4098.5 / 8000` (`51.23%`, `2531W / 2334L / 3135D`, `Ptnml(0-2): [277, 925, 1456, 1008, 334]`).
- **Highlights:**
  - **Extended Pure `v2_train_300m` Convergence (`networks/anak.nnue`):** Warm-started from original `v1.2.16` `anak.nnue` and trained 3 full epochs (`900M` updates) on pure `v2_train_300m.v2bin` (`lr = 3e-5 → 5e-6`, `batch_size = 16384`, `wdl = 0.25`), proving the base net was undertrained.

### `v1.2.19` (2026-12-01) — GPU Hard-Example Mined NNUE Fine-Tune (Exp 3, 15M)
- **Category:** NNUE / Hard-Example Mining (Patch Release; Full Notes: [`RELEASE_v1.2.19.md`](RELEASE_v1.2.19.md))
- **Estimated Elo:** **3317 &plusmn; 5** (**`+7.08 ± 5.53` logistic Elo** / **`+9.75 ± 7.61` fastchess nElo** vs `v1.2.18` in 8,000 games, **`99.40%` LOS**)
- **Validation (`v1.2.19` vs `v1.2.18`, 8,000 games at `1+0.01`):** `4081.5 / 8000` (`51.02%`, `2517W / 2354L / 3129D`, `Ptnml(0-2): [285, 862, 1571, 969, 313]`).
- **Highlights:**
  - **GPU Hard-Example Mined NNUE (`networks/anak.nnue`, `mine_hard_examples.cu`):** Mined `250,000` top-1.4% highest-error quiet positions (`|pred_prob - eval_prob| >= 0.22`) from `17.8M` records of `v2_train_300m.v2bin`, mixed at `1.70%` into `15M` records, and warm-start fine-tuned from `v1.2.16` weights.

### `v1.2.18` (2026-12-01) — Multi-Opponent DuckDB Weakness NNUE Fine-Tune (Exp 2, 15M)
- **Category:** NNUE / Multi-Opponent Fine-Tuning (Patch Release; Full Notes: [`RELEASE_v1.2.18.md`](RELEASE_v1.2.18.md))
- **Estimated Elo:** **3310 &plusmn; 5** (**`+7.25 ± 5.52` logistic Elo** / **`+10.01 ± 7.61` fastchess nElo** vs `v1.2.17` in 8,000 games, **`99.50%` LOS**)
- **Validation (`v1.2.18` vs `v1.2.17`, 8,000 games at `1+0.01`):** `4083.5 / 8000` (`51.04%`, `2487W / 2320L / 3193D`, `Ptnml(0-2): [265, 906, 1545, 965, 319]`).
- **Highlights:**
  - **Multi-Opponent Weakness NNUE Fine-Tune (`networks/anak.nnue`):** Warm-started from original `v1.2.16` `anak.nnue` and fine-tuned on 15M positions (`98.26%` `v2_train_300m` + `1.74%` noise-filtered, 1-ply sign-balanced, real-WDL high-disagreement plies across all engine tiers `2000–3400` in `weakness_finder.duckdb` + clean ST9 positions).

### `v1.2.17` (2026-11-30) — Weakness-Guided NNUE Warm-Start Fine-Tune (Exp 1, 3M)
- **Category:** NNUE / Fine-Tuning (Patch Release; Full Notes: [`RELEASE_v1.2.17.md`](RELEASE_v1.2.17.md))
- **Estimated Elo:** **3303 &plusmn; 5** (**`+4.86 ± 5.80` logistic Elo** / **`+6.39 ± 7.61` fastchess nElo** vs `v1.2.16` in 8,000 games, **`95.00%` LOS**)
- **Validation (`v1.2.17` vs `v1.2.16`, 8,000 games at `1+0.01`):** `4056.0 / 8000` (`50.70%`, `2574W / 2462L / 2964D`, `Ptnml(0-2): [334, 896, 1460, 944, 366]`).
- **Highlights:**
  - **Weakness-Guided NNUE Fine-Tune (`networks/anak.nnue`):** Warm-started from `v1.2.16` `anak.nnue` via `--init-nnue` in `train_v2.cu` and fine-tuned 2 epochs on 3M positions (`99.09%` `v2_train_300m` + `0.91%` noise-filtered, 1-ply sign-balanced `weakness_training_st9.epd`).

### `v1.2.16` (2026-11-30) — Store `Move.Null` on TT `UpperBound` (Fail-Low)
- **Category:** Search / Transposition Table & IIR (Patch Release; Full Notes: [`RELEASE_v1.2.16.md`](RELEASE_v1.2.16.md))
- **Estimated Elo:** **3298 &plusmn; 5** (**`+12.32 ± 5.68` logistic Elo** / **`+16.71 ± 7.70` fastchess nElo** vs `v1.2.15` in 7,818 games, **`100.00%` LOS**, SPRT `[0.00, 3.00]` H1 accepted)
- **Validation (`v1.2.16` vs `v1.2.15`, 7,818 games at `1+0.01`):** `4047.5 / 7818` (`51.77%`, `2507W / 2230L / 3081D`, `Ptnml(0-2): [265, 861, 1453, 992, 338]`).
- **Highlights:**
  - **TT `UpperBound` Move Preservation (`AlphaBetaEngine.cs`):** Passes `Move.Null` when storing `UpperBound` (fail-low) TT entries, preventing bogus fail-low moves from overwriting existing TT moves or suppressing IIR on ALL-nodes.

### `v1.2.15` (2026-11-30) — Extend Late Move Pruning (LMP) to `depth <= 4`
- **Category:** Search / Late Move Pruning (Patch Release; Full Notes: [`RELEASE_v1.2.15.md`](RELEASE_v1.2.15.md))
- **Estimated Elo:** **3286 &plusmn; 5** (`+0.87 ± 5.73` logistic Elo / `+1.15 ± 7.61` fastchess nElo vs `v1.2.14` in 8,000 games, `61.69%` LOS)
- **Validation (`v1.2.15` vs `v1.2.14`, 8,000 games at `1+0.01`):** `4010.0 / 8000` (`50.12%`, `2547W / 2527L / 2926D`, `Ptnml(0-2): [334, 912, 1493, 922, 339]`).
- **Highlights:**
  - **Extend LMP to `depth <= 4` (`AlphaBetaEngine.cs`):** Applies improving-aware Late Move Pruning up to `depth <= 4` (previously `depth <= 3`).

### `v1.2.14` (2026-11-30) — Internal Iterative Reductions at `depth >= 3`
- **Category:** Search / Internal Iterative Reductions (Patch Release; Full Notes: [`RELEASE_v1.2.14.md`](RELEASE_v1.2.14.md))
- **Estimated Elo:** **3285 &plusmn; 5** (`+4.39 ± 5.79` logistic Elo / `+5.77 ± 7.61` fastchess nElo vs `v1.2.13` in 8,000 games, `93.13%` LOS)
- **Validation (`v1.2.14` vs `v1.2.13`, 8,000 games at `1+0.01`):** `4050.5 / 8000` (`50.63%`, `2610W / 2509L / 2881D`, `Ptnml(0-2): [346, 871, 1472, 958, 353]`).
- **Highlights:**
  - **IIR at `depth >= 3` (`AlphaBetaEngine.cs`):** Lowers the Internal Iterative Reductions trigger from `depth >= 4` to `depth >= 3` when `ttMove.IsNull`.

### `v1.2.13` (2026-11-30) — Check Extension Ply Cap
- **Category:** Search / Check Extensions (Patch Release; Full Notes: [`RELEASE_v1.2.13.md`](RELEASE_v1.2.13.md))
- **Estimated Elo:** **3281 &plusmn; 5** (`+1.78 ± 5.35` logistic Elo / `+2.54 ± 7.61` fastchess nElo vs `v1.2.12` in 8,000 games, `74.31%` LOS)
- **Validation (`v1.2.13` vs `v1.2.12`, 8,000 games at `1+0.01`):** `4020.5 / 8000` (`50.26%`, `2541W / 2500L / 2959D`, `Ptnml(0-2): [271, 867, 1683, 908, 271]`).
- **Highlights:**
  - **Check Extension Ply Cap (`AlphaBetaEngine.cs`):** Caps check extensions at `ply < 2 * _rootDepth` to prevent tree explosions in deep checking sequences.

### `v1.2.12` (2026-11-30) — Singular Negative Extensions
- **Category:** Search / Singular Extensions (Patch Release; Full Notes: [`RELEASE_v1.2.12.md`](RELEASE_v1.2.12.md))
- **Estimated Elo:** **3279 &plusmn; 5** (`+2.17 ± 5.64` logistic Elo / `+2.93 ± 7.61` fastchess nElo vs `v1.2.11` in 8,000 games, `77.48%` LOS)
- **Validation (`v1.2.12` vs `v1.2.11`, 8,000 games at `1+0.01`):** `4025.0 / 8000` (`50.31%`, `2540W / 2490L / 2970D`, `Ptnml(0-2): [325, 882, 1524, 956, 313]`).
- **Highlights:**
  - **Singular Negative Extensions (`AlphaBetaEngine.cs`):** Reduces non-singular TT moves by `-1` ply (`singularExtension = -1`) when `sScore >= singularBeta` and `ttScore >= beta`.

### `v1.2.11` (2026-11-30) — `ttCapture` +1 Late Move Reduction
- **Category:** Search / Late Move Reductions (Patch Release; Full Notes: [`RELEASE_v1.2.11.md`](RELEASE_v1.2.11.md))
- **Estimated Elo:** **3277 &plusmn; 5** (`+3.43 ± 5.74` logistic Elo / `+4.55 ± 7.61` fastchess nElo vs `v1.2.10` in 8,000 games, `87.93%` LOS)
- **Validation (`v1.2.11` vs `v1.2.10`, 8,000 games at `1+0.01`):** `4039.5 / 8000` (`50.49%`, `2584W / 2505L / 2911D`, `Ptnml(0-2): [341, 853, 1551, 896, 359]`).
- **Highlights:**
  - **`ttCapture` LMR (`AlphaBetaEngine.cs`):** Adds `+1` ply LMR to late quiet moves when the transposition table move is a capture (`!ttMove.IsNull && ttMove.IsCapture`).

### `v1.2.10` (2026-11-30) — Shallow Razoring (`depth <= 2`)
- **Category:** Search / Shallow Pruning (Patch Release; Full Notes: [`RELEASE_v1.2.10.md`](RELEASE_v1.2.10.md))
- **Estimated Elo:** **3274 &plusmn; 5** (`+1.82 ± 5.69` logistic Elo / `+3.72 ± 5.38` normalized Elo vs `v1.2.9` in 8,000 games, `73.50%` LOS)
- **Validation (`v1.2.10` vs `v1.2.9`, 8,000 games at `1+0.01`):** `4021.0 / 8000` (`50.26%`, `2542W / 2500L / 2958D`, `Ptnml(0-2): [329, 884, 1547, 896, 344]`).
- **Highlights:**
  - **Shallow Razoring (`AlphaBetaEngine.cs`):** At `depth <= 2` on non-PV, non-check nodes where `eval + 300 * depth < alpha`, verifies via `QuiescenceSearch` and returns early on fail-low (`razorScore <= alpha`).

### `v1.2.9` (2026-11-29) — QS Clock Polling, Depth-3 Guard, Aspiration PV Sync & Syzygy TT Ply Normalization
- **Category:** Search Correctness / Time Safety / UCI Compliance (Patch Release; Full Notes: [`RELEASE_v1.2.9.md`](RELEASE_v1.2.9.md))
- **Estimated Elo:** **3272 &plusmn; 5** (`+0.39 ± 5.80` logistic Elo / `+1.94 ± 5.38` normalized Elo vs `v1.2.8` in 8,000 games; `0` PV warnings vs `1,034` in `v1.2.8`, `0` timeouts)
- **Validation (`v1.2.9` vs `v1.2.8`, 8,000 games at `1+0.01`):** `4004.5 / 8000` (`50.06%`, `2606W / 2597L / 2797D`, `55.25%` LOS, `Ptnml(0-2): [342, 912, 1521, 845, 380]`).
- **Highlights:**
  - **QS Clock Polling (`QuiescenceSearch.cs`):** Polls `_engine.IsTimeUp()` on `TimeManager.CheckMask` inside deep QS subtrees to prevent low-time overruns.
  - **Minimum-Depth Guard & Aspiration PV Sync (`AlphaBetaEngine.cs`):** Guards against exiting iterative deepening at `depth <= 4` while ≥ 30% hard time remains, and synchronizes UCI `info ... pv` on root aspiration fail-high timeout (`1,034 → 0` PV mismatch warnings).
  - **Syzygy TT Ply Normalization (`TTEntry.cs`):** Normalizes `±(20000 - ply)` Syzygy TB scores in `ScoreToTt` / `ScoreFromTt` via `TbBound = 19000`.

### `v1.2.8` (2026-11-27) — Full Multi-Table `CorrectionHistory` in QuiescenceSearch & SearchRoot
- **Category:** Search / Static Eval Correction (Patch Release; Full Notes: [`RELEASE_v1.2.8.md`](RELEASE_v1.2.8.md))
- **Estimated Elo:** **3271 &plusmn; 5** (`+1.39 ± 5.81` logistic Elo / `+1.82 ± 7.61` fastchess nElo vs `v1.2.7` in 8,000 games)
- **Validation (`v1.2.8` vs `v1.2.7`, 8,000 games at `1+0.01`):** `4016.0 / 8000` (`50.20%`, `2588W / 2556L / 2856D`, `68.03%` LOS, `Ptnml(0-2): [346, 911, 1476, 899, 368]`).
- **Highlights:**
  - **Unified Multi-Table `CorrectionHistory` (`QuiescenceSearch.cs`, `AlphaBetaEngine.cs`):** Upgrades `QuiescenceSearch` stand-pat and `SearchRoot` static evaluation from the pawn-only `GetAdjustedEval(sideToMove, pawnKey, rawEval)` overload to the full 4-table `GetAdjustedEval(in board, prev1Piece, prev1To, rawEval)` (pawn + white/black non-pawn + continuation correction), threading `(movedPiece, move.To)` from `AlphaBeta` into `QuiescenceSearch` and across QS capture plies.

### `v1.2.7` (2026-11-27) — GHI / 2nd-Occurrence Repetition TT-Cutoff Guard
- **Category:** Search Correctness / Endgame (Patch Release; Full Notes: [`RELEASE_v1.2.7.md`](RELEASE_v1.2.7.md))
- **Estimated Elo:** **3270 &plusmn; 5** (`+3.21 ± 5.65` logistic Elo / `+4.33 ± 7.61` fastchess nElo vs `v1.2.6` in 8,000 games)
- **Validation (`v1.2.7` vs `v1.2.6`, 8,000 games at `1+0.01`):** `4037.0 / 8000` (`50.46%`, `2605W / 2531L / 2864D`, `86.74%` LOS, `Ptnml(0-2): [322, 859, 1586, 889, 344]`).
- **Highlights:**
  - **2nd-Occurrence Repetition TT Guard (`Board.cs`, `AlphaBetaEngine.cs`, `QuiescenceSearch.cs`):** Reports prior game-history occurrences (`hasPriorOccurrence`) in a single pass of `Board.IsRepetition(searchPly, out bool hasPriorOccurrence)` and disables direct TT score cutoffs (while retaining TT move ordering) on 2nd-occurrence positions where Graph History Interaction (GHI) can mask 3-fold repetition draws or false wins.

### `v1.2.6` (2026-11-27) — Bullet Soft-Limit Contraction Fix & `Move Overhead` UCI Option
- **Category:** Time Management / UCI Compliance (Patch Release; Full Notes: [`RELEASE_v1.2.6.md`](RELEASE_v1.2.6.md))
- **Estimated Elo:** **3267 &plusmn; 5** (`+2.17 ± 5.62` logistic Elo / `+2.94 ± 7.61` fastchess nElo vs `v1.2.5` in 8,000 games)
- **Validation (`v1.2.6` vs `v1.2.5`, 8,000 games at `1+0.01`):** `4025.0 / 8000` (`50.31%`, `2603W / 2553L / 2844D`, `77.57%` LOS, `Ptnml(0-2): [305, 884, 1620, 838, 353]`).
- **Highlights:**
  - **Bullet Soft-Limit Contraction Fix (`TimeManager.cs`):** Removes the unintended `0.90 × allocated` contraction when `remainingTime < 2000` (`hardMultiplier = 1.5f` combined with `TimeSoftHardRatio = 60%`), preserving full `allocated` soft limits while retaining 20% fail-low headroom (`0.80 × _hardLimitMs`).
  - **UCI `Move Overhead` Option (`UciOption.cs`, `UciEngineAdapter.cs`, `TimeManager.cs`):** Exposes `Move Overhead` (`spin`, default `40`, min `0`, max `5000` ms) wired to `TimeManager.MoveOverheadMs` for `movetime` and clock safety lag.

### `v1.2.5` (2026-11-27) — Root Syzygy WDL Draw Filter & Zero-HalfmoveClock In-Tree Probing
- **Category:** Endgame / Syzygy Optimization (Patch Release; Full Notes: [`RELEASE_v1.2.5.md`](RELEASE_v1.2.5.md))
- **Estimated Elo:** **3265 &plusmn; 5** (`-1.39 ± 5.55` logistic Elo / `-1.91 ± 7.61` fastchess nElo vs `v1.2.4` in 8,000 games — within error margin)
- **Validation (`v1.2.5` vs `v1.2.4`, 8,000 games at `1+0.01`):** `3984.0 / 8000` (`49.80%`, `2586W / 2618L / 2796D`), `-1.39 ± 5.55` logistic Elo (**+0 Elo** within error margin); Tier 1: `129.5 / 250` (`51.80%`, `+12.51 ± 35.93` Elo).
- **Highlights:**
  - **Zero-HalfmoveClock In-Tree Syzygy Gating (`AlphaBetaEngine.cs`):** Eliminates 7×–32× disk I/O NPS collapses on reversible `<= 5`-piece endgame plies while preserving exact 50-move WDL semantics.
  - **Root Syzygy WDL Draw Filter (`AlphaBetaEngine.cs`):** Prunes losing root blunders in drawn `<= MaxPieces` tablebase endgames (`bestWdl <= 0`) without constraining winning conversions.

### `v1.2.4` (2026-11-27) — Quiescence Search Time-Up TT Corruption Fix & Exact QS Node Accounting
- **Category:** Bugfix / Search Correctness (Patch Release; Full Notes: [`RELEASE_v1.2.4.md`](RELEASE_v1.2.4.md))
- **Estimated Elo:** **3265 &plusmn; 5** (`+1.22 ± 5.69` logistic Elo / `+1.63 ± 7.61` fastchess nElo vs `v1.2.3` in 8,000 games)
- **Validation (`v1.2.4` vs `v1.2.3`, 8,000 games at `1+0.01`):** `4014.0 / 8000` (`50.18%`, `2585W / 2557L / 2858D`, `66.24%` LOS, `Ptnml(0-2): [335, 868, 1578, 872, 347]`).
- **Highlights:**
  - **QS Abort TT Poisoning Fix (`QuiescenceSearch.cs`, `AlphaBetaEngine.cs`):** Latches `_stopped = true` inside `IsTimeUp()` and unwinds `QuiescenceSearch` via `_aborted` without writing partial or `0 >= beta` poisoned entries into the persistent Transposition Table, eliminating the exact `0.00` evaluation blunders identified by the Weakness Finder.
  - **Single-Counted QS Nodes (`QuiescenceSearch.cs`, `AlphaBetaTests.cs`):** Eliminates the duplicate `++_qsNodes` increment per quiescence move while maintaining 100% bit-identical fixed-depth `BestMove` and `ScoreCp`.

### `v1.2.3` (2026-11-26) — Lockless TT, Persistent SMP Workers & 1024-Thread / 4TB Hash Scaling
- **Category:** Multi-Threading / Scalability (Patch Release; Full Notes: [`RELEASE_v1.2.3.md`](RELEASE_v1.2.3.md))
- **Estimated Elo:** **3264 &plusmn; 5** (1T: `+0.43 ± 5.70` logistic / **+0 Elo** vs `v1.2.2`) | **`+6.69 ± 5.47` logistic Elo at `Threads=4`** (`99.18%` LOS)
- **Validation:**
  - **4T (`v1.2.3` vs `v1.2.2`, 8,000 games at `1+0.01`):** `4077.0 / 8000` (`50.96%`, `2525W / 2371L / 3104D`), **`+6.69 ± 5.47` logistic Elo** (`+9.32 ± 7.61` fastchess nElo, `99.18%` LOS, `0` timeouts vs `9`).
  - **1T (`v1.2.3` vs `v1.2.2`, 8,000 games at `1+0.01`):** `4005.0 / 8000` (`50.06%`, `2643W / 2633L / 2724D`), `+0.43 ± 5.70` logistic Elo (**+0 Elo** within error margin).
- **Highlights:**
  - **Lockless XOR-Checksummed TT (`TranspositionTable.cs`, `TTEntry.cs`):** 32-bit word-aligned `TTRawSlot` prevents torn TT reads/writes across 1024 threads and unaligned 64-bit faults on ARM64.
  - **Persistent SMP Workers & `ClearThreads` (`AlphaBetaEngine.cs`, `TranspositionTable.cs`):** Persistent `AutoResetEvent` worker threads, `ClearThreads`-gated `ParallelClear` (`Threads > 1` & `Hash > 256 MB`), `TryProbeWdlNoCount` per-worker `TbHits`, `PonderHit()`, and `1024` threads / `4 TB` hash UCI limits.

### `v1.2.2` (2026-11-25) — Zero-Search-Impact NNUE, Core, QS & Search NPS Optimizations (+11.85% NPS)
- **Category:** Performance / Throughput (Patch Release; Full Notes: [`RELEASE_v1.2.2.md`](RELEASE_v1.2.2.md))
- **Estimated Elo:** **3264 &plusmn; 5** (+0 Elo vs `v1.2.0` — within error margin in 8,000 games)
- **Validation (`v1.2.2` vs `v1.2.0`, 8,000 games at `1+0.01`):** `4030.5 / 8000` (`50.38%`, `2675W / 2614L / 2711D`), `+0.83 ± 5.38` nElo / `+2.65 ± 6.19` logistic Elo (**+0 Elo** within error margin).
- **Highlights:**
  - **+11.85% NPS Throughput (`e50a623`):** Zero-search-impact optimizations across NNUE (`MultiTierNnueEvaluator.cs`, `NnueAccumulator.cs`, `NnueInference.cs`), Core (`Bitboard.cs`, `Board.cs`, `SEE.cs`), and Search/QS (`AlphaBetaEngine.cs`, `MovePicker.cs`, `QuiescenceSearch.cs`, `TranspositionTable.cs`).

### `v1.2.1` (2026-11-24) — Multi-Threaded `NnuePath` Reload Fix
- **Category:** Bugfix (Patch Release; Full Notes: [`RELEASE_v1.2.1.md`](RELEASE_v1.2.1.md))
- **Highlights:**
  - **Fixed `AccessViolationException` in `NnueFinnyTable.EnsureInitialized` (`MultiTierNnueEvaluator.cs`):** Worker evaluator instances previously copied `_weights` by value during `CreateWorkerInstance()`. Sending `setoption name NnuePath` after `Threads > 1` disposed the old `NnueWeights` native memory on the parent while helper threads (`RunHelperSearch`) still held the freed reference. Worker evaluators now read `CurrentWeights`, `UseNnue`, `NnueDirectory`, `Tablebase`, and `Routing` from their parent evaluator, and old weights are disposed only after the volatile reference is swapped.
  - **Regression Tests (`NnueV2Tests.cs`, `AlphaBetaTests.cs`):** Added unit and UCI multi-threaded (`Threads=4`) regression tests covering `NnuePath` reloads after worker creation.

### `v1.2.0` (2026-11-24) — Milestone Release (`ArchV2` Pairwise-1024 INT16 NNUE, Finny Tables & `v1.1.0` → `v1.2.0` Consolidation)
- **Category:** Major Milestone Release (Full Notes: [`RELEASE_v1.2.0.md`](RELEASE_v1.2.0.md))
- **Estimated Elo:** **3264 &plusmn; 18** (Ordo CCRL-anchored; **+87.6 Elo** over `v1.1.22`, **+299 Elo** cumulative chained gain since `v1.1.0`)
- **Validation:**
  - **ArchV2 NNUE + Finny Tables (`v1.2.0-candidate` vs `v1.1.22`, SPRT `[0.0, 3.0]` H1 accepted):** **`+81.69 ± 17.07` logistic Elo** (`+102.08 ± 19.05` fastchess nElo, `100.00% LOS`, `644W / 348L / 290D`, `61.54%`, `LLR = +2.95` in `1,282` games at `1+0.01`).
  - **SPSA `--batch corr` Tuning (`v1.2.0` vs `v1.2.0-candidate`, 8,000 games at `1+0.01`):** **`+5.91 ± 5.72` logistic Elo** (`+7.86 ± 7.61` fastchess nElo, `97.85% LOS`, `2,663W / 2,527L / 2,810D`, `50.85%`).
- **Highlights:**
  - **ArchV2 (`0x0004`) Pairwise-1024 INT16 NNUE:** Single unified `(768 × 32 HM) -> 1024×2 -> Pairwise-Mul(1024) -> 8 Material-Phase Output Buckets` INT16 network (`QA=255`, `QB=64`, `V2OutputScale=200`), fixing horizontal mirroring, INT8 SCReLU dead-zoning, double-blended WDL loss, perspective antisymmetry clamping, and 6-expert MoE cliffs.
  - **Finny Tables & Legacy v1 Removal:** Added per-worker `[2 × 32]` king-bucket accumulator cache (`NnueFinnyTable.cs`) and completely removed legacy v1/MoE code and 6 legacy `.nnue` files so `v1.2.0` cleanly supports only `ArchV2` (`anak.nnue`).
  - **Native RTX 4090 CUDA Trainer & C++20 Binpack Pipeline:** Added `training/cuda_v2/train_v2.cu` (`2.34M pos/s`, Factorized FT folded at export, GPU EMA `0.999`) and `training/cpp_binpack/sf_binpack_to_v2.cpp` (`4.1M pos/s` round-robin binpack unpacker).
  - **SPSA `CorrectionHistory` Retuning:** Tuned `TunedCorrHistDivisor` (`2028 -> 2031`) and `TunedCorrHistMax` (`110 -> 126`) for `ArchV2`'s cleaner eval scale (`+5.91 ± 5.72` logistic Elo over 8,000 games).
  - **Consolidates 22 Patch Releases Since `v1.1.0` (`+211 Elo` before `v1.2.0` NNUE):** History bonus scaling (`+99.80 Elo`), multi-component `CorrectionHistory` (`+38.81 Elo`), node-fraction time scaling (`+22.79 Elo`), Lazy SMP overhaul (`+10.33 Elo` at 4T), root `StaticEval` & SEE/TT/singular/TimeManager fixes, AVX-512BW/NEON SIMD + sparse NNZ matmul + bulk pawn movegen, 50-move drawishness scaling, and ProbCut.

### `v1.1.22` (2026-11-23) — ProbCut Tactical Pruning
- **Category:** Search Pruning (Patch Release)
- **Estimated Elo:** **3176 &plusmn; 5** (`+1.48 ± 5.39` logistic Elo / `+2.09 ± 7.61` fastchess nElo over `v1.1.21` in 8,000 games at `1+0.01`: `2600W / 2566L / 2834D`, `50.21%`, `70.43% LOS`; 500-game MTC check at `3+0.03`: `242.5/500`, `48.50%`, `+6.78 ± 21.55` nElo / `-10.43 ± 21.76` logistic Elo)
- **Highlights:**
  - **ProbCut (`AlphaBetaEngine.cs`):** At non-PV, non-check nodes with `depth >= 5`, tests SEE-filtered legal captures/promotions against `probCutBeta = beta + 180` via QSearch followed by a `depth - 4` verification search, storing a lower-bound TT entry and pruning early on fail-high.

### `v1.1.21` (2026-11-21) — Lazy SMP Overhaul + Node Limit, 50-Move Mate Precedence & Syzygy Fixes
- **Category:** Multi-Threading (SMP) & Correctness (Patch Release)
- **Estimated Elo:** **3174 &plusmn; 5** (1T) / **`+10.33 ± 7.51` logistic Elo (`+14.40 ± 10.46` nElo) at `Threads=4`** over `v1.1.20` in 4,240 games at `1+0.01`: `1376W / 1250L / 1614D`, `51.49%`, `99.65% LOS`
- **Highlights:**
  - **Lazy SMP Overhaul (`AlphaBetaEngine.cs`) — `+10.33 ± 7.51` logistic Elo (`Threads=4`, 4,240 games):** Added Stockfish-style helper depth-skip diversity (`(currentDepth + Id) & 3 == 0` at `depth >= 4`), per-helper aspiration windows, and `SelectBestThread` weighted voting across all completed workers (preferring shortest mate scores).
  - **Mid-Search Node Limit & QS Node Accounting (`AlphaBetaEngine.cs`, `QuiescenceSearch.cs`) — Bundled Fix:** Enforced `_nodeLimit` inside the periodic `CheckMask` check and included QS nodes in `GetTotalNodes()`.
  - **50-Move Mate Precedence & `_gamePly` Balance (`AlphaBetaEngine.cs`, `Board.cs`) — Bundled Fix:** Verified at least one legal move before declaring a 50-move draw when in check, kept `_gamePly` balanced past 1024 plies, and started repetition scans at `_gamePly - 5`.
  - **Syzygy `tbScore` & `TbHits` (`AlphaBetaEngine.cs`) — Bundled Fix:** Lowered Syzygy WDL win/loss score to `±(20000 - ply)` (below `TTEntry.MateBound`) and tracked `TbHits` in `SearchStatistics`.

### `v1.1.20` (2026-11-21) — Bitboard Bulk Pawn Move Generation & `ExpertRouting` Fast-Path
- **Category:** Move Generation & Topology Throughput (Patch Release)
- **Estimated Elo:** **3174 &plusmn; 5** (`+3.13 ± 5.86` logistic Elo / `+4.06 ± 7.61` fastchess nElo over `v1.1.19` in 8,000 games at `1+0.01`: `2643W / 2571L / 2786D`, `50.45%`, `85.22% LOS`)
- **Highlights:**
  - **Bitboard Bulk Pawn Move Generation (`MoveGenerator.cs`) & `ExpertRouting.IsDefaultOrder` Fast-Path (`ExpertRouting.cs`, `PawnTopology.cs`) — `+3.13 ± 5.86` logistic Elo (8,000 games, `+3%–5%` `bench 12` NPS):** Split pawns into `unpinnedNot7`, `pinnedNot7`, and `pawnsOn7` to compute unpinned pawn pushes and captures in parallel via bitboard shifts, and added a branch-direct fast-path for default `"EQIA"` topology routing.

### `v1.1.19` (2026-11-21) — 50-Move Rule (`HalfmoveClock`) Drawishness Scaling
- **Category:** Evaluation (Patch Release)
- **Estimated Elo:** **3171 &plusmn; 5** (`+4.52 ± 5.77` logistic Elo / `+5.96 ± 7.61` fastchess nElo over `v1.1.18` in 8,000 games at `1+0.01`: `2613W / 2509L / 2878D`, `50.65%`, `93.75% LOS`)
- **Highlights:**
  - **50-Move Drawishness Scaling (`MultiTierNnueEvaluator.cs`, `ZanakNnueEvaluator.cs`) — `+4.52 ± 5.77` logistic Elo (8,000 games):** Scaled leaf NNUE scores linearly by `(200 - HalfmoveClock) / 200` (clamped at 0) to dampen fortress shuffling and avoidable 50-move draws.

### `v1.1.18` (2026-11-21) — AVX-512BW / NEON SIMD, Aligned Native Accumulator Stack & Zero-Copy Null Moves
- **Category:** NNUE Architecture & SIMD Throughput (Patch Release — 100% Bit-Exact)
- **Estimated Elo:** **3166 &plusmn; 5** (`+1%–2.5%` on warm `bench 12` Positions 3–5 at exact `1,103,885` nodes; `409/409` unit tests passing)
- **Highlights:**
  - **AVX-512BW & `Vector128` SIMD Paths (`NnueInference.cs`, `NnueAccumulator.cs`) — 100% Bit-Exact:** Added 512-bit `Avx512BW` paths to `ActivateFeatures`, `AddFeature`, `SubAddFeature`, `SubSubAddFeature`, and `SubSubAddAddFeature` (plus `Vector128` NEON path in `ActivateFeatures`).
  - **64-Byte Aligned Native Accumulator Stack (`MultiTierNnueEvaluator.cs`) — 100% Bit-Exact:** Replaced fixed-size managed `short[256 * 512]` arrays with `NativeMemory.AlignedAlloc(..., 64)` sized dynamically to `HiddenDim`, eliminating per-move `fixed` pinning.
  - **Zero-Copy `PushNullMove` (`MultiTierNnueEvaluator.cs`) — 100% Bit-Exact:** Added `_stackSlot` indirection so `PushNullMove` shares the parent's immutable accumulator slot instead of copying 2 KB.

### `v1.1.17` (2026-11-21) — Sparse `NNZ` Transposed NNUE L1 Matmul
- **Category:** NNUE Inference Throughput (Patch Release — 100% Bit-Exact)
- **Estimated Elo:** **3166 &plusmn; 5** (`+4.1%` `bench 12` NPS over `v1.1.16`: `709,437` vs `680,150–682,674` nps at exact `1,103,885` nodes; `409/409` unit tests passing)
- **Highlights:**
  - **Sparse `NNZ` Transposed L1 Matmul (`NnueWeights.cs`, `NnueInference.cs`) — `+4.1%` `bench 12` NPS, 100% Bit-Exact:** Transposed `HiddenWeights` at load time to `(inputDim / 4, l1Dim, 4)`, collected non-zero `uint` SCReLU activation chunks via `Avx.MoveMask`, and accumulated only non-zero chunks across all 64 L1 neurons in parallel (AVX-512BW / AVX-VNNI / AVX2), eliminating horizontal reductions.

### `v1.1.16` (2026-11-21) — `MagicBitboards` PextEntry, `Board`/`MoveList` & History NPS
- **Category:** Core / Search Throughput (Patch Release — 100% Node-Equivalent)
- **Estimated Elo:** **3166 &plusmn; 5** (`+0.5%` to `+1.1%` `bench 12` NPS over `v1.1.15`: `680,570–688,636` vs `679,732–680,990` nps at exact `1,103,885` nodes; `409/409` unit tests passing)
- **Highlights:**
  - **16-Byte `PextEntry` & 32-Byte Aligned `MagicEntry` (`MagicBitboards.cs`) — 100% Node-Equivalent:** Pinned `_bishopTable`/`_rookTable` and packed BMI2 masks with direct `ulong*` pointers into 16-byte `PextEntry` structs (plus 32-byte `MagicEntry` fallback).
  - **Core `Board`/`MoveList`/Castling Micro-Optimizations (`Board.cs`, `MoveList.cs`, `MoveGenerator.cs`, `Piece.cs`, `Square.cs`, `Color.cs`) — 100% Node-Equivalent:** Added `[SkipLocalsInit]` to `Board`, `Unsafe.Add` for `_mailbox` and `MoveList._buffer`, guarded castling Zobrist updates, fast-pathed `Board.IsLegal` castling checks, reused `unsafeForKing` for castling in `MoveGenerator`, and added `[AggressiveInlining]` to core extensions.
  - **`MovePicker`, `QuiescenceSearch` & `short[]` History Tables (`MovePicker.cs`, `QuiescenceSearch.cs`, `HistoryTable.cs`, `CaptureHistory.cs`, `AlphaBetaEngine.cs`) — 100% Node-Equivalent:** Passed `inCheck` into `MovePicker` to eliminate redundant `IsInCheck()` calls, relaxed `QuiescenceSearch` inner clock poll to `& 511`, and halved `HistoryTable`/`CaptureHistory` footprint from `int[]` to `short[]`.

### `v1.1.15` (2026-11-21) — Core Movegen, SEE & `GivesCheck` NPS Optimizations
- **Category:** Core / Search Throughput (Patch Release — 100% Node-Equivalent)
- **Estimated Elo:** **3166 &plusmn; 5** (`+1.3%` `bench 12` NPS over `v1.1.14`: `680,990–682,674` vs `672,280–673,511` nps at exact `1,103,885` nodes; `409/409` unit tests passing)
- **Highlights:**
  - **Incremental Quiet Generation in `MovePicker` (`MovePicker.cs`) — 100% Node-Equivalent:** Wired `MoveGenerator.GenerateLegalQuiets` into `MovePicker.EnsureAllMovesGenerated` when captures are already generated, eliminating `_playedGoodCaptures` and redundant capture regeneration.
  - **Ray-Mask Pre-Filtering & `blsi` SEE (`Bitboard.cs`, `MoveGenerator.cs`, `Board.cs`, `SEE.cs`) — 100% Node-Equivalent:** Added precomputed `Bitboard.BishopRays`/`RookRays` guards before magic lookups in checker/pinner/attack/SEE paths and switched `SEE.GetLeastValuableAttackerBit` to `blsi` (`subset & (0UL - subset)`).
  - **`Board.GivesCheck` Zero-Magic Direct Check & Quiet SEE Short-Circuit (`Board.cs`, `AlphaBetaEngine.cs`) — `+1.3%` `bench 12` NPS, 100% Node-Equivalent:** Replaced direct slider magic lookups in `GivesCheck` with `BishopRays`/`RookRays` + `Between`, guarded discovered-check lookups with ray masks, and flipped quiet SEE pruning to check `HasPositiveOrEqualSee` before `GivesCheckCached`.

### `v1.1.14` (2026-11-21) — Smooth Best-Move Node-Fraction Soft-Limit Time Scaling
- **Category:** Time Management (Patch Release)
- **Estimated Elo:** **3166 &plusmn; 5** (`+22.79 ± 5.38` logistic Elo / `+32.34 ± 7.61` fastchess nElo over `v1.1.13` in 8,000 games at `1+0.01`: `2876W / 2352L / 2772D`, `53.27%`, `100.00% LOS`)
- **Highlights:**
  - **Best-Move Node-Fraction Time Scaling (`AlphaBetaEngine.cs`) — `+22.79 ± 5.38` logistic Elo (8,000 games):** Tracks `_rootMoveNodes` per root move and smoothly scales `targetTime` at `depth >= 6` by `Math.Clamp((1.5 - bestMoveFraction) * 1.35, 0.55, 1.65)` (clamped below `HardLimitMs - 1`).

### `v1.1.13` (2026-11-21) — Fast Single-Legal-Move Time Cap
- **Category:** Time Management (Patch Release)
- **Estimated Elo:** **3143 &plusmn; 5** (`+4.43 ± 5.09` logistic Elo / `+6.62 ± 7.61` fastchess nElo over `v1.1.12` in 8,000 games at `1+0.01`: `2686W / 2584L / 2730D`, `50.64%`, `95.59% LOS`)
- **Highlights:**
  - **Single-Legal-Move Time Cap (`AlphaBetaEngine.cs`, `TimeManager.cs`) — `+4.43 ± 5.09` logistic Elo (8,000 games):** Added `TimeManager.CapForSingleMove(maxSoftMs: 5, maxHardMs: 10)` when `legalMoves.Count == 1` in timed searches, banking clock time on forced moves.

### `v1.1.12` (2026-11-21) — Multi-Component `CorrectionHistory` & Tactical Filtering
- **Category:** Evaluation / Correction History (Patch Release)
- **Estimated Elo:** **3139 &plusmn; 6** (`+38.81 ± 6.02` logistic Elo / `+49.54 ± 7.61` fastchess nElo over `v1.1.11` in 8,000 games at `1+0.01`: `3084W / 2194L / 2722D`, `55.56%`, `100.00% LOS`)
- **Highlights:**
  - **Tactical Filtering & Multi-Table `CorrectionHistory` (`CorrectionHistory.cs`, `AlphaBetaEngine.cs`, `Board.cs`, `Zobrist.cs`) — `+38.81 ± 6.02` logistic Elo (8,000 games):** Skipped `CorrectionHistory.Update` on capture/promotion cutoff and best moves, and added incrementally maintained White/Black Non-Pawn Correction History plus 1-ply Continuation Correction History (`[side, prev1Piece, prev1To]`) blended into `GetAdjustedEval`.

### `v1.1.11` (2026-11-21) — Aspiration Fail-High Move Preservation & Delta Optimization
- **Category:** Search / Aspiration Windows (Patch Release)
- **Estimated Elo:** **3100 &plusmn; 5** (`+2.82 ± 5.70` logistic Elo / `+3.28 ± 5.38` nElo over `v1.1.10` in 8,000 games at `1+0.01`: `2677W / 2612L / 2711D`, `50.41%`, `83.42% LOS`)
- **Highlights:**
  - **Aspiration Fail-High Handling (`AlphaBetaEngine.cs`) — `+2.82 ± 5.70` logistic Elo (8,000 games):** Saves `bestMove = iterBestMove` immediately on root fail-high so timeouts during re-search preserve the better move, widens directly to `InfiniteValue` once `delta > 500`, and reduces re-search depth by `failHighCount`.

### `v1.1.10` (2026-11-21) — Deeper / Shallower LMR Re-Search (`doDeeperSearch` / `doShallowerSearch`)
- **Category:** Search / Late Move Reductions (Patch Release)
- **Estimated Elo:** **3097 &plusmn; 6** (`+2.87 ± 5.96` logistic Elo / `+3.66 ± 7.61` nElo over `v1.1.9` in 8,000 games at `1+0.01`: `2689W / 2623L / 2688D`, `50.41%`, `82.71% LOS`)
- **Highlights:**
  - **Deeper / Shallower LMR Re-Search (`AlphaBetaEngine.cs`) — `+2.87 ± 5.96` logistic Elo (8,000 games):** On LMR fail-high, adjusts `reSearchDepth` by `+1` when `score > bestScore + 50 + 2 * nextDepth` and `-1` when `score < bestScore + nextDepth`.

### `v1.1.9` (2026-11-21) — Continuous History-Scaled LMR
- **Category:** Search / Late Move Reductions (Patch Release)
- **Estimated Elo:** **3094 &plusmn; 6** (`+1.52 ± 5.91` logistic Elo / `+1.96 ± 7.61` nElo over `v1.1.8` in 8,000 games at `1+0.01`: `2731W / 2696L / 2573D`, `50.22%`, `69.29% LOS`)
- **Highlights:**
  - **Continuous History-Scaled LMR (`AlphaBetaEngine.cs`) — `+1.52 ± 5.91` logistic Elo (8,000 games):** Replaced binary `±1` LMR thresholds (`HistoryThreshold`, `ConthistReward`/`ConthistPenalty`) with proportional scaling `r -= (hist + conthist1 + conthist2) / 8192`.

### `v1.1.8` (2026-11-20) — History Bonus Scaling Overhaul & `Board.IsLegal` Correctness Fix
- **Category:** Move Ordering / History & Core Correctness (Patch Release)
- **Estimated Elo:** **3092 &plusmn; 9** (`+99.80 ± 8.88` logistic Elo / `+125.98 ± 10.61` nElo over `v1.1.7` in 4,120 games at `1+0.01`, early-stopped: `2142W / 990L / 988D`, `63.98%`, `100.00% LOS`)
- **Highlights & Per-Change Elo:**
  - **History Bonus Scaling & CaptureHistory `-malus` (`HistoryTable.cs`, `AlphaBetaEngine.cs`) — `+99.80 ± 8.88` logistic Elo (`+125.98 ± 10.61` nElo, 4,120 games):** Fixed `HistoryTable.CalculateBonus(depth)` from `depth * depth` (which was ~50× underscaled against `MaxHistory = 16384` and LMR/history thresholds) to `Math.Min(Math.Max(0, 300 * depth - 250), MaxBonus)`, and fixed `_captureHistory.Update` to apply `-malus` instead of `-bonus` on failed captures.
  - **`Board.IsLegal` Validation Fix (`Board.cs`) — `0.00 ± 5.76` Elo (5,978 games, zero-regression correctness fix):** Rejected `MoveType.DoublePawnPush` on non-pawns and non-capture promotions on capture squares, preventing silent `EpSquare`/`ZobristKey` corruption on TT hash collisions while simplifying non-pawn legality checks.

### `v1.1.7` (2026-11-20) — `TimeManager` Low-Time Invariant & Fail-Low Extension Preservation
- **Category:** Time Management Bugfix (Patch Release)
- **Estimated Elo:** **2992 &plusmn; 6** (`+1.09 ± 5.80` logistic Elo / `+1.43 ± 7.61` nElo over `v1.1.6` in 8,000 games at `1+0.01`: `2770W / 2745L / 2485D`, `50.16%`, `64.32% LOS`)
- **Highlights:**
  - **`TimeManager` Invariant & Fail-Low Fix (`TimeManager.cs`):** Clamped `_softLimitMs` against `_hardLimitMs - 1` across `ScaleSoftLimit`, `UpdateMoveStability`, `HandleScoreDrop`, and `ExtendForFailLow`, and added a per-iteration `_hadFailLowThisIter` flag so move-stability contraction never erases fail-low extensions.

### `v1.1.6` (2026-11-20) — Singular Extensions Mate-Score Guard, Stop Check & Ply Cap
- **Category:** Search Stability & Bugfix (Patch Release)
- **Estimated Elo:** **2991 &plusmn; 5** (`+2.35 ± 5.74` logistic Elo / `+1.42 ± 5.38` nElo over `v1.1.5` in 8,000 games at `1+0.01`: `2795W / 2741L / 2464D`, `50.34%`, `78.84% LOS`)
- **Highlights:**
  - **Singular Extensions Guards (`AlphaBetaEngine.cs`):** Added `Math.Abs(ttScore) < TTEntry.MateBound` to prevent `singularBeta` underflow/mate-territory extensions, added an immediate stop/cancellation check after the singular verification search, and capped singular extensions with `ply < 2 * _rootDepth && depth < MaxSearchDepth - 2`.

### `v1.1.5` (2026-11-20) — Preserve Deep `TTEntry.BestMove` in `TranspositionTable`
- **Category:** Search / Transposition Table Bugfix (Patch Release)
- **Estimated Elo:** **2990 &plusmn; 5** (`+3.74 ± 6.01` logistic Elo / `+5.76 ± 5.39` nElo over `v1.1.4` in 8,000 games at `1+0.01`: `2867W / 2781L / 2352D`, `50.54%`, `88.85% LOS`)
- **Highlights:**
  - **Preserve Deep `BestMove` (`TranspositionTable.cs`):** Fixed `UpdateMinimaxEntry` so shallow/QS stores no longer overwrite an existing deeper entry's `BestMove` when its `Score`/`Depth` are preserved, updating `BestMove` only on full replacement or when `existing.BestMove == Move.Null`.

### `v1.1.4` (2026-11-20) — Fix SEE Promotion Attacker Piece Value
- **Category:** Evaluation / SEE Bugfix (Patch Release)
- **Estimated Elo:** **2984 &plusmn; 6** (`+5.86 ± 5.89` logistic Elo / `+7.58 ± 7.61` nElo over `v1.1.3` in 8,000 games at `1+0.01`: `2878W / 2743L / 2379D`, `50.84%`, `97.45% LOS`)
- **Highlights:**
  - **SEE Promotion Attacker Fix (`SEE.cs`):** Fixed `HasPositiveOrEqualSee` and `Evaluate` to use `move.PromotionPieceType` instead of `Pawn` (`100cp`) as the piece sitting on the destination square after a promotion, preventing losing promotions into defended squares from being misscored as `+700cp`.

### `v1.1.3` (2026-11-19) — Root `StaticEval` Initialization & `SearchStack.Reset()` Fix
- **Category:** Search Bugfix (Patch Release)
- **Estimated Elo:** **2978 &plusmn; 7** (`+9.25 ± 7.36` logistic Elo / `+11.23 ± 8.92` nElo over `v1.1.2` in 5,824 games at `1+0.01`: `2220W / 2065L / 1539D`, `51.33%`, `99.32% LOS`)
- **Highlights:**
  - **Root `StaticEval` Initialization (`AlphaBetaEngine.cs`, `SearchStack.cs`):** Fixed `SearchStack.Reset()` to initialize `StaticEval = -Value.InfiniteValue` (matching the sentinel checked by `AlphaBeta`) and computed `_stack[0].StaticEval` in `SearchRoot` when not in check, fixing `improving` heuristic classification at ply 2 across RFP, LMP, and LMR.

### `v1.1.2` (2026-11-19) — Blended Quiet Move Scoring (CPW 4.1 Revisit)
- **Category:** Move Ordering (Patch Release)
- **Estimated Elo:** **2969 &plusmn; 5** (`+4.07 ± 5.38` paired nElo / `+0.87 ± 6.21` logistic Elo over `v1.1.1` in 8,000 games at `1+0.01`: `2670W / 2650L / 2680D`, `50.12%`, `61.14% LOS`)
- **Highlights:**
  - **Blended Quiet Scoring in `MovePicker.ScoreQuiets()`:** Preserves the positive `ContinuationMoves` stage while blending `1-ply + 2-ply` continuation history with Butterfly history in `ScoreQuiets()`, properly demoting quiet moves with negative continuation history.

### `v1.1.1` (2026-11-18) — Bit-Identical Code & Math Simplification, NPS Gains & Book Retuning
- **Category:** Zero-Regression Throughput & Maintainability (Patch Release)
- **Estimated Elo:** **2965 &plusmn; 6** (`+4.04 ± 5.92` Elo over `v1.0.32` in 8,000 games at `1+0.01`: `2747W / 2654L / 2599D`, `50.58%`, `90.95% LOS`)
- **Highlights:**
  - **100% Bit-Identical NPS & Core Simplifications (`f1df032`, `7c39995`):** Branchless `Move.IsCapture` / `PromotionPieceType`, `BitOperations.Log2` in `Bitboard.Msb`, `Unsafe.Add` piece/color indexing and `(int)to ^ 8` EP victim in `Board`/`SEE`, `[SkipLocalsInit]` and `(opennessPct - low) << 4` in `MultiTierNnueEvaluator`, cached `OpenThresholdPct` / `AttackMinOpennessPct` in `ExpertRouting`, `SubSubAddAddFeature` for `Buckets == 1` castling, fast threshold swap loop in `SEE.HasPositiveOrEqualSee`, `knownInCheck: 0` passed to `QuiescenceSearch`, `GivesCheckCached` in `AlphaBeta` pre-move pruning, hoisted `ContinuationHistory.GetBaseOffset`, and `pvBoard.IsLegal` in `ExtractPv` (+2.17% `bench 12` NPS / +2.70% over 10k fixed-node positions with 0/10,000 mismatches).
  - **Code Cleanup (`7d63546`, `094bc3c`):** Precomputed `PassedPawnMasks` & `AdjacentFileMasks` in `DefaultEvaluator`, deduplicated `MovePicker.MarkSpecialMovesPicked` and `TTEntry.ClampEval`, and removed unused `SubFeature` / heuristic margin helpers.
  - **PolyGlot Book Fix (`2a7f9b2`):** Retuned `book.bin` from clean baseline without blunder-pruning draws.

### `v1.1.0` (2026-11-17) — Milestone Release (`v1.0.0` → `v1.0.33` Consolidation)
- **Category:** Major Milestone Release (Full Notes: [`RELEASE_v1.1.0.md`](RELEASE_v1.1.0.md))
- **Estimated Elo:** **2965 &plusmn; 21** (Ordo CCRL-anchored; **+497 Elo** cumulative chained self-play gain vs. `v1.0.0`)
- **Highlights:** Consolidates 33 patch releases since `v1.0.0`: Unified Shared-FT MoE NNUE & embedded NativeAOT binaries, Correction History overhaul (`+204.5 Elo`), 2.21× + 14.1% NPS throughput gains, QSearch checks/repetition/TT refinement, improving-aware LMP, deeper RFP, fail-low time extension, 59,400-game SPSA tuning, and `book.bin` calibration.

### `v1.0.33` (2026-11-17) — SPSA Tuning, Opening Book Calibration & Ordo Elo Re-Anchoring
- **Category:** Search Parameter Tuning, Opening Book Calibration & Rating Re-Anchoring (Patch Release)
- **Estimated Elo:** **2965 &plusmn; 21** (Ordo logistic rating anchored against 5 real CCRL engines over 1,105 non-timeout games at `5+0.05`)
  > **Note on Elo Re-Anchoring:** There is **no +211 Elo jump** in playing strength in this release. `v1.0.33` re-anchors Anak's rating baseline from chained self-play (`2754` in `v1.0.32`) to an external multi-opponent Ordo CCRL gauntlet (`Berserk-4.7.0`, `Laser-1.7`, `Weiss-2.0`, `Ethereal-13.00`, `Koivisto-8.0`). Relative to `v1.0.32`, the SPSA-tuned parameters measured **+4.00 Elo** (`50.58%`, `3,040W / 2,948L / 2,012D`, `89.21% LOS`) over 8,000 games at `1+0.01`.
- **Highlights:**
  - **Wired & Tuned 6 New Pruning UCI Options (`AlphaBetaEngine.cs`, `SearchHeuristics.cs`, `UciOption.cs`, `spsa.py`):** Exposed `FutilityMarginD1D2`, `FutilityMarginD3`, `LmpBase`, `LmpMultiplier`, `SeeCaptureMargin`, and `SeeQuietMargin` as UCI `SpinOption`s and added `--batch pruning` to `tools/tuning/spsa.py`.
  - **59,400-Game SPSA Tuning (`0.5+0.005`):**
    - `--batch core` (29,700 games): `LmrDivision` `224 -> 228`, `RfpMargin` `77 -> 74`, `AspirationDelta` `20 -> 19`, `HistoryThreshold` `2130 -> 2139`.
    - `--batch pruning` (29,700 games): `FutilityMarginD3` `120 -> 124`, `LmpBase` `3 -> 4`, `SeeCaptureMargin` `60 -> 61`, `SeeQuietMargin` `35 -> 34`.
  - **PolyGlot Opening Book Calibration (`book.bin`):** Reinforced from 600 live `startpos` games (`5+0.05`, `OwnBook=true`, 4,800 move updates) and pruned 55,295 low-win-rate entries (`< 25%` over `20+` games), leaving 37,998 entries across 33,988 positions (`e4` 90%, `d4` 10% at root).

### `v1.0.32` (2026-11-16) — Reduce LMR by 1 for CounterMoves
- **Category:** Search Extensions & Reductions (Patch Release)
- **Estimated Elo:** **2754 &plusmn; 7** (+6.38 Elo / +7.46 nElo over v1.0.31 in 8,000 games, 97.26% LOS)
- **Validation:** 8,000-game match at STC (`1+0.01`): 3,197 wins, 3,050 losses, 1,753 draws (50.92% score, 0 crashes).
- **Highlights:**
  - **CounterMove LMR Reduction (`AlphaBetaEngine.cs`):** Reduced Late Move Reduction by 1 ply when the quiet move is from `MovePickerStage.CounterMove`, preserving tactical refutation depth for strong countermoves.

### `v1.0.31` (2026-11-16) — Extend Reverse Futility Pruning (RFP) to Depth <= 6
- **Category:** Search Pruning Efficiency (Patch Release)
- **Estimated Elo:** **2748 &plusmn; 6** (+9.08 Elo / +10.65 nElo over v1.0.30 in 8,000 games, 99.70% LOS)
- **Validation:** 8,000-game match at STC (`1+0.01`): 3,242 wins, 3,033 losses, 1,725 draws (51.31% score, 0 crashes).
- **Highlights:**
  - **Deeper Reverse Futility Pruning (`AlphaBetaEngine.cs`):** Extended Reverse Futility Pruning (Static Null Move Pruning) from `depth <= 4` to `depth <= 6`, pruning clearly winning non-PV nodes 2 plies higher in the search tree.

### `v1.0.30` (2026-11-16) — Refine Quiescence Stand-Pat with TT LowerBound
- **Category:** Search Bounds & Quiescence Efficiency (Patch Release)
- **Estimated Elo:** **2739 &plusmn; 6** (+9.30 Elo / +11.07 nElo over v1.0.29 in 8,000 games, 99.78% LOS)
- **Validation:** 8,000-game match at STC (`1+0.01`): 3,284 wins, 3,070 losses, 1,646 draws (51.34% score, 0 crashes).
- **Highlights:**
  - **QS Stand-Pat TT Refinement (`QuiescenceSearch.cs`):** Refined `standPat` using `ttScore` when a matching-expert `TTFlags.LowerBound` entry exceeds `standPat`, tightening `alpha` and delta pruning bounds in quiescence search.

### `v1.0.29` (2026-11-16) — Improving-Aware Late Move Pruning (LMP)
- **Category:** Search Pruning Efficiency (Patch Release)
- **Estimated Elo:** **2730 &plusmn; 7** (+15.56 Elo / +17.69 nElo over v1.0.28 in 7,352 games, 100.00% LOS, SPRT `[0, 3]` H1 accepted)
- **Validation:** SPRT `[0.0, 3.0]` at STC (`1+0.01`): 3,103 wins, 2,774 losses, 1,475 draws (52.24% score, `LLR: 2.95`, 0 crashes).
- **Highlights:**
  - **Improving-Aware LMP (`AlphaBetaEngine.cs`):** Tightened Late Move Pruning quiet-move thresholds when the static evaluation is not improving (`improving ? 3 + (2 * depth * depth) : 3 + (depth * depth)`), cutting wasted quiet searches at deteriorating nodes.

### `v1.0.28` (2026-11-16) — Cache Bad Captures Directly in MovePicker (Eliminate Double SEE)
- **Category:** Move Ordering Speed & NPS (Patch Release)
- **Estimated Elo:** **2714 &plusmn; 6** (+6.38 Elo / +7.55 nElo over v1.0.27 in 8,000 games, 97.40% LOS, 100% node-count equivalence)
- **Validation:** 8,000-game match at STC (`1+0.01`): 3,201 wins, 3,054 losses, 1,745 draws (50.92% score, 0 crashes).
- **Highlights:**
  - **Single-Pass Capture SEE Scoring (`MovePicker.cs`):** Stored losing captures (`Move` + `SEE`) directly in stack buffers during `GoodCaptures` scoring and skipped already-picked `ttMove`, preventing `EnsureAllMovesGenerated()` from invalidating capture indices and eliminating redundant second-pass `StaticExchangeEvaluator.Evaluate` calls at `BadCaptures`.

### `v1.0.27` (2026-11-15) — Defer Full Move Generation Past Killer & CounterMove Stages
- **Category:** Move Ordering Speed & NPS (Patch Release)
- **Estimated Elo:** **2708 &plusmn; 7** (+4.43 Elo / +5.16 nElo over v1.0.26 in 8,000 games, 90.81% LOS, 100% node-count equivalence)
- **Validation:** 8,000-game match at STC (`1+0.01`): 3,169 wins, 3,067 losses, 1,764 draws (50.64% score, 0 crashes).
- **Highlights:**
  - **Lazy Quiet Move Generation (`MovePicker.cs`):** Validated `Killer0`, `Killer1`, and `CounterMove` via `_board.IsLegal(...)` before invoking `EnsureAllMovesGenerated()`, avoiding full legal move generation on every beta cutoff produced by killer or countermove stages.

### `v1.0.26` (2026-11-15) — Transposition Table Move Ordering in Quiescence Search
- **Category:** Search Move Ordering (Patch Release)
- **Estimated Elo:** **2704 &plusmn; 7** (+10.43 Elo / +12.19 nElo over v1.0.25 in 8,000 games, 99.92% LOS)
- **Validation:** 8,000-game match at STC (`1+0.01`): 3,271 wins, 3,031 losses, 1,698 draws (51.50% score, 0 crashes).
- **Highlights:**
  - **QS TT Move Prioritization (`QuiescenceSearch.cs`):** Scored `entry.BestMove` from TT hits at `1_000_000` ahead of MVV-LVA captures, checks, and check evasions in Quiescence Search, yielding immediate first-move beta cutoffs and cutting timeouts in half (`57` vs `121`).

### `v1.0.25` (2026-11-15) — Eliminate Duplicate Leaf Pawn Topology Scan in MoE Evaluation
- **Category:** Evaluation Speed & NPS (Patch Release)
- **Estimated Elo:** **2694 &plusmn; 7** (+0.91 Elo / +1.06 nElo over v1.0.24 in 8,000 games, 60.76% LOS, 100% node-count equivalence)
- **Validation:** 8,000-game match at STC (`1+0.01`): 3,130 wins, 3,109 losses, 1,761 draws (50.13% score, 0 crashes).
- **Highlights:**
  - **Single-Pass SWAR Topology Classification (`PawnTopology.cs`, `MultiTierNnueEvaluator.cs`):** Added `ClassifyExpert(..., out int opennessPct)` using integer SWAR `CalculateOpennessPercent` once inside classification and reused `opennessPct` for MoE Open/Closed blending, eliminating both the duplicate bitboard scan and floating-point arithmetic at every Open/Closed leaf node.

### `v1.0.24` (2026-11-15) — Clear Child Killer Moves in AlphaBeta (BUG-02)
- **Category:** Search Move Ordering (Patch Release)
- **Estimated Elo:** **2693 &plusmn; 7** (+6.86 Elo / +7.84 nElo over v1.0.23 in 8,000 games, 97.82% LOS)
- **Validation:** 8,000-game match at STC (`1+0.01`): 3,242 wins, 3,084 losses, 1,674 draws (50.99% score, 0 crashes).
- **Highlights:**
  - **Clear Child Killers (`AlphaBetaEngine.cs`):** Cleared `_stack[ply + 1].Killer0` and `_stack[ply + 1].Killer1` on entry to non-leaf `AlphaBeta` nodes so stale sibling killer moves no longer pollute move ordering across branches.

### `v1.0.23` (2026-11-15) — Exempt Checking Moves & Mate Threats from Pre-Move Pruning
- **Category:** Search Tactical Accuracy (Patch Release)
- **Estimated Elo:** **2686 &plusmn; 7** (+9.08 Elo / +10.30 nElo over v1.0.22 in 8,000 games, 99.60% LOS)
- **Validation:** 8,000-game match at STC (`1+0.01`): 3,345 wins, 3,136 losses, 1,519 draws (51.31% score, 0 crashes).
- **Highlights:**
  - **Check & Mate-Threat Exemption in Pre-Move Pruning (`AlphaBetaEngine.cs`):** Exempted moves that give check (`board.GivesCheck(move)`) and positions where a mate threat has been seen (`bestScore <= -TTEntry.MateBound`) from BadCaptures, Shallow Futility, Late Move Pruning (LMP), and SEE pruning, and fixed the depth-3 futility margin to scale monotonically (`120 * depth`).

---

### `v1.0.22` (2026-11-15) — Unified Shared-FT MoE NNUE, 20-Byte TTEntry & Legacy Cleanup
- **Category:** NNUE Architecture, Transposition Table Density & Cleanup
- **Estimated Elo:** **2677 &plusmn; 5** (+6.56 nElo / +5.95 Elo over v1.0.21 in 8,000 games)
- **Validation:** 8,000-game match at STC (`1+0.01`): 3,086 wins, 2,949 losses, 1,965 draws (50.86% score, 0 crashes, 1 timeout).
- **Highlights:**
  - **Unified Shared-FT MoE NNUE (`ArchMoE = 0x0003`, `networks/anak.nnue`):** Replaced multi-model switching with a shared `12288 -> 512x2` Feature Transformer feeding 6 specialized expert heads (`open`, `closed`, `endgame`, `queenless`, `imbalance`, `attack`), leaf-level expert routing, integer Open/Closed boundary blending, and unified search history/TT across phase transitions.
  - **20-Byte `TTEntry` (3 Entries / 64-Byte Cluster):** Shrunk `TTEntry` from 32 bytes to 20 bytes (+50% TT capacity).
  - **Removed Legacy MCTS & Unused Micro/Volatility Models:** Stripped `MCTSEngine`, `NodeArena`, `micro.nnue`, and `volatility.nnue` from engine, UCI options, tests, and Python training pipeline.

---

### `v1.0.21` (2026-11-10) — Move Generation Throughput & Hardware Intrinsic Optimizations (Patch Release)
- **Category:** Performance & Move Generation Throughput (Patch Release)
- **Estimated Elo:** **2670 &plusmn; 5** (+1.05 nElo / +1.30 Elo over v1.0.20 in 8,000 games)
- **Validation:** 8,000-game match at STC (`1+0.01`): 2,903 wins, 2,873 losses, 2,224 draws (50.19% score, 0 crashes, 1 timeout).
- **Highlights:**
  - **Hardware Intrinsic Pin Blocker Detection:** Replaced multi-branch pin checks with `BitOperations.IsPow2` hardware intrinsics across all move generators.
  - **Branchless Pawn Attack Lookups:** Replaced 4 file conditional branches per pawn with precomputed table lookups `Bitboard.WhitePawnAttacks` / `Bitboard.BlackPawnAttacks`.
  - **Pawn Push Bitwise Shift Register Reuse:** Reused bitwise shifts for single and double pushes.
  - **Ray-Directional Queen Validation:** Pre-checks orthogonality in `Board.IsLegal()` to execute only 1 slider query instead of 2.
  - **Dedicated `GenerateLegalQuiets` Method & Partition Invariant Tests:** Added dedicated legal quiet move generation validated with 8 comprehensive xUnit partition tests.
  - **Search NPS Gain:** Search throughput rose from ~305k NPS to ~348k–365k NPS (+14.1% in minimax search, +22–29% in raw movegen).

---

### `v1.0.20` (2026-11-09) — Disable Blunder Watchdog Pending Redesign (Critical Bugfix Release)
- **Category:** Search Move Integrity & Tactical Stability (Bugfix Release)
- **Estimated Elo:** **2669 &plusmn; 49** (+38.6 nElo / +52.5 Elo over v1.0.19 at MTC, 98.6% LOS)
- **Validation:** 100-game match at Moderate Time Control (`5+0.05`): 39 wins, 24 losses, 37 draws (57.50% score).
- **Highlights:**
  - **Eliminated Root Move Hijacking:** Disabled `RunMicroBlunderWatchdog` by default. Previously, the watchdog performed raw 1-ply SEE checks on opponent responses to candidate root moves without exchange awareness, causing it to misclassify Queen trades (e.g. `23. Qxc7`), standard piece sacrifices (e.g. Reynolds Meran `12. Nxb5`), and recaptures as blunders, overriding deep 20+ ply searches with severe tactical blunders.
  - **Wired UCI BlunderWatchdog Option:** Connected `BlunderWatchdog` UCI option to `IMultiTierEvaluator` and `AlphaBetaEngine` search worker, defaulting to `false`.
  - **Documented Defect & Redesign Roadmap:** Added comprehensive defect analysis and 3-step redesign plan in `docs/BUGFIX_CANDIDATES.md` (BUG-03) to re-introduce a net-exchange-aware watchdog in a future release.

---

### `v1.0.19` (2026-11-09) — Move Generation & Search NPS Throughput Optimizations
- **Category:** Performance & Move Ordering / Search Speedup (Patch Release)
- **Estimated Elo:** **2630 &plusmn; 9** (+19.2 nElo / +38.8 Elo over v1.0.16, 100.0% LOS)
- **SPRT Validation:** Tier 2 SPRT [0.0, 3.0] accepted $H_1$ at 2,683 games (1105 wins, 807 losses, 771 draws, 55.55% score, LLR 2.95)
- **Highlights:**
  - **Move Generation Throughput Optimizations:**
    - Streamlined legal move generation throughput and eliminated `stackalloc` pin ray allocations in `MoveGenerator`.
    - Accelerated pin and check resolution masks across king evasion and non-evasion pathways.
  - **Search & Quiescence NPS Speedups:**
    - Comprehensive zero-eval-impact hot-path optimizations across `AlphaBetaEngine`, `QuiescenceSearch`, and `MovePicker`.
    - Streamlined history tables (`ContinuationHistory`, `CorrectionHistory`, `CaptureHistory`) and transposition table entry access.
  - **Tooling & Benchmark Infrastructure:**
    - Integrated `elo_kit` pentanomial and Fishtest normalized Elo evaluation into fastchess benchmarking.
    - Added natural semver sorting and auto-detection for baseline opponents.

---

### `v1.0.18` (2026-11-08) — Fix False "Mate in 1" UCI Reporting on High Evaluations (Bugfix Release)
- **Category:** Protocol & Usability / Search Score Formatting (Patch Release)
- **Estimated Elo:** **2611 &plusmn; 6** (Zero regression, rating preserved)
- **Highlights:**
  - **Eliminated False "Mate in 1" UCI Output:** Removed the legacy heuristic in `UciEngineAdapter` and `AnalyzeRunner` that falsely emitted `score mate 1` / `score mate -1` whenever root win probability exceeded 98% ($\ge 950\text{ cp}$).
  - **Unified Score Formatting (`SearchScoreFormat`):** Standardized UCI output through `SearchScoreFormat.FormatUci`, ensuring crushing positions reliably report their actual centipawn evaluation (e.g. `score cp 1500`), while only positions with proven search checkmates announce `score mate N`.
  - **Unknown Mate Sentinel Alignment:** Updated `SearchScoreFormat.UnknownMateDistance` from 256 to 255 (`+M255` / `-M255`), adhering to standard chess engine convention for saturated NN win probability without a proven mate depth.

---

### `v1.0.17` (2026-11-08) — Self-Contained Binary with Embedded NNUE Weights (QoL Feature)
- **Category:** Architecture & Packaging / Usability (Patch Release)
- **Estimated Elo:** **2611 &plusmn; 6** (Zero regression, rating preserved)
- **Highlights:**
  - **Embedded NNUE Weights in Executables:** Compiled all 8 multi-expert and micro NNUE models (`open`, `closed`, `endgame`, `queenless`, `imbalance`, `attack`, `micro`, and `volatility`) directly into the executable as embedded resources. Standalone release binaries (e.g. `anak-windows-x64-avx512.exe`) now operate completely self-contained without requiring companion `./networks` folders.
  - **Fallback & Stream Deserialization:** Enhanced `NnueWeights` with `LoadFromStream` and `LoadFromSpan` methods. `MultiTierNnueEvaluator` loads external networks from disk if present (`./networks` or `NnuePath`), seamlessly falling back to embedded weights when running standalone outside the source tree.
  - **Dynamic Engine Versioning:** Dynamically resolved engine version from assembly informational attributes, ensuring UCI correctly announces `id name Anak 1.0.17`.

---

### `v1.0.16` (2026-11-08) — Leaf/QSearch Repetition Detection & Bitboard `GivesCheck` (+11.8 Elo)
- **Category:** Search / Repetition Accuracy & Quiescence Throughput (Patch Release)
- **Baseline Opponent:** Anak v1.0.15 (Known Elo: 2599)
- **Match Result:** 4,136.0 / 8,000 (51.70%) vs v1.0.15 @ 1+0.01 (2,948 W / 2,676 L / 2,376 D)
- **Elo Delta:** **+11.8 &plusmn; 5.8 Elo** (**+15.49 &plusmn; 7.61 nElo**, LOS: **100.0%**, Pairs Ratio: 1.17)
- **Estimated Elo:** **2611 &plusmn; 6** (First release crossing **2600 Elo**)
- **Highlights:**
  - **Leaf & QSearch Repetition / 50-Move Detection:** Moved repetition and 50-move draw detection (`HalfmoveClock >= 4`) before the `depth <= 0` Quiescence Search handoff in `AlphaBetaEngine` and added it to `QuiescenceSearch` (`qsDepth > 0`), preventing leaf moves from walking into 3-fold repetitions or 50-move draws while holding a winning evaluation.
  - **FIDE-Compliant En-Passant Repetition History:** Stripped `Zobrist.EpFile` from the repetition history table (`_history`) in `Board.MakeMove` when no enemy pawn attacks `EpSquare` after a double pawn push, eliminating missed 3-fold repetitions when returning to positions reached via double pawn pushes.
  - **Zero-MakeMove Bitboard `Board.GivesCheck`:** Replaced `MakeMove` + `IsInCheck` + `UnmakeMove` in Quiescence Search root check generation (`qsDepth == 0`) with a fast read-only bitboard direct and discovered-slider attack check (`Board.GivesCheck(Move)`).

---

### `v1.0.15` (2026-11-06) — SPSA-Tuned Dynamic Time Management (+2.5 Elo)
- **Category:** Search / Time Management (Patch Release)
- **Baseline Opponent:** Anak v1.0.14 (Known Elo: 2597)
- **Match Result:** 4,028.5 / 8,000 (50.36%) vs v1.0.14 @ 1+0.01 (3,001 W / 2,944 L / 2,055 D)
- **Elo Delta:** **+2.5 &plusmn; 6.0 Elo** (**+3.14 &plusmn; 7.61 nElo**, LOS: **79.1%**)
- **Estimated Elo:** **2599 &plusmn; 6**
- **Highlights:**
  - **Exposed & Tuned 9 Dynamic Time Management Parameters:** Wired core clock-allocation constants (`TimeMovesToGo`, `TimeIncFactor`, `TimeHardMultiplier`, `TimeSoftHardRatio`, `TimeFlipScale`, `TimeStableScale`, `TimeScoreDropScale`, `TimeFailLowScale`, `ScoreDropThreshold`) across `TimeManager`, `AlphaBetaEngine`, `UciOption`, and the SPSA tuning harness (`--batch time`).
  - **52,352-Game SPSA Convergence (818 Steps $\times$ 64 Games):** Converged on a tighter initial soft-to-hard ratio (`65%` &rarr; `60%`) and stronger stable-move time conservation (`80%` &rarr; `75%` after $\ge 4$ stable depths), paired with faster base pacing (`TimeMovesToGo: 40` &rarr; `38`) and higher increment utilization (`TimeIncFactor: 70%` &rarr; `73%`).

---

### `v1.0.14` (2026-11-04) — Fail-Low Soft-Time Extension (+25.0 Elo)
- **Category:** Search / Time Management (Patch Release)
- **Baseline Opponent:** Anak v1.0.13 (Known Elo: 2572)
- **Match Result:** 2,381.0 / 4,444 (53.58%) vs v1.0.13 @ 1+0.01 (1,795 W / 1,477 L / 1,172 D)
- **Elo Delta:** **+25.0 &plusmn; 8.0 Elo** (LOS: **>99.99%**, SPRT H1 Accepted: LLR 2.95 [0.00, 3.00])
- **Estimated Elo:** **2597 &plusmn; 8**
- **Highlights:**
  - **Dynamic Soft-Time Extension on Root Fail-Low:** When iterative deepening at root fails low on depth $\ge 6$ (`score <= alpha`), the expected PV move has collapsed. Dynamically scales the soft time limit by $1.4\times$ to allow the engine to complete the re-search and find a sound alternative move rather than rushing into an unverified blunder.
  - **Uncapped Headroom in Time Allocation:** Fixed an initialization bottleneck in `TimeManager` where baseline soft limits were prematurely constrained by hard limits, unlocking true dynamic scaling during critical tactical emergencies.
  - **Guaranteed Clock Safety:** Retains strict bounds against hard limits (`remainingTime - safetyLag`), ensuring zero clock forfeits in fast time controls while improving critical tactical resilience.

---

### `v1.0.13` (2026-11-04) — Checks in Quiescence Search (+15.1 Elo)
- **Category:** Search / Quiescence Optimization (Patch Release)
- **Baseline Opponent:** Anak v1.0.12 (Known Elo: 2557)
- **Match Result:** 3,134.0 / 6,008 (52.16%) vs v1.0.12 @ 1+0.01 (2,416 W / 2,156 L / 1,436 D)
- **Elo Delta:** **+15.1 &plusmn; 7.2 Elo** (LOS: **>99.9%**, Pairs Ratio: 1.23)
- **Estimated Elo:** **2572 &plusmn; 7**
- **Highlights:**
  - **Tactical Check Resolution at Leaf Nodes:** Generates and evaluates quiet giving-checks exclusively at the QS root (`qsDepth == 0`), preventing horizon-effect blunders on tactical check lines without suffering qsearch tree explosion.
  - **SEE Gating:** All quiet checks are filtered with non-negative Static Exchange Evaluation (`see >= 0`), immediately discarding sacrificing or losing checks.
  - **Tree Size Reduction:** Resolving tactical checks at the QS root cut main-tree bench nodes by **62.5%** on complex tactical suites while improving clock stability (4 timeouts vs 9 for baseline).

---

### `v1.0.12` (2026-11-02) — Math, Bitwise & SIMD Simplification (+121% NPS)
- **Category:** Pure Throughput Optimization (Patch Release)
- **Baseline Opponent:** Anak v1.0.11 (Known Elo: 2557)
- **Equivalence Verification:** 100% deterministic search equivalence verified across 64 positions (`bench 11`), **0 node difference**.
- **Performance:** 2.21x throughput speedup (from 166k to 368k NPS).
- **Highlights:**
  - Branchless bitwise operations for piece-type masking and square indexing.
  - SIMD vector optimizations across accumulator and dot-product routines.
  - Eliminated redundant safety checks and bounds checks in performance-critical paths.

---

### `v1.0.11` (2026-11-01) — Root LMR In-Check Bugfix & 2-Ply Conthist in LMR (+14.4 Elo)
- **Match Result:** 3962.5 / 7610 (52.07%) vs v1.0.10 @ 1+0.01 (3093 W / 2778 L / 1739 D)
- **Elo Delta:** **+14.4 &plusmn; 6.6 Elo** (99.9% LOS, SPRT H1 accepted)
- **Estimated Elo:** **2557 &plusmn; 7**
- **Highlights:**
  - Fixed a critical bug in `SearchRoot` where LMR was erroneously applied to check evasions (`!_stack[0].InCheck` guard).
  - Integrated 2-ply continuation history into `AlphaBeta` Late Move Reductions (LMR), creating a blended multi-ply move ordering signal.

---

### `v1.0.10` (2026-11-01) — Staged Index Buffers & History Malus Capping (+20.1 Elo)
- **Match Result:** 2729.0 / 5160 (52.89%) vs v1.0.9 @ 1+0.01 (2090 W / 1792 L / 1278 D)
- **Elo Delta:** **+20.1 &plusmn; 7.8 Elo** (99.9% LOS, SPRT H1 accepted)
- **Estimated Elo:** **2543 &plusmn; 8**
- **Highlights:**
  - Zero-allocation staged index buffers (`IndexBuffer128`, `ScoreBuffer`, `PickedBitmask`) in `MovePicker`, eliminating heap garbage collection and speeding up selection sort (+21% NPS).
  - Enforced gravity-based history malus capping (`TunedHistoryMaxMalus = 2000`), preventing over-penalizing occasionally failing quiet moves.

---

### `v1.0.9` (2026-10-31) — In-Tree 2-Fold Repetition Detection & Time Safety (+3.8 Elo)
- **Match Result:** 4027.0 / 7966 (50.55%) vs v1.0.8 @ 1+0.01 (3286 W / 3198 L / 1482 D)
- **Elo Delta:** **+3.8 &plusmn; 4.0 Elo** (92.2% LOS, SPRT H1 accepted)
- **Estimated Elo:** **2523 &plusmn; 4**
- **Highlights:**
  - Replaced strict 3-fold repetition checks inside the search tree with in-tree 2-fold repetition detection (`IsRepetition`), cutting 4+ wasted plies when defending against perpetual checks.
  - Dynamically masked time polling (`_timeManager.CheckMask`) to eliminate clock timeouts during extreme low-time conditions.

---

### `v1.0.8` (2026-10-30) — NativeAOT, Hardware CPU Targeting & Array Flattening (+15.0 Elo)
- **Match Result:** 3492.5 / 6696 (52.16%) vs v1.0.7 @ 1+0.01 (2731 W / 2442 L / 1523 D)
- **Elo Delta:** **+15.0 &plusmn; 6.0 Elo** (99.9% LOS, SPRT H1 accepted)
- **Estimated Elo:** **2519 &plusmn; 6**
- **Highlights:**
  - Ahead-of-Time compilation (`NativeAOT`) with hardware SIMD instruction targeting (`AVX-512`, `AVX2`, `BMI2`).
  - Flattened 3D history arrays (`CaptureHistory`, `HistoryTable`) into 1D power-of-two arrays with branchless bitwise addressing.
  - Applied `[SkipLocalsInit]` across hot search and movegen loops (+65% NPS throughput boost).

---

### `v1.0.7` (2026-10-30) — Correction History Side-to-Move Partitioning (+1.1 Elo)
- **Match Result:** 2006.5 / 4000 (50.16%) vs v1.0.6 @ 3+0.03 (1489 W / 1476 L / 1035 D)
- **Elo Delta:** **+1.1 &plusmn; 9.2 Elo** (59.5% LOS)
- **Estimated Elo:** **2504 &plusmn; 9**
- **Highlights:**
  - Expanded pawn structure correction history to `short[2 * 16384]`, partitioned by `[SideToMove, PawnKey]`.
  - Preserved Negamax mathematical symmetry by preventing White and Black nodes from overwriting each other's pawn adjustments with opposite signs.

---

### `v1.0.6` (2026-10-28) — Cached Capture SEE & Shallow SEE Pruning (+16.3 Elo)
- **Match Result:** 5235.0 / 10000 (52.35%) vs v1.0.5 @ 1+0.01 (4141 W / 3671 L / 2188 D)
- **Elo Delta:** **+16.3 &plusmn; 5.9 Elo** (100% LOS)
- **Estimated Elo:** **2503 &plusmn; 6** (Broke the 2500 Elo Milestone)
- **Highlights:**
  - Cached Static Exchange Evaluation in `MovePicker._seeScores` (`CurrentSee`), eliminating redundant calculations in LMR.
  - Shallow SEE pruning: pruned losing captures at `depth <= 5` (`SEE < -60 * depth`) and quiet moves blundering material at `depth <= 4` (`SEE < -35 * depth^2`).

---

### `v1.0.5` (2026-10-28) — Correction History Bound Filtering, Depth Weighting & Scaling (+204.5 Elo)
- **Match Result:** 7644.5 / 10000 (76.44%) vs v1.0.4 @ 1+0.01 (6969 W / 1680 L / 1351 D)
- **Elo Delta:** **+204.5 &plusmn; 7.1 Elo** (100% LOS)
- **Estimated Elo:** **2487 &plusmn; 7**
- **Highlights:**
  - Major breakthrough: fixed critical algorithmic flaws in pawn structure correction history.
  - Enforced strict bound filtering (LowerBound only updates when `score > staticEval`; UpperBound only when `bestScore < staticEval`).
  - Added depth-weighted EMA convergence and clamped corrections within `[-128, +128]` cp.
  - Slashed benchmark tree size by **-45.9%** (from 719k to 389k nodes).

---

### `v1.0.4` (2026-10-28) — Capture History Malus on Failed Captures (+8.2 Elo)
- **Match Result:** 5118.0 / 10000 (51.18%) vs v1.0.3 @ 1+0.01 (4274 W / 4038 L / 1688 D)
- **Elo Delta:** **+8.2 &plusmn; 5.4 Elo** (99.86% LOS)
- **Estimated Elo:** **2282 &plusmn; 5**
- **Highlights:**
  - Tracked searched captures at each node and applied gravity-damped negative history penalties to previously searched captures when a beta cutoff occurs.
  - Refined capture move ordering without overriding MVV-LVA or erroneously demoting good captures to bad captures.

---

### `v1.0.3` (2026-10-27) — Bypass Micro-NNUE Accumulator Updates in Search (+4.1 Elo)
- **Match Result:** 5059.0 / 10000 (50.59%) vs v1.0.2 @ 1+0.01 (4246 W / 4128 L / 1626 D)
- **Elo Delta:** **+4.1 &plusmn; 6.1 Elo** (90.7% LOS)
- **Estimated Elo:** **2274 &plusmn; 6**
- **Highlights:**
  - Removed vector copying and incremental updates for Micro-NNUE across every node in `AlphaBeta` and `QuiescenceSearch`.
  - Confined Micro-NNUE to the root candidate blunder watchdog using on-demand evaluation, saving significant memory bandwidth.

---

### `v1.0.2` (2026-10-27) — Inline Fixed Mailbox `Piece[64]` in Board (+6.3 Elo)
- **Match Result:** 5090.5 / 10000 (50.91%) vs v1.0.1 @ 1+0.01 (4293 W / 4112 L / 1595 D)
- **Elo Delta:** **+6.3 &plusmn; 6.1 Elo** (97.9% LOS)
- **Estimated Elo:** **2270 &plusmn; 6**
- **Highlights:**
  - Added an inline value buffer `[InlineArray(64)] Mailbox` inside `Board`.
  - Replaced the 7-branch bitboard chain in `Board.GetPieceAt` with an $O(1)$ direct array lookup, accelerating SEE and move ordering.

---

### `v1.0.1` (2026-10-27) — 1D Flattened `ContinuationHistory` Table (+3.1 Elo)
- **Match Result:** 5044.5 / 10000 (50.45%) vs v1.0.0 @ 1+0.01 (4213 W / 4124 L / 1663 D)
- **Elo Delta:** **+3.1 &plusmn; 5.9 Elo** (84.8% LOS)
- **Estimated Elo:** **2264 &plusmn; 6**
- **Highlights:**
  - Replaced multi-dimensional managed array `int[13, 64, 13, 64]` with flat 1D array `int[16 * 64 * 16 * 64]` and branchless bitwise indexing.
  - Achieved +5.8% NPS speedup by eliminating .NET runtime array bounds checks and improving CPU cache locality.

---

### `v1.0.0` (2026-10-27) — Official Release: Multi-Tier NNUE, Managed Syzygy & Unified TT (+30.8 Elo)
- **Match Result:** 5442.5 / 10000 (54.43%) vs current_dev @ 1+0.01 (4631 W / 3746 L / 1623 D)
- **Elo Delta:** **+30.8 &plusmn; 6.0 Elo** (100% LOS)
- **Estimated Elo:** **2261 &plusmn; 6**
- **Highlights:**
  - Multi-Tier NNUE architecture (Open, Closed, Endgame, Queenless, Imbalance, Attack + Micro Watchdog).
  - 100% pure managed C# Syzygy WDL/DTZ 3-4-5 piece tablebase decompressor without external C/C++ DLL dependencies.
  - Unified 64-byte aligned Transposition Table with `ExpertId` tagging, isolating neural score bounds across expert transitions while preserving multi-ply tree memory.
  - Full PVS search with Reverse Futility Pruning, Late Move Reductions, Singular Extensions, and Check Extensions.

---

### `v0.0.5` (2026-10-24) — 16 King-Bucketed NNUE & Stratified Datagen (+46.8 Elo)
- **Match Result:** 567.0 / 1000 (56.7%) vs v0.0.4 @ 1+0.01 (478 W / 344 L / 178 D)
- **Elo Delta:** **+46.8 &plusmn; 19.0 Elo** (100% LOS)
- **Estimated Elo:** **1725 &plusmn; 19**
- **Highlights:**
  - 16 King-Bucketed NNUE architecture with SCReLU activations and SIMD incremental updates.
  - Closed-loop topology-stratified self-play datagen flywheel (`anak datagen`) writing directly to binary pack format (`ANAKBINP`).
  - Dynamic time management with move stability scaling and tactical crisis score-drop panic (+13.9 Elo).
  - Pre-move capture SEE in LMR and RFP zugzwang/mate guards.

---

### `v0.0.4` (2026-10-23) — Multi-Expert NNUE & Syzygy Probing (+18.8 Elo)
- **Match Result:** 527.0 / 1000 (52.7%) vs v0.0.3 @ 3+0.05 (366 W / 312 L / 322 D)
- **Elo Delta:** **+18.8 &plusmn; 18.0 Elo**
- **Estimated Elo:** **1678 &plusmn; 18**
- **Highlights:**
  - 8 retrained multi-expert NNUE networks partitioned by pawn topology.
  - PolyGlot opening book integration and basic Syzygy tablebase probing.
  - Automated SPSA parameter tuning calibrating core search heuristics.

---

### `v0.0.3` (2026-10-20) — Transition to Alpha-Beta PVS (+20.5 Elo)
- **Match Result:** 529.5 / 1000 (53.0%) vs v0.0.2 @ 3+0.05
- **Elo Delta:** **+20.5 &plusmn; 23.0 Elo**
- **Estimated Elo:** **1659 &plusmn; 23**
- **Highlights:**
  - Transition from Monte Carlo Tree Search (MCTS) to Alpha-Beta (Negamax) with Principal Variation Search (PVS).
  - Iterative deepening with transposition table move ordering and quiescence search.

---

### `v0.0.1` & `v0.0.2` (2026-10-19 / 2026-10-20) — Initial Release (MCTS & NNUE Bootstrap)
- **Estimated Elo:** **1616 &plusmn; 215**
- **Highlights:**
  - Initial working engine bootstrap featuring MCTS with PUCT selection, initial Multi-Tier NNUE models, and bitboard move generation.
