# Anak `v1.3.0` — Milestone Release Notes (`v1.2.0` → `v1.2.23`)

**Release Date:** 2026-12-02  
**Category:** Minor Milestone Consolidation (`v1.2.0` → `v1.2.23`)  
**Estimated Single-Thread Rating:** **3449 ± 17 Elo** (CCRL-Anchored 5-Engine Gauntlet at `5+0.05`)

---

## Strength & Elo Progression (`v1.2.0` → `v1.3.0`)

`v1.3.0` consolidates **23 validated patch releases (`v1.2.1` → `v1.2.23`)** spanning NNUE convergence & GPU hard-example mining, search pruning/extensions/TT fixes, lockless Lazy SMP scaling, multi-TC SPSA tuning, and NPS throughput optimizations since `v1.2.0` (2026-11-24).

- **Cumulative Chained Self-Play Gain (`v1.2.0` → `v1.2.23`, `1+0.01`):** **`+70 Elo`** (`3264` → `3334` Elo in 1T; plus **`+6.69 ± 5.47` Elo** additional Lazy SMP scaling at `Threads=4` in `v1.2.3`)
- **External CCRL-Anchored Verification (`5+0.05`, 1T, `64 MB`, `OwnBook=false`, 1,000 games):** **`3449 ± 17 Elo`** (95% CI, MLE across 5 CCRL Blitz 1CPU reference engines; **`614.0 / 1,000` = `61.40%`**, `439W / 211L / 350D`, `0` timeouts/crashes)

| Reference Opponent | CCRL Blitz 1CPU | Anak Score | W / L / D | Perf % | Δ Elo | Implied Elo |
| :--- | :---: | :---: | :---: | :---: | :---: | :---: |
| `Laser-1.7` | 3293 | `149.0 / 200` | `121 / 23 / 56` | `74.50%` | `+186.2` | **3479** |
| `Weiss-2.0` | 3319 | `147.0 / 200` | `120 / 26 / 54` | `73.50%` | `+177.2` | **3496** |
| `Stormphrax-1.0.0` | 3367 | `127.0 / 200` | `87 / 33 / 80` | `63.50%` | `+96.2` | **3463** |
| `Clover-3.1` | 3397 | `105.5 / 200` | `68 / 57 / 75` | `52.75%` | `+19.1` | **3416** |
| `Seer-2.4.0` | 3454 | `85.5 / 200` | `43 / 72 / 85` | `42.75%` | `-50.7` | **3403** |
| **Overall / MLE** | **3366 avg** | **`614.0 / 1000`** | **`439 / 211 / 350`** | **`61.40%`** | **`+80.6`** | **`3449 ± 17`** |

> **Rating Scale Note:** `v1.2.0`–`v1.2.23` tracked incremental gains via chained `1+0.01` self-play (`3264 → 3334`). In `v1.3.0`, Anak is re-anchored against the 1,000-game 5-engine `5+0.05` CCRL gauntlet (`3449 ± 17` overall; `~3410` against modern NNUE peers `Clover-3.1` & `Seer-2.4.0`), reflecting both the `+70 Elo` chained self-play gains and strong scaling at `5+0.05`.

---

## Major Highlights Since `v1.2.0`

### 1. NNUE Convergence & GPU Hard-Example Mining (`v1.2.17`–`v1.2.21` — `+30.1 Elo` chained)
- **Warm-Start CUDA Fine-Tuning (`train_v2.cu --init-nnue`):** Added warm-start `.nnue` loading to the RTX 4090 CUDA trainer (`v1.2.17`).
- **Extended 300M Convergence (`v1.2.20` — `+8.56` Elo vs `v1.2.19`, `99.86%` LOS):** Trained 3 full epochs (`900M` updates) on pure `v2_train_300m.v2bin` (`EMA Val Loss = 0.003762`), proving the initial `v1.2.0` network was undertrained.
- **GPU Hard-Example Mining (`mine_hard_examples.cu`, `v1.2.19` & `v1.2.21`):** Built a 6M pos/s RTX 4090 miner that extracts the top-1.35% highest-error quiet Stockfish positions (`|pred_prob - eval_prob| >= 0.22`) and mixes them at `1.70%` into 15M records — gaining an additional **`+2.35 ± 5.63` Elo** (`+3.17` nElo, `79.31%` LOS) even on top of the fully converged `v1.2.20` base.
- **Weakness-Guided Fine-Tuning Research (`v1.2.17`, `v1.2.18`):** Validated `ST9` (`+4.86` Elo) and multi-opponent DuckDB (`+7.25` Elo) fine-tunes before establishing pure Stockfish convergence + GPU hard-example mining as the cleanest path past convergence.

