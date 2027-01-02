# Anak Engine — Future Ideas & Improvement Backlog

This document maintains a living backlog of concrete architectural experiments, neural network enhancements, search optimizations, parameter tuning initiatives, and tooling improvements for future Anak iterations.

> [!IMPORTANT]
> **Status (as of `v2.0.30`, 2027-01-01):** Anak ships **4 embedded neural networks**:
> 1. **Shared-FT Dual-Head NNUE (`0x0005`)** — `(16 king buckets × 768, mirrored) → 1024×2 → pairwise mul → 8 material-phase buckets`, Skip (`1024 → 1`) + MLP (`1024 → 16 → 32 → 1`, `MlpThreshold = 350`), trained on `1B SF + 1B Leela T76 (K=450)`.
> 2. **`TimeNet` (`ATMN v3` 4-Head Regime-MoE)** — root time-allocation MLP (surgical Head 1 `LongFischer` updated in `v2.0.23`).
> 3. **`StopNet` (`ASPN v2`, `64×32-screlu`)** — Head 1 doomed-iteration cutoff active (`StopNetChangeTenths = 0` in `v2.0.19`).
> 4. **`PruneNet` v3 (`small_24×16_pruned`, 26 scalar features)** — guarded extended RFP at `d=7..8, ply>=3, eval>=beta+250, t=1.47` (`v2.0.30`).
>
> The old multi-expert MoE (6 experts) and `micro`/`volatility` nets were **removed in `v1.2.0`**. Legacy items referring to them are preserved at the bottom marked **OBSOLETE**.

---

## 🧠 Category 1: Neural Networks (`NNUE`, `PruneNet`, `TimeNet`, `StopNet`)

### 1.1 Cross-Network Reuse (Proposed in Jan 1, 2027 Audit)
- **`PruneNet` `LogitFailHigh` NMP/LMR guard:** Reuse already-evaluated depth 7–8 `LogitFailHigh` in `AlphaBetaEngine.cs` for NMP/LMR guarding (zero retrain).
- **`PruneNet` `LogitFailLow` fail-low LMR/pruning at higher depth:** `LogitFailLow` is computed on every `PruneNet` call but never read. *(Note: Guarded Extended Razoring at `d=3..4` failed T2 at `-5.13 ± 5.72` Elo; higher-depth LMR/pruning remains untested.)*
- **`TimeNet` `PredictedVolatility` / `PredictedCrisisProb` in aspiration windows:** `PredictedVolatility`, `PredictedCrisisProb`, and `PredictedEbf` are stored in `TimeManager.cs` and never read. *(Note: `P4.1` with `PredictedVolatility` alone failed T2 at `-2.78 ± 5.74`; combining with `PredictedCrisisProb` / re-evaluating on `ATMN v3` is open.)*
- **`StopNet` `ChangeProbability` → next-ply aspiration window width:** `ChangeProbability` / `LogitChange` is disabled via `StopNetChangeTenths = 0`. Using it for aspiration width (instead of soft-limit scaling or early-stop cliffs) is untested.
- **NNUE `|mlpRaw|` residual as LMR/RFP complexity guard:** `NnueInference.cs` computes `scoreCp = skipCp + mlpRaw`; `|mlpRaw|` is unused.
- **Window-aware lazy MLP skip in QSearch / AlphaBeta:** Skip MLP computation when `skipCp` is safely outside the alpha-beta window margin.
- **Tap NNUE's compact 16-byte `L1` layer (+ `mlpRaw`) into `TimeNet` v4 & `PruneNet` v4:** Cheaper than tapping the 1024-dim accumulator (which failed offline in `PruneNet` Option A). `FlagNnueTap` / `tapK` already exists in the APRN header (unimplemented).
- **Feed `TimeNet` outputs + root `|mlpRaw|` into `StopNet` v3:** `StopNet.PopulateFeatures` currently only receives `stage1LogSoftRatio` (feature 0) from `TimeNet`.

### 1.2 `PruneNet` & Branch Pruning Follow-Ups
- **Root-distance safety guard scaled by `expectedDepth`:** Combine fixed remaining-depth floor (`depth >= 6..7`) with `ply >= max(2, expectedDepth / 4)` for hard cutoffs so LTC doesn't hard-prune near root.
- **Depth-scaled confidence threshold:** `threshold(depth) = base + slope * depth`.
- **Bidirectional continuous LMR modulation via `PruneNet`:** `rScaled += clamp(scale * logit, -1024, +2048)` to reduce dead branches and extend high-surprise branches.
- **On-demand `768 → 16` piece-square sum (Option B, NNUE-independent):** ~40–60 ns at `d>=6` if richer board features are revisited.
- **Open-source Stockfish `search.cpp` instrumentation** for exact board-level pruning labels (beyond the cross-engine teacher used in `v2.0.29`/`v2.0.30`).

### 1.3 `TimeNet` / `StopNet` / `ScaleNet` Follow-Ups
- **Dedicated `NextIterNet`:** 100% network capacity + more warm-TT data dedicated solely to predicting `next_iter_ms` (pushing `R²` past `0.331`), since `v2.0.19` proved 100% of `StopNet`'s ~`+20 Elo` came from Head 1.
- **7 new per-iteration `StopNet` features:** `top1_vs_top2_score_gap`, `second_best_node_frac`, `fail_low_count`, `fail_high_count`, `pv_length / currentDepth`, `tt_hashfull`, `log2_threads` + retrained Head 1 node-EBF.
- **Unified `TimeNet v3` (low-variance `v1` calibration + warm-TT features):** Replace self-imitated feedback loops.
- **Zero-feedback `TimeNet = null` telemetry collection:** Generate telemetry with flat analytical baseline + jitter to break self-imitation amplification.
- **Diverse sparring opponents in `label_sf_teacher.py`:** Move beyond Anak self-play to sparring vs `Laser`/`Clover`/`Seer`.
- **Outcome / regret-weighted `TimeNet` retraining:** Weight samples by actual best-move flips and eval swings where extra depth changed the played move.
- **Tier 3 LTC validation (`20+0.2` / `30+0.3`) of `StopNet` / `v2.0.19+`** and **standalone `TimeNet ON` vs `OFF` A/B on warm TT**.
- **Optional `ScaleNet` at shallow plies (`ply <= 2` / root)** (Q8 cached `P5.1d` was flat at `50.00%`).
- **Port `StopNet` & `TimeNet` to Stockfish** (`stockfish_timenet_stopnet_plan.md`): Two-gate port (`Gate 3A` doomed-iter stop, `Gate 3B` VoI) with right-censoring fix and logistic/linear baseline ablation.

### 1.4 NNUE Architecture & Training Data
- **Additional Leela datasets (not yet downloaded/used):** `farseerT74.binpack`, `T60T70wIsRightFarseer.binpack`, `dfrc_n5000.binpack`, or `linrock/test80-2024` as 5–10% mix or fresh 3B run.
- **Stronger Dual-Head MLP:** `SCReLU` on L1/L2 or wider `L1 = 32` using the fast AVX-512BW + NNZ kernel; also expand `16 → 32` king buckets.
- **Test `HL = 768` Pairwise** (25% faster accumulator updates, smaller L3 footprint) for speed/eval Pareto check.
- **Lower `λ_wdl` (e.g. `0.15`) pure-eval training** (`exp06_wdl_pure_eval`) and **Black defense oversampling** (`exp07_black_defense`).
- **Higher-node Anak self-play / search-leaf sampling:** Sample ~1 in 5,000 positions from Anak's own search and **relabel strictly with deep Stockfish** (or `nodes 15000+` with fixed `V2BinWriter.cs` — 4k-node self-play labels failed).
- **Lichess tactical puzzle ingestion (`ingest_puzzles.py`)** and **non-SF blindspot mining** (quiet eval jumps, Skip-vs-MLP head disagreement) as `.v2bin` booster sets.
- **Save float32 `.ckpt` via `--save-ckpt`** during fine-tunes to avoid int16/int8 round-trip quantization loss, and **measure quantization loss** on export.
- **Multi-Net Small-vs-Big disagreement oracle** (Master Plan `4.1`/`4.2`) and **Policy-guided LMR / root policy net** (`4.12`/`4.13`/`7.3`, `tools/zanak_policy/`).

---

## ⚡ Category 2: Search Heuristics, Pruning & Hybrid Architectures