### 2. Search Pruning, Extensions & Transposition Table (`v1.2.7`–`v1.2.16` — `+31.4 Elo` chained)
- **TT `UpperBound` `Move.Null` Preservation (`v1.2.16` — `+12.32 ± 5.68` Elo, `100.00%` LOS, SPRT H1):** Stopped fail-low `UpperBound` entries from overwriting valid TT moves or suppressing IIR on ALL-nodes.
- **Internal Iterative Reductions at `depth >= 3` (`v1.2.14` — `+4.39` Elo, `93.13%` LOS):** Lowered IIR trigger from `depth >= 4` to `depth >= 3` when `ttMove.IsNull`.
- **`ttCapture` +1 LMR (`v1.2.11` — `+3.43` Elo, `87.93%` LOS):** Adds `+1` ply reduction to late quiet moves when `ttMove` is a capture.
- **GHI / 2nd-Occurrence Repetition TT-Cutoff Guard (`v1.2.7` — `+3.21` Elo, `86.74%` LOS):** Disables direct TT score cutoffs (retaining TT move ordering) on 2nd-occurrence positions to prevent Graph History Interaction blunders.
- **Singular Negative Extensions (`v1.2.12` — `+2.17` Elo):** Reduces non-singular TT moves by `-1` ply when `sScore >= singularBeta && ttScore >= beta`.
- **Shallow Razoring (`v1.2.10` — `+1.82` Elo):** Verifies `depth <= 2` non-PV fail-lows (`eval + RazorMargin * depth < alpha`) via `QuiescenceSearch`.
- **Check Extension Ply Cap (`v1.2.13` — `+1.78` Elo):** Caps check extensions at `ply < 2 * _rootDepth`.
- **Full 4-Table `CorrectionHistory` in QS & Root (`v1.2.8` — `+1.39` Elo):** Upgraded `QuiescenceSearch` stand-pat and `SearchRoot` to pawn + white/black non-pawn + continuation correction.
- **LMP Extended to `depth <= 4` (`v1.2.15` — `+0.87` Elo):** Extended improving-aware Late Move Pruning from `depth <= 3` to `depth <= 4`.

### 3. SPSA Search & Multi-TC Time Management Retuning (`v1.2.22`–`v1.2.23` — `+6.6 Elo` chained)
- **15-Parameter Search SPSA & UCI `RazorMargin` (`v1.2.22` — `+3.30 ± 5.62` Elo, `87.53%` LOS):** Exposed `RazorMargin` (`100–600`) in UCI, synced all search `SpinOption` defaults to `SearchHeuristics.Tuned*`, and converged 15 search parameters over `8,768` games (`NmpBase: 3→4`, `LmpMultiplier: 2→3`, `LmrBase: 83→81`, `LmrDivision: 228→226`, `RazorMargin: 300→301`, etc.).
- **Multi-TC Dynamic Time Management SPSA (`v1.2.23` — `+3.30 ± 5.20` Elo, `89.34%` LOS, `0` timeouts):** Tuned 9 time-management parameters across 200 steps (`9,600` games) cycling `1+0.01`, `3+0.03`, `6+0.06`, and sudden-death `3+0.0` (`TimeMovesToGo: 38→36`, `TimeIncFactor: 73→78`, `TimeHardMultiplier: 181→183`, `TimeScoreDropScale: 131→134`, `TimeFailLowScale: 140→142`).