### 2.1 Open Master-Plan & Tweakeroo Items
- **ShashChess-style Hybrid Root-MCTS + Alpha-Beta leaf** (Master Plan `5.7`) and **AxiomChess Adversarial Tactic Calculus (ATC)** confidence-gated root tactical prover (`7.1`, safe redesign of retired `BlunderWatchdog` / `BUG-03`).
- **Weakness-Finder "Danger Classifier" pruning brake** (`4.4`) trained on DuckDB plies.
- **Root-only Syzygy DTZ probing & blunder filtering** (`ply == 0`): Prevent win→draw/loss and draw→loss blunders without in-tree score cliffs; **DTZ-aware 50-move handling**.
- **Volatility-adaptive RFP / Futility / NMP margins** from `PredictedLogSoftRatio` computed at `Init`.
- **Near-root LMR modulation from `PredictedLogSoftRatio` (`ply <= 3` only)** (narrower than rejected global `VolLMR`).
- **Helper-thread `TimeNet` volatility-adaptive aspiration (`Threads=4`)** for Lazy SMP workers.
- **Unify `SearchRoot` LMR with interior `rScaled`** and **link `FutilityMarginD1D2`/`D3` into `base + slope * depth`**.
- **Persistent `CorrectionHistory` retune/fix:** Lower LR / smaller cap / drop unhashed `_contTable`/`_cont2Table` so `CorrectionHistory` can persist across moves instead of resetting per search (`v2.0.9`).
- **QSearch `TTFlags.Exact` pollution fix** (`QuiescenceSearch.cs`): Track `bestScore = standPat` separately from `alpha`, only store `Exact` when `alpha > originalAlpha`, and don't let `qsDepth > 0` TT entries skip `qsDepth == 0` check generation.
- **Root-only repetition trap under check:** Require 3-fold (or `ply > 2` for 2-fold) when root is in check.
- **Prerequisite-gated retries from Search Matrix:**
  - `3.5c` Major-Piece Correction History (after incremental `MajorKey`).
  - `3.12` Pure Unified History `MovePicker` (after richer history tables).
  - `1.4` 50-Move Scaling, `1.8` OCB `0.75x`, `1.9` VNMP, `3.11` Triple Singular Ext., `5.2` FHR, `6.4` Demote ProbCut-failed captures (at LTC / deeper search).
  - `2.9` Triangular PV Table (at 8–16+ thread SMP).
  - `5.8` Anti-Fortress Mode & `4.10` Fortress/Repetition Detector (analysis / LTC mode).
- **Double Singular Extension with open fail-soft verification bounds** (both unconditional and margin-based failed under narrow `[sBeta - 1, sBeta]`).
- **Fail-Soft Quiescence Search** (note: even with stand-pat clamping + selective `UpperBound` guards it failed in `v1.1.1` retry at `-18.06` Elo — low priority).

### 2.2 SPSA Tuning & Parameter Optimization
- **Warm-TT SPSA re-tune (`--batch pruning`, `history`, `extensions`, `time`):** Previous `v1.3.36–v1.3.38` SPSA runs executed on *cold TT* prior to `v2.0.8`'s `Warmup()` fix.
- **SPSA-tune `MlpThreshold` (`350`) and `EvalScale` (`200 / 220 / 240`)** on `v1.3.35+` (avoid 250g grid sweeps due to winner's curse).
- **Gruff loss-absorbing SPSA tuning loop** (`7.4`, 50/50 UHO + `weakness_training_blitz_st9.epd`).
- **`P4.5b` Late Fischer endgame divisor gated on `increment >= 150 ms`** (after `P4.5` failed at `5+0.05` due to `SafetyLagMs = 40 ms`).
- **Remaining unwired/hardcoded constants:** `NmpEvalDivisor`, `NmpDepthDivisor`, `SingularMinDepth`, `LateCaptureLmrThreshold`, `IirMinDepth`, history bonus curve shape (linear vs quadratic).
- **Direct Elo fine-tuning of `TimeNet`'s 33-weight `LogSoftRatio` head** (SPSA/CMA-ES under warm TT).

---

## 🚀 Category 3: Low-Level Hardware, Code Cleanup & Tooling

### 3.1 Low-Level Performance & Hardware
- **NativeAOT `win-x64-avx512` publish benchmark** (following `v2.0.26` wave).
- **1D flattening of remaining multi-dimensional search tables:** `_counterMoves[2, 64, 64]` → 1D `[8,192]`.
- **Zero-allocation `Board.IsLegal` without `MakeMove`/`UnmakeMove`.**
- **Decouple 8 KB `RepetitionTable` via separate value-type/pointer state stack** (never managed `ulong[]`), also unlocking cheap incremental `PawnKey`.
- **AVX-512 4-row register blocking in `ComputeHiddenLayer`** (AVX2 spilled YMM registers at `-39%` NPS; AVX-512 has 32 ZMM registers).
- **512-bit VNNI dot-product intrinsics (`AvxVnniInt16.V512` / `AvxVnniInt8.V512` / future `Avx512Vnni`):** .NET 11 exposes `AvxVnni` (128/256-bit) and `AvxVnniInt16.V512` / `AvxVnniInt8.V512` (Intel Arrow Lake / Lunar Lake+), not a standalone 512-bit `Avx512Vnni` (`vpdpwssd`/`vpdpbusd`) class for Zen 4/5 / Ice Lake. Revisit when targeting Intel Arrow Lake+ or when .NET exposes 512-bit `Avx512Vnni` (`vpdpbusd`/`vpdpwssd`).
- **Memory prefetching audit (`Sse.Prefetch0`)** across TT vs. history table probing.

### 3.2 Tooling, Diagnostics & Benchmarking
- **Additional multicore weakness profiles:** `smp4_blitz` (`10+0.1 [4t]`, 512 MB) and `smp4_ltc` (`30+0.3 [4t]`, 512 MB) are wired in `run_sub2800_bug_hunt.py` but not yet run.
- **Consume exported flywheel datasets** from the 13,944-game sub-2800 tournament: `tactical_blindspots.epd` (24 pos), `endgame_conversion.epd` (242 pos), `timenet_hard_negatives.jsonl` (509 records), `poison_openings.epd` (9 openings for `book.bin` audit).
- **Fix `tune_book.py` `prune_blunders`:** Account for draws `(wins + 0.5 * draws) / games` and add a minimum-1-move guard per position (preventing the `1. e4` wipe bug).
- **Fix `run_gauntlet.py` `ci95` calculation** (printed `± 1.4` instead of true logistic `± 19.0`) and run a **`10+0.1` CCRL gauntlet re-anchor** vs closest bracket (`Ethereal-13.00`, `Berserk-8`, `Koivisto-8.0`).
- **Fix `tools/anak_weakness_finder/` 2-ply attribution lag & eval-sign edge cases** in `ingest_pgn.py` / `oracle_analyzer.py`.
- **Extra DuckDB telemetry & auto regression EPDs:** Log `seldepth - depth`, `hashfull`, root PV flips, `tbhits`, and time-vs-complexity; auto-export single-ply blunder drops as search regression EPDs.
- **Optional `--ollama-model` narrative summary hook** in `bug_detector.py` / `deep_bug_analyzer.py` (wired, unused).
- **Offline dataset dedup with `System.IO.Hashing` (`XxHash3`) & `CommunityToolkit.HighPerformance` (`SpanOwner<T>`)** (data prep only, not engine hot paths).

### 3.3 Code & Documentation Cleanup
- **Audit leftover dead code:** `ExpertRouting.cs` / `PawnTopology.cs`, legacy `V2` naming suffixes in `Anak.Data.Nnue`, dead `SearchHeuristics.LmrTable` / `NnueConstants.WeightScale`, unused `Zanak` code (`ZapSearch.TestLeaderRefutations`, `_compatTt` 16 MB, etc.), and `dotnet format` on `ZapPolicy.cs` / `ZapTranspositionTable.cs`.
- **Documentation sync:** Update `docs/NNUE_TRAINING_ROADMAP.md` (still describes old 8-net setup), `docs/BENCHMARKING_POLICY.md` (Tier 1 says `1+0.01` vs `AGENTS.md` `3+0.03`), add `MlpThreshold` to `README.md` UCI table, and add `ZANAK_RELEASE_v1.0.0.md` if needed.
- **Delete legacy `micro.binpack` / `volatility.binpack` download hooks** (~8.6 GB) from `download_data.py` / `preprocess.py`.

---

## 🗄️ Historical / Obsolete Items (Kept for Context)

- **OBSOLETE — 6-Way Expert MoE Retraining & Routing (`open`/`closed`/`endgame`/`queenless`/`imbalance`/`attack`):** Removed in `v1.2.0`; replaced by Shared-FT Dual-Head NNUE with 8 material-phase output buckets.
- **OBSOLETE — `micro.nnue` / `volatility.nnue` Tactical Watchdog & Dual-Accumulator Re-introduction:** Removed in `v1.2.0`; `BlunderWatchdog` retired after `v1.0.19` post-mortem (`-52.5` Elo MTC) and Proposals A/C failed.
- **OBSOLETE — Dedicated Tactical Move Generator Scoped to Blunder Checker:** Target Blunder Checker no longer exists.
- **OBSOLETE — `MCTSEngine` / `NodeArena` policy-prior net:** Removed in `v1.0.22`.
- **DONE — Weakness-Guided Fine-Tunes (ST9, DuckDB, GPU hard-example mining):** Validated in `v1.2.17`–`v1.2.21` and `v1.3.5`.
- **DONE — Refined ProbCut (`TryProbCut`):** Present in `AlphaBetaEngine.cs` (`!cutNode` gating `v1.3.1`, MVV-LVA ordering `v1.3.12`).