### 4. Multi-Threading, Correctness, Syzygy & NPS Throughput (`v1.2.1`–`v1.2.6`, `v1.2.9`)
- **Lockless XOR-Checksummed TT & Persistent SMP Workers (`v1.2.3` — `+6.69 ± 5.47` Elo at `Threads=4`, `99.18%` LOS):** 32-bit word-aligned `TTRawSlot`, persistent `AutoResetEvent` workers, `ClearThreads`-gated `ParallelClear`, `PonderHit()`, and `1024` threads / `4 TB` hash UCI limits.
- **`+11.85%` Zero-Search-Impact NPS (`v1.2.2`):** Bit-identical throughput optimizations across NNUE, Core, MovePicker, QSearch, and TT.
- **Correctness & Reliability Fixes (`v1.2.1`, `v1.2.4`, `v1.2.5`, `v1.2.6`, `v1.2.9`):**
  - Fixed multi-threaded `NnuePath` reload `AccessViolationException` (`v1.2.1`).
  - Fixed QS abort TT poisoning & duplicate QS node accounting (`v1.2.4`, `+1.22` Elo).
  - Zero-`HalfmoveClock` in-tree Syzygy gating & root WDL draw filter (`v1.2.5`).
  - Fixed bullet soft-limit contraction & exposed `Move Overhead` UCI option (`v1.2.6`, `+2.17` Elo).
  - Added QS clock polling, `depth <= 4` time guard, aspiration PV sync (`1,034 → 0` PV warnings), and Syzygy TT ply normalization (`v1.2.9`, `+0.39` Elo).

---

## Summary Table (`v1.2.0` → `v1.3.0`)

| Patch Range | Key Changes | Chained 1T Gain | Rating |
| :--- | :--- | :---: | :---: |
| **`v1.2.0`** | Baseline milestone (`ArchV2` Pairwise-1024 NNUE + Finny Tables + SPSA `corr`) | — | **3264 ± 18** |
| **`v1.2.1` – `v1.2.6`** | `NnuePath` SMP fix, `+11.85%` NPS, lockless TT/SMP (`+6.69` @ 4T), QS abort fix, Syzygy gating, `Move Overhead` | +3 Elo | **3267 ± 5** |
| **`v1.2.7` – `v1.2.16`** | GHI TT guard, 4-table QS `CorrHist`, QS clock/PV/TB fixes, Razoring, `ttCapture` LMR, Singular NegExt, Check Cap, IIR `d>=3`, LMP `d<=4`, TT `UpperBound` `Move.Null` | +31 Elo | **3298 ± 5** |
| **`v1.2.17` – `v1.2.21`** | Warm-start CUDA fine-tuning, 300M 3-epoch convergence (`v1.2.20`), GPU hard-example mining (`v1.2.21`) | +30 Elo | **3328 ± 5** |
| **`v1.2.22` – `v1.2.23`** | 15-param search SPSA + `RazorMargin` UCI, multi-TC time management SPSA | +6 Elo | **3334 ± 5** |
| **`v1.3.0`** | **Milestone Consolidation & 1,000-Game 5-Engine CCRL Re-Anchor (`5+0.05`)** | **+70 Elo chained** | **3449 ± 17** |

---

## Validation
- **Unit Tests:** `dotnet test -c Release` — **420 / 420 passed** (0 failed, 0 skipped).
- **External CCRL Gauntlet (`5+0.05`, 1T, 64 MB, `OwnBook=false`):** `614.0 / 1,000` (`61.40%`, `439W / 211L / 350D`, `0` timeouts) → **`3449 ± 17 Elo`** ([`ccrl_gauntlet_v1.2.23_20261202.pgn`](../../tools/fastchess/results/ccrl_gauntlet_v1.2.23_20261202.pgn)).
