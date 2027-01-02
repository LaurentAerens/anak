# Anak Chess Engine — Failed Experiments & Revisit Archive

This document preserves the hypotheses, match results, root-cause analyses, and future revisit conditions for all optimization candidates, pruning ideas, neural network experiments, and search heuristics that were experimentally tested and rejected, reverted, aborted, or finished flat.

> [!NOTE]
> **Coverage:** Backfilled through **`v2.0.32` (2027-01-01)** from all 70+ Antigravity project chats (Oct 19, 2026 – Jan 1, 2027).
>
> **Historical SPSA Caveat:** Early SPSA runs (including `v0.0.4`'s 1,500-game run and `v0.0.5` Step 3.4's 9,000-game run) were silently affected by a path-with-spaces launch failure in `spsa.py` that fell back to `_simulate_mock_match` instead of real `fastchess` games. Fixed on 2026-10-24 (relative paths + hard error on 0 games).

---

## 📊 Summary of Rejected Experiments — `v2.1.0` to `v2.1.2` (Jan 2, 2027)

### SIMD / AVX-512 & AVX2 Kernel Micro-Optimizations (Zen 5, `bench 13`, 1,429,590 nodes)

| Date / Ref | Candidate / Hypothesis | Target | Test Config | Result | Root Cause | Status |
| :---: | :--- | :---: | :---: | :---: | :--- | :---: |
| **2027-01-02** | **QSearch `TTFlags.Exact` Pollution & `qsDepth == 0` Check-Gen TT Guard** (`!bestMove.IsNull` for `Exact`, require `entry.Depth > 0` for `Exact`/`UpperBound` cutoffs at QS root) | QSearch / TT | T1 `3+0.03`, 250g vs `v2.1.2` | **-29.25 ± 26.00** (`-48.78 nElo`, 45.80%, 41W/62L/147D, LOS 1.32%) | Disallowing `Depth == 0` `Exact`/`UpperBound` cutoffs at `qsDepth == 0` + demoting `standPat`-only entries to `UpperBound` caused heavy QS re-expansion. | ❌ Hard Regression, Reverted |
| **2027-01-02** | **AVX-512 4× ZMM Accumulator Unroll** (`AddFeature16`, `SubAddFeature16`, `SubSubAddFeature16`, `SubSubAddAddFeature16` unrolled 2× → 4× `Vector512` + 32-short tail) | AVX-512BW | `bench 13` (3× median, `SimdTarget=avx512`, Zen 5) | **-2.3% NPS** (`974 ms` vs `952 ms` baseline; `1,468k` vs `1,502k` nps) | Larger `AggressiveInlining` method bodies bloated caller (`UpdateMove` / `UpdateNonKingMove`) I-cache footprint vs Zen 5's tight 2× ZMM (128 B) loop. | ❌ Reverted |
| **2027-01-02** | **AVX-512 4-Way `ComputeDualHeadL1` Unroll** (`accA..accD` with `while (BitOperations.PopCount(mask) >= 4)`) | AVX-512BW | `bench 13` (3× median, `SimdTarget=avx512`, Zen 5) | **-3.0% NPS** (`980 ms` vs `952 ms` baseline; `1,459k` vs `1,502k` nps) | Pairwise activations are very sparse (~3–8 bits set per 64-bit mask), so `PopCount >= 4` added extra `popcnt`/branch overhead and dumped 1–3 chunks into a slower single-chunk tail loop vs the original 2-way `mask & (mask - 1)` loop. | ❌ Reverted |
| **2027-01-02** | **AVX2 Unrolled `sub = 0, 1` in `ComputePairwiseAndSkip`** (duplicating the 32-element inner loop body alongside dual `vSum0`/`vSum1`) | AVX2 | `bench 13` (3× median, `SimdTarget=avx2`, Zen 5) | **-1.5% to -3.0% NPS** (`1,011–1,016 ms` vs `985–996 ms`) | AVX2's 16-YMM register file spilled under the doubled loop body. Keeping the compact `for (int sub = 0; sub < 2; sub++)` loop with dual `vSum0`/`vSum1` won (`985–991 ms`). | ❌ Reverted (compact dual-`vSum` kept in `v2.1.2`) |

---

## 📊 Summary of Rejected Experiments — `v2.0.20` to `v2.0.32` (Dec 23, 2026 – Jan 1, 2027)

### Cross-Net Signal Reuse (`NNUE`, `PruneNet`, `TimeNet`, `StopNet` vs `v2.0.30`–`v2.0.32`)

| Date / Ref | Candidate / Hypothesis | Phase | Test Config / Games | Elo Delta / Result | LOS / LLR | Status |
| :---: | :--- | :---: | :---: | :---: | :---: | :---: |
| **2027-01-01** | **Root NNUE `\|mlpResidual\|` `TimeNet` Budget Modulation** (`×1.12` if `>=60 cp`, `×0.94` if `!inCheck && <=15 cp`) | TimeNet / NNUE | T1 `3+0.03` 250g: `+29.25` (LOS 99.5%); T2 `5+0.05` early-stopped @ 526g vs `v2.0.32` | **-17.85 ± 16.03** (`-33.15 nElo`, 47.43%, 95W/122L/309D; skewed clock pacing) | 1.43% | ❌ Early-Stopped & Reverted |
| **2027-01-01** | **`StopNet v3` (22f: + `TimeNet` `Volatility`/`Crisis`/`Ebf` + root `\|mlpResidual\|`)** | StopNet / Cross-Net | Offline 1.36M rows (`AUC +0.0022`, `R² +0.0080`); T1 `3+0.03` 250g: `-1.39`; T2 `5+0.05` early-stopped @ 3,840g vs `v2.0.32` | **-4.89 ± 5.88** (`-9.13 nElo`, 49.30%, 818W/872L/2150D) | 5.16% / LLR -0.63 | ❌ Early-Stopped & Reverted |
| **2027-01-01** | **`PruneNet v4` with NNUE `mlpResidual` (`f[21]`/`f[25]`, both thresholded `T=350` & unconditional `T=0`)** | PruneNet / NNUE (Offline) | Offline R2 Exact-Beta Val & Held-Out Test (`5.12M` rows) vs `v2.0.30` | Val matched fire: `49.53%` vs `52.56%` saved, `13` vs `9` SF traps; Test `d>=7` wBCE `0.4581` vs `0.4481` | — | ❌ Rejected offline |
| **2027-01-01** | **QS-Only Additive Window MLP Skip** (`\|skipCp\| >= 350 \|\| skipCp >= β+250 \|\| skipCp <= α-250`) | NNUE / QSearch | T1 `3+0.03` 250g: `+18.08` (LOS 93.3%); T2 `5+0.05` 4,000g vs `v2.0.30` | **-0.69 ± 5.71** (`-1.31 nElo`, 49.90%, 837W/845L/2318D) | 40.57% / LLR -0.15 | ❌ Reverted (flat) |
| **2027-01-01** | **Window-Aware Lazy MLP Skip (AlphaBeta + QS replacing `\|skipCp\| >= 350`)** | NNUE / Search | T1 `3+0.03`, 250g vs `v2.0.30` | **-19.48 ± 25.74** (`-32.71 nElo`, 47.20%, 46W/60L/144D; window-dependent `StaticEval`) | 6.83% | ❌ Reverted |

### PruneNet, MoveLmrNet & Search Branch Pruning (vs `v2.0.26`–`v2.0.29`)

| Date / Ref | Candidate / Hypothesis | Phase | Test Config / Games | Elo Delta / Result | LOS / LLR | Status |
| :---: | :--- | :---: | :---: | :---: | :---: | :---: |
| **2027-01-01** | **PruneNet v3 SPSA Tuning** (`250/250/147/3 → 262/239/149/4`) | Tuning | `5+0.05`, 1,000g vs untuned `v3` | **0.00 ± 11.68** (217W/217L/566D) | Flat | ❌ Kept defaults (UCI opts retained) |
| **2026-12-31** | **#3 Guarded Extended Razoring** (`d=3..4`, `ply>=3`, `LogitFailLow >= 1.0` + QS verify) | Pruning / PruneNet | T1 `3+0.03` 250g: `+19.48`; T2 `5+0.05` 4,000g vs `v2.0.29` | **-5.13 ± 5.72** (`-9.64 nElo`, 49.26%, 820W/879L/2301D) | 3.96% / LLR -0.71 | ❌ Reverted |
| **2026-12-31** | **#2 Gray-Zone RFP** (`d=5..6`, `ply>=3`, `emb>=220`, `t=1.80`) | Pruning / PruneNet | T1 `3+0.03` 250g: `+5.56`; T2 `5+0.05` aborted @ 980g vs `v2.0.29` | **-11.70 ± 12.11** (`-6%` NPS) | 2.9% | ❌ Aborted & Reverted |
| **2026-12-31** | **PruneNet v3 (`t=2.17f` matched fire-rate)** | PruneNet | T1 `3+0.03`, 250g vs `v2.0.29` | **-6.95 ± 21.96** (49.00%, 51W/56L/143D) | — | ❌ Rejected (`t=1.47f` shipped as `v2.0.30`) |
| **2026-12-31** | **PruneNet v3b** (`87k` Hard SF-Veto `2.0x` + SF-Confirmed `1.5x`, `t=0.89`) | PruneNet | T1 `3+0.03`, 250g vs `v2.0.29` | **-9.73** (48.60%) | 19.2% | ❌ Rejected & Reverted |
| **2026-12-31** | **Pure SF `87k` Specialist** (`t=0.47`, 100% SF labels, 0% Anak) | PruneNet | T1 `3+0.03` 250g: `+9.73`; T2 `5+0.05` 4,000g vs `v2.0.28` | **-0.43 ± 5.68** (49.94%, 837W/842L/2321D) | 44.0% | ❌ Neutral (not shipped) |
| **2026-12-31** | **Anak + SF 50/50 Soft Mix** (`t=2.82`) | PruneNet | T1 `3+0.03`, 250g vs `v2.0.28` | **0.00** (50.00%) | — | ❌ Neutral (not promoted) |
| **2026-12-31** | **F2-V2 Guarded Extended RFP `d=7..10`** (widened depth band) | Pruning / PruneNet | T2 `5+0.05`, 4,000g vs `v2.0.26` | **-6.08 ± 5.74** (`-11.40 nElo`, 49.12%, 831W/901L/2268D) | 1.9% | ❌ Rejected (`d=7..8` kept) |
| **2026-12-31** | **F1 / Exp 4b Gentle `LMR Regret Net`** (`scale=900, d>=7`) | LMR / NN | T1 `50k`: `+11.1`, `3+0.03`: `+4.2`; T2 `5+0.05` 4,000g vs `v2.0.26` | **-6.08 ± 5.61** (`-11.67 nElo`, 49.12%, 804W/874L/2322D) | 1.7% | ❌ Rejected & Removed |
| **2026-12-31** | **Exp 4a `LMR Regret Net`** (`scale=1800`) | LMR / NN | `50k` nodes (250g) vs `v2.0.26` | **-4.2** (49.40%, `-30.5%` bench 14 nodes) | — | ❌ Rejected (too aggressive) |
| **2026-12-31** | **F3 / Exp 2 Residual/Orthogonal `MoveLmrNet`** (`scale=600, d>=7`) | LMR / NN | T2 `5+0.05`, 4,000g vs `v2.0.26` | **-4.17 ± 5.78** (`-7.77 nElo`, 49.40%, 823W/871L/2306D) | 7.9% | ❌ Rejected & Removed |
| **2026-12-31** | **Exp 5 Node-Entropy / Sharpness LMR** | LMR / NN | Screening (`50k` / `bench 14`) vs `v2.0.26` | **+1.4** (50.20%, `-0.7%` NPS) | — | ❌ Neutral (not promoted) |
| **2026-12-31** | **`MoveLmrNet` v1 (`tiny_16_pruned`)** (`scale=900, d>=6` / `scale=300, d>=7`) | LMR / NN | `50k` nodes (250g) vs `v2.0.26` | **-12.5** (48.20%) / **-1.4** (49.80%); `200k`: `+7.0` | — | ❌ Removed in cleanup |
| **2026-12-31** | **PruneNet Patch B** (Soft + 99.9% Hard Fail-High Cutoff, `d>=7`) | PruneNet | `3+0.03` (250g) / `50k` nodes (250g) vs `v2.0.26` | **-4.2** (49.40%) / **-11.1** (48.40%) | — | ❌ Rejected |
| **2026-12-31** | **PruneNet Patch A** (Soft NMP + LMR modulation, `d>=6`) | PruneNet | `3+0.03` (250g) vs `v2.0.26` | **0.0** (50.00%, `-7.8%` NPS) | — | ❌ Neutral / Superseded |
| **2026-12-31** | **PruneNet Soft-Only (`d>=7`, no hard cutoff)** | PruneNet | `50k` nodes (250g) vs `v2.0.26` | **0.0** (50.00%, 63W/63L/124D) | — | ❌ Neutral |
| **2026-12-31** | **Option A: Tapped NNUE Accumulator (`2048→K`) in `PruneNet`** | PruneNet (Offline) | Offline ablation (`K ∈ {4,8,16}`) | `17.69%` saved vs `18.33–18.86%` scalars-only | — | ❌ Rejected offline |

### C# NPS Micro-Optimizations (2026-12-30, vs `v2.0.26` baseline `bench 13/14`)

| Ref | Candidate | Test Config | Result | Status |
| :---: | :--- | :---: | :---: | :---: |
| **2026-12-30** | L2/Out register fusion, split-perspective `ComputePairwiseAndSkip`, 4× `NnueAccumulator` unroll, extra `ref` hoisting in `AlphaBeta<TNode>`, `CorrectionHistory` `DefaultLimit` fast-path, `TranspositionTable.TryGetRaw`, `Board.MakeMove`/`UnmakeMove` `Vector256`, `MoveGenerator` hoisted `ref Move buf`, `SEE` `unsafe` rewrite, `IsSquareAttacked` 3-way fusion | `bench 13/14 1 64` (median NPS) | Regressed median NPS (register spills / cache pressure) | ❌ Reverted |
| **2026-12-30** | `GivesCheck` vacated-ray gating | `VerifyGivesCheckEquivalence` | Failed synthetic pos 62 (enemy king already in check) | ❌ Failed equiv., Reverted |

### TimeNet, StopNet, ScaleNet & Time Management (2026-12-23 – 2026-12-28)

| Date / Ref | Candidate / Hypothesis | Phase | Test Config / Games | Elo Delta / Result | LOS / LLR | Status |
| :---: | :--- | :---: | :---: | :---: | :---: | :---: |
| **2026-12-28** | **`P2.10` (global)** — Warm-TT SF disagreement blend (`240g`, `20.8k` rows, `12x`) | TimeNet | Fast 4-Bucket (1,150g) vs `v2.0.21` | `5+0.05`: **-9.73**; `15+0`: **-15.30**; `20+0.2`: `+10.43` (`+6.95` @ 400g); `40/10`: `+17.39` (`-2.61` @ 400g) | — | ❌ Global rejected (Head 1 grafted into `v2.0.23`) |
| **2026-12-28** | **`P2.9`** — Scaled counterfactual SF fine-tune (`2,760g`, `3,129` `RECOVERED` @ `25x`) | TimeNet | Fast 4-Bucket (1,150g) vs `v2.0.21` | **48.91%** (`5+0.05`: `-15.30`, `20+0.2`: `+12.17`, `15+0`: `-12.51`, `40/10`: `-1.74`) | — | ❌ Reverted (LTC only) |
| **2026-12-28** | **`P3.2` / `P3.2b`** — `StopNet v2 VoI` continuous `SoftLimitMs` (`[0.85x, 1.18x]`) | StopNet | `P3.2` 4-Bucket 2,300g (`49.78%`); `P3.2b` `5+0.05` 1,000g (`49.60%`) | `P3.2` 2,300g: `5+0.05`: `+6.25`, `20+0.2`: `-2.61`, `15+0`: `-6.95`, `40/10`: `-13.03`; `P3.2b`: **-2.78 ± 9.34** | Combined `5+0.05` 3k: `+3.47` (83.2%) | ❌ Reverted (borderline) |
| **2026-12-28** | **`P5.1d`** — Q8 2,048-entry material-cached `ScaleNet` (~1 ns hit) | ScaleNet | `5+0.05`, 500g | **0.00 ± 14.03** (50.00%, 65W/65L/370D) | — | ❌ Reverted (flat) |
| **2026-12-27** | **`P5.1c`** — 2-ns distilled integer OCB + 0-pawn-no-queen rule | ScaleNet | T2 `5+0.05`, 4,000g | **-1.48 ± 4.87** (49.79%, 474W/491L/3035D) | 27.62% / LLR -0.28 | ❌ Reverted (flat) |
| **2026-12-26** | **`P5.1b`** — Drawish-only `ScaleNet` (`<0.85`, `<=12` pc, 35% blend) | ScaleNet | `50k` nodes (500g): `+6.25`; T2 `5+0.05` aborted @ 3,336g | **-6.77 ± 5.34** (49.03%, float32 MLP leaf NPS tax) | 0.65% | ❌ Aborted & Reverted |
| **2026-12-25** | **`P5.1a`** — Full-strength `ScaleNet` (2.02M endgames, `2,904 B`) | ScaleNet | `50k` nodes, 500g | **-10.43 ± 14.82** (48.50%) | 8.38% | ❌ Reverted |
| **2026-12-26** | **`P2.8d`** — Surgical `ATMN v3` Head 1 `LongFischer` (`538k` `v22` rows only) | TimeNet | `20+0.2`, 400g vs `v2.0.21` | **0.00 ± 11.30** (50.00%, 36W/36L/328D) | — | ❌ Reverted |
| **2026-12-25** | **`P5.2`** — Low-time scramble policy (`<100 ms / <1x inc`, clamp `[0.55x, 1.15x]`) | Time Mgmt | Fast 4-Bucket (1,150g) vs `v2.0.21` | **49.57%** (`5+0.05`: `-11.12`, `20+0.2`: `+6.95`, `15+0`: `-4.17`, `40/10`: `+8.69`) | — | ❌ Reverted (OOD `<500 ms`) |
| **2026-12-25** | **`P4.2`** — Root-prior LMR modulation (`_rootLmrBias ±0.25 ply`) | LMR / TimeNet | T1 `3+0.03`, 250g vs `v2.0.21` | **-12.51 ± 22.25** (48.20%) | 13.46% | ❌ Reverted |
| **2026-12-25** | **`P2.6`** — Counterfactual SF fine-tune (`360g`, `440` `RECOVERED` @ `400x`) | TimeNet | Fast 4-Bucket (1,150g) vs `v2.0.21` | **49.17%** (`5+0.05`: `-11.12`, `20+0.2`: `-3.47`, `15+0`: `+4.17`, `40/10`: `-6.95`) | — | ❌ Reverted (overfit) |
| **2026-12-25** | **`P2.5g`** — 4-regime centering (`SD/CYC/ShortFIS/LongFIS`, `R²=0.5900`) | TimeNet | Fast 4-Bucket (1,150g) vs `v2.0.21` | **49.61%** (`5+0.05`: `-0.69`, `20+0.2`: `+12.17`, `15+0`: `-5.56`, `40/10`: `-19.13`) | — | ❌ Neutral (self-imitation ceiling) |
| **2026-12-25** | **`P2.5f`** — True-crisis `sd_ed50` (`y0_scale=0.90`, `R²=0.5840`) | TimeNet | Fast 4-Bucket (1,150g) vs `v2.0.21` | `5+0.05`: **-9.04**; `20+0.2`: `+10.43`; `15+0`: `+4.17`; `40/10`: `0.00` | — | ❌ Superseded by `P2.5g` |
| **2026-12-25** | **`P2.5e`** — `v2.0.21`-matched regime targets (`y0_scale=0.85`, `R²=0.5886`) | TimeNet | Fast 4-Bucket (1,150g) vs `v2.0.21` | **49.87%** (`5+0.05`: `-6.25`, `20+0.2`: `0.00`, `15+0`: `+5.56`, `40/10`: `+3.47`) | — | ❌ Flat |
| **2026-12-25** | **`P2.5d`** — Per-regime centering (`SD=0.86, CYC=0.94, FIS=0.93`, `y0_scale=0.65`) | TimeNet | Fast 4-Bucket (1,150g) vs `v2.0.21` | **47.65%** (`-17.39 / -15.65 / -13.90 / -17.39`) | — | ❌ Rejected |
| **2026-12-24** | **`P2.5b`** — `TimeNet v2.2` clean (`sf_stretch=0.0`, `R²=0.5838`) | TimeNet | 4-Bucket (2,300g) vs `v2.0.21` | **49.15%** (`-4.52 / -6.95 / -4.86 / -9.56`) | — | ❌ Reverted (feedback amp.) |
| **2026-12-24** | **`P2.5a`** — `TimeNet v2.2` (`sf_stretch=0.20`, `R²=0.5748`, `71.4%` crisis rate) | TimeNet | 4-Bucket (2,300g) vs `v2.0.21` | **48.30%** (`-15.65 / -6.95 / -12.51 / -6.08`) | — | ❌ Reverted |
| **2026-12-23** | **`P4.5`** — Late Fischer endgame divisor `22 → 14` (`<=12` pc, `inc>0`) | Time Mgmt | T2 `5+0.05`, aborted @ 1,202g | **-7.52 ± 10.28** (48.92%, 240W/266L) | 7.58% / LLR -0.31 | ❌ Aborted & Reverted |
| **2026-12-23** | **`P3.1`** — `StopNet v2 VoI` binary early-stop cliff (`ChangeTenths=40`) | StopNet | T1 `3+0.03`, 250g vs `v2.1.0` | **-22.27 ± 25.70** (46.80%, 48W/64L/138D) | 4.40% | ❌ Hard Regression, Reverted |
| **2026-12-23** | **`P4.3`** — Intra-iteration mid-ply sunk-cost abort in `SearchRoot` | Time Mgmt | T2 `5+0.05`, 4,000g vs `P2.4` | **-0.26 ± 5.82** (49.96%, 841W/844L/2315D) | 46.50% / LLR -0.10 | ❌ Reverted (flat) |
| **2026-12-23** | **`P4.1`** — TimeNet v2 `PredictedVolatility` driving aspiration windows | TimeNet / Search | T2 `5+0.05`, 4,000g vs `P2.4` | **-2.78 ± 5.74** (49.60%, 844W/876L/2280D) | 17.11% / LLR -0.41 | ❌ Reverted |
| **2026-12-23** | **`P4.0`** — Blind `SoftScaleClampMin/Max` `65/161 → 45/220` | TimeNet | T1 `3+0.03`, 250g | **-5.56 ± 23.13** (49.20%) | — | ❌ Rejected |
| **2026-12-23** | **`P1.1`** — `StopNetNodes` (`StopNetDoomedPct=100`) | StopNet | T2 `5+0.05`, 4,000g vs `v2.0.20` | **-5.56 ± 5.15** (49.20%, 860W/924L/2216D) | 1.71% / LLR -0.84 | ❌ Fixed by `P1.1b` (`85%`) |
| **2026-12-23** | **3-layer `SCReLU` Pareto sweeps** (`StopNet 64x32x16`, `TimeNet 128x64x32`) | NN Offline | Offline validation | `StopNet R²=0.0046` (vs `0.2814`); `TimeNet MAE 1.256p` (vs `1.184p`) | — | ❌ Rejected offline |
| **2026-12-23** | **Naive `CorrectionHistory` `/ (ScaleFactor * 5)` normalization** | Search / CorrHist | `3+0.03` 1T (250g): `-1.39`; `10+0.1` 4T (60g) vs `v2.0.19` | **-29.0 ± 32.8** (45.83%, 27.5/60) | — | ❌ Rejected (replaced by residual gravity in `v2.0.20`) |

---

## 📊 Summary of Rejected Experiments — `v2.0.0` to `v2.0.19` (Dec 20 – Dec 23, 2026)

| Date / Ref | Candidate / Hypothesis | Phase | Test Config / Games | Elo Delta / Result | LOS / LLR | Status |
| :---: | :--- | :---: | :---: | :---: | :---: | :---: |
| **2026-12-22** | **`StopNetChangeTenths = 10`** (`1.0%` `P(change)`) | StopNet | `5+0.05`, 2,000g vs `v2.0.18` (`20`) | **+0.35 ± 7.85** (50.05%, 417W/415L/1168D) | 53.45% | ❌ Reverted (`0` shipped in `v2.0.19`) |
| **2026-12-22** | **`StopNet` SPSA-tuned thresholds** (`41 / 42 / 100`) | Tuning / StopNet | `5+0.05`, 2,000g vs `v2.0.16` (`40/45/100`) | **-6.25 ± 7.52** (`-12.68 nElo`, 49.10%, 411W/447L/1142D) | 5.14% | ❌ Rejected |
| **2026-12-22** | **TimeNN #2 Volatility-adaptive aspiration re-search widening** | TimeNet / Search | `5+0.05`, 2,000g vs `v2.0.14` | **-0.52 ± 8.12** (49.93%, 445W/448L/1107D) | 45.00% | ❌ Reverted |
| **2026-12-22** | **TimeNN #1 Complexity-dampened mid-search extensions** (`DampenedExtensionScale`) | TimeNet / TM | `5+0.05`, 2,000g vs `v2.0.14` | **0.00 ± 7.75** (50.00%, 448W/448L/1104D) | 50.00% | ❌ Reverted (flat) |
| **2026-12-22** | **Phase 1.3 Analytical history denominator fix** | TimeNet | `5+0.05`, stopped @ 360g vs `v2.0.12` | **-18.35 ± 17.50** | 1.97% | ❌ Reverted |
| **2026-12-22** | **Phase 2.1 Empirical EMA branching-factor (`emaEbf`) doomed-iter cutoff** | Time Mgmt | `5+0.05`, 2,000g vs `v2.0.12` | **-2.78 ± 7.75** (49.60%, 437W/453L/1110D) | 24.10% | ❌ Reverted (superseded by `StopNet`) |
| **2026-12-22** | **TimeNet v2 core — Run 2** (zero-centered pure `y0`, `R²=0.4286`, `MAE=1.091p`) | TimeNet | `5+0.05`, early-stopped @ 522g vs `v2.0.12` | **-26.68 ± 16.40** | 0.07% | ❌ Reverted (high `y0` variance) |
| **2026-12-22** | **TimeNet v2 core — Run 1** (blended `0.35 * t_conv`, `R²=0.4004`) | TimeNet | `5+0.05`, stopped @ 520g vs `v2.0.12` | **-31.49 ± 15.66** | 0.00% | ❌ Reverted (`y0` mean crushed) |
| **2026-12-21** | **Ablation: `TT+Hist` (keep `CorrectionHistory`) vs `TT-Only`** | Warmup / CorrHist | 200g diag (`3+0.03` / `5+0.05`) | **`3+0.03`: -15.65 ± 29.85**; **`5+0.05`: -56.07 ± 30.09** | 0.01% (`5+0.05`) | ❌ Confirmed persistence bug |
| **2026-12-21** | **Naive `Warmup()` fix** (keep TT + ALL histories incl. `CorrectionHistory`) | Warmup / CorrHist | `5+0.05`, stopped @ 1,402g vs `v2.0.7` | **-3.72 ± 11.61** (despite `+1.78` plies avg depth) | — | ❌ Fixed by resetting `CorrHist` (`v2.0.9`) |
| **2026-12-21** | **`VolLMR` — Global Volatility-Adaptive LMR** (`PredictedLogSoftRatio`) | TimeNet / LMR | `5+0.05`, 2,000g vs `v2.0.4` | **-1.22 ± 7.89** (284W/291L/1425D) | LLR -0.11 | ❌ Reverted |
| **2026-12-21** | **`MLP-128x64` (`timenet_128x64.bin`, 45.2 KB) vs `MLP-64x32`** | TimeNet | `5+0.05`, cancelled @ 796g vs `v2.0.4` | **-10.48 ± 11.45** (102W/126L) | 3.6% | ❌ Rejected |
| **2026-12-21** | **Horizon-Aware Selectivity** (`ProbCut/Singular +1` when `expectedDepth <= 11`) | Search / TM | `5+0.05`, 2,000g vs `v2.0.4` | **-2.43 ± 7.21** (294W/308L/1398D) | 25.4% / LLR -0.20 | ❌ Reverted |
| **2026-12-21** | **Early-depth `CheckMask` relaxation** (`8191` while `d <= expectedDepth - 4`) | Time Mgmt | `5+0.05`, 2,000g vs `v2.0.4` | **-0.17 ± 6.99** (303W/304L/1393D) | LLR -0.05 | ❌ Reverted (flat) |
| **2026-12-21** | **Pure `TimeNetMode=Full` (no Phase 2B)** vs analytical baseline | TimeNet | `10+0.1`, 250g vs `v2.0.0` | **-2.78 ± 20.76** (49.60%, 39W/41L/170D) | — | ℹ️ Parity baseline |

---

## 📊 Summary of Rejected Experiments — `v1.3.33` to `v1.3.38` (Dec 18 – Dec 20, 2026)

### SPSA Batches (vs `v1.3.37`, tuned at `3+0.03`, validated at `5+0.05`, 4,000g)

| Date / Ref | Batch | Params Shifted | Result (`5+0.05`, 4,000g) | LOS / LLR | Status |
| :---: | :--- | :--- | :---: | :---: | :---: |
| **2026-12-20** | **SPSA `--batch pruning`** (80 steps × 32g) | `LmpBase 4→5`, `LmpMultiplier 3→5`, `SeeCaptureMargin 63→59`, `SeeQuietMargin 35→38`, etc. | **-7.56 ± 6.21** (`-13.11 nElo`, 48.91%, 874W/961L/2165D) | 0.85% | ❌ Rejected & Reverted |
| **2026-12-20** | **SPSA `--batch extensions`** (60 steps × 32g) | `IirMinDepth 4→2`, `IirDepthDiff 4→5`, `NmpBase 4→5` | **+0.26 ± 6.19** (`+0.45 nElo`, 903W/900L/2197D) | 53.29% / LLR -0.04 | ❌ Neutral, Reverted |
| **2026-12-20** | **SPSA `--batch history`** (80 steps × 32g) | `HistoryBonusSlope 300→305`, `CorrHistDivisor 2031→2047`, `CorrHistMax 126→121`, etc. | **-1.56 ± 6.23** (`-2.70 nElo`, 907W/925L/2168D) | 31.14% / LLR -0.25 | ❌ Rejected & Reverted |

### NNUE Training Experiments (15 Rejected Runs, Dual-Head `0x0005` vs `v1.3.33`–`v1.3.35`)

| Experiment | Hypothesis / Setup | EMA Val Loss | Tier 1 (`50k` nodes, 250g) | Tier 2 (`5+0.05` SPRT) | Status / Root Cause |
| :--- | :--- | :---: | :---: | :---: | :--- |
| **`exp_scale450`** | `--scale 450` on `1B` (matched fitted `K=450`), 2 ep | `0.004461` | `+8.34 ± 26.99` (51.20%) | **-4.29 ± 9.73** (49.38%, 1,538g, LOS 19.35%) | ❌ Compressed evals vs search margins |
| **`exp_weakness_5pct`** | `1B` + 56,968 old DuckDB weakness leaves (`×880`), 2 ep | `0.004748` | **-12.51** (48.20%, LOS 19.14%) | — | ❌ `880×` repeat overfit stale rows |
| **`exp_mlp_focus`** | `--mlp-far-weight 0.10` on `\|cp\| > 450`, 2 ep | `0.009014` | — (aborted pre-match) | — | ❌ Broke Skip/MLP co-calibration |
| **`exp_d10_d11_polish`** | Polish on `200M` d10/d11-only (no `1B` anchor), 3 ep | `0.004007` | **-26.46** (46.20%, LOS 3.13%) | — | ❌ Distribution shift (`K=470`) |
| **`exp_wdl50`** | `--wdl 0.50` (up from `0.35`) on `1B`, 2 ep | `0.007875` | `+15.30 ± 26.80` (52.20%) | **-2.78 ± 8.93** (49.60%, 2,000g, LOS 27.09%) | ❌ Early lead reversed by 2k games |
| **`exp_d11_hard_anchor`** | `1B` + `11.27M` d10/d11 hard-mined (`×3`), 2 ep | `0.004715` | **-6.95** (49.00%, LOS 32.32%) | — | ❌ Lower val loss ≠ Elo |
| **`exp_anak_selfplay`** | `1B` + `3M` Anak 4k-node self-play (`×15`), 2 ep | `0.004741` | **-22.27** (46.80%, LOS 7.03%) | — | ❌ 4k-node labels too noisy vs SF d9–11 |
| **`exp_skip_aux05`** | `--skip-aux 0.05` (down from `0.20`), `LR 5e-5`, 2 ep | `0.004711` | **0.00** (50.00%) | — | ❌ Flat; flag reverted |
| **`exp_leela_ft`** | Warm-start on `leela_farseer_t76` alone (`--scale 250`) | `0.010765` | **-23.66** (46.60%) | — | ❌ Lost `1B` anchor; `K=280` mismatch |
| **`exp_fresh_2b_sf1b_leela1b`** | Fresh net on `1B SF + 1B Leela T76 (K=450)`, 6 ep | `0.004968` | **-13.90 ± 32.74** (48.00%) | — | ❌ Under-trained (20 ep shipped `v1.3.35`) |
| **`exp_v1334_weakness`** | `v1.3.34` + `500M SF + 500M Leela` + `29.6k` weakness (`×35`) | `0.010643` | **-1.39 ± 27.43** (49.80%) | — | ❌ Flat vs `v1.3.34` |
| **`exp_v1334_tune_2b`** | `v1.3.34` + `1B SF + 1B Leela T76`, 1 ep | `0.004891` | `+2.78 ± 28.37` (50.40%) | **-3.96 ± 12.98** (49.71%, 856g) | ❌ Stopped & rejected |
| **`exp_2b_cont_20ep`** | `v1.3.35` warm-start on `1B SF + 1B Leela`, Ep 4 best | `0.004921` | `+9.73 ± 27.40` (51.40%) | **-6.59 ± 8.73** (49.05%, 2,056g, LOS 6.93%) | ❌ Overfit despite lower val loss |
| **`exp_v1335_95_5_weakness`** | `v1.3.35` + `95%` combo + `5%` DuckDB weakness (`86.6k × 600`) | `0.009953` | `+4.17 ± 28.76` (50.60%) | **-1.56 ± 6.32** (49.78%, 4,000g, LOS 31.39%) | ❌ Washed out |
| **`exp_v1335_90_10_endgame`** | `v1.3.35` + `91%` combo + `9%` Bucket 0–2 endgames (`100M`) | `0.009899` | **0.00** (50.00%) | **-4.02 ± 12.86** (864g, LOS 26.98%) | ❌ Stopped & rejected |

---

## 📊 Summary of Rejected Experiments — `v1.3.5` to `v1.3.33` Search Matrix (Dec 11 – Dec 18, 2026)

### Round 1 Rejections

| Idea | Feature | Baseline / Config | Exact Result | Final Status |
| :---: | :--- | :---: | :---: | :---: |
| **3.1** | `ttPv` Flag in TT (`pvBonus=128`) | `v1.3.6` T1 `3+0.03` 250g | **-25.06 ± 26.23** (46.40%, 2.99% LOS) | Retried W2 → ❌ Failed T2 |
| **1.4** | 50-Move Rule Eval Scaling | `v1.3.6` T1 `3+0.03` 250g | **-13.90 ± 23.38** (48.00%, 12.12% LOS) | Deferred to LTC |
| **6.1** | Laterality-Adjusted LMR (integer `+min(lat/3,2)`) | `v1.3.6` T1 `3+0.03` 250g | **-5.56 ± 23.77** (49.20%, 32.30% LOS) | Retried W2 → ❌ Failed T2 |
| **3.3** | Full Slider+Pawn Threat-Indexed Quiet History (64 KB) | `v1.3.6` T2 `5+0.05` 4,000g | **-4.69 ± 5.84** (49.33%, 5.77% LOS) | Replaced by 3.3a (`v1.3.7`) |
| **3.2** | Fractional `1024`-Scaled LMR (initial) | `v1.3.7` T2 `5+0.05` 4,000g | **-0.69 ± 6.00** (49.90%, 41.02% LOS) | Retried W1 → ✅ Shipped `v1.3.26` |
| **3.10** | Fail-Low Parent History Bonus (`+bonus/2`) | `v1.3.10` T1 `3+0.03` 250g | **-5.56 ± 25.59** (49.20%) | Retried W2 (`>>2`) → ✅ Shipped `v1.3.31` |
| **6.6** | Obsidian QSearch LMP (break after 3 moves) | `v1.3.10` T1 `3+0.03` 250g | **-25.06 ± 24.44** (46.40%, 2.17% LOS) | ❌ Do not revisit |
| **1.3** | In-Check Root Time Protection | `v1.3.10` T2 `5+0.05` 4,000g | **-3.39 ± 3.91** (49.51%, 4.49% LOS) | ❌ Do not revisit |
| **6.4** | PlentyChess `#500` Demote ProbCut-Failed Captures | `v1.3.10` T2 `5+0.05` 4,000g | **-4.26 ± 5.80** (49.39%, 7.51% LOS) | Deferred to LTC |
| **1.5** | RFP Depth Scaling `<= 8` linear | `v1.3.10` T2 `5+0.05` 4,000g | **-1.22 ± 5.74** (49.83%, 33.89% LOS) | Retried W1 → ❌ Failed T2 |
| **2.2** | IIR on PV/Cut-Nodes Only (initial) | `v1.3.11` T1 `3+0.03` 250g | **-8.34 ± 26.72** (48.80%) | Retried W2 → ✅ Shipped `v1.3.30` |
| **2.8** | Aspiration Fail-Low Center-Shift `beta=(a+b)/2` | `v1.3.12` T2 `5+0.05` 4,000g | **-0.96 ± 6.03** (49.86%, 37.81% LOS) | Retried W1 → ❌ Failed T2 |
| **3.9b** | High-Margin Cutoff `depth+1` Bonus (`+80`) | `v1.3.12` T2 `5+0.05` 4,000g | **-2.00 ± 5.89** (49.71%, 25.31% LOS) | Retried W1 (`+140`) → ✅ Shipped `v1.3.28` |
| **6.9b** | Integral `#259` Bad Noisy Futility (`depth<=5`) | `v1.3.12` T2 `5+0.05` 4,000g | **-1.65 ± 4.60** (49.76%, 24.11% LOS) | Retried W1 → ❌ Failed T2 |
| **6.9a** | Integral `#271` Move-Index Decayed History Malus | `v1.3.12` T1 `3+0.03` 250g | **-22.27 ± 25.99** (46.80%, 4.58% LOS) | ❌ Do not revisit |
| **2.10** | Singular Search Multi-Cut Pruning (initial) | `v1.3.13` T1 `3+0.03` 250g | **-5.56 ± 25.29** (49.20%) | Retried W2 → ✅ Shipped `v1.3.29` |
| **6.10b** | History-Modified QS SEE (`-capHist/128`) | `v1.3.13` T1 `3+0.03` 250g | **-12.51 ± 27.38** (48.20%) | Retried W2 (`>>6`) → ✅ Shipped `v1.3.32` |
| **5.2** | Rebel/Zugzwang Fail-High Reductions (FHR) | `v1.3.13` T1 `3+0.03` 250g | **-15.30 ± 27.63** (47.80%) | Deferred to LTC |
| **3.5a** | Corrplexity-Adjusted RFP (`\|corr\| >> 1`) | `v1.3.14` T2 `5+0.05` 4,000g | **-3.65 ± 5.89** (49.48%, 11.22% LOS) | Retried W3 → ❌ Failed T2 |
| **3.8** | Continuation-History Quiet Pruning (`-2500*d`) | `v1.3.14` T2 `5+0.05` 4,000g | **+0.17 ± 6.07** (50.02%, LLR -0.05) | Retried W1 → ❌ Failed T2 |
| **5.6** | Koivisto Pawn-Structure History (`& 511`) | `v1.3.14` T2 `5+0.05` 4,000g | **-1.30 ± 6.09** (49.81%, 33.76% LOS) | Retried W1 → ❌ Failed T2 |
| **6.3** | Viridithas `#465` Game-Cycle CorrHist Updates | `v1.3.15` T2 `5+0.05` ~3,711g | **~ -3 Elo** (aborted; T1 `+18.08`) | ❌ Do not revisit |
| **2.4** | Mate Threat Pruning/LMR Guard from NMP | `v1.3.15` T2 `5+0.05` 4,000g | **-4.26** (T1 `+26.46`) | ❌ Do not revisit |
| **1.8** | Opposite-Colored Bishop Eval Scaling `0.75x` | `v1.3.15` T2 `5+0.05` 4,000g | **-1.48 ± 4.15** (49.79%, LLR -0.32) | Deferred to LTC |
| **3.7** | Capture LMR Scaled by `CaptureHistory` | `v1.3.15` T1 `3+0.03` 250g | **-19.48 ± 25.15** (47.20%, 6.38% LOS) | Retried W2 → ❌ Failed T2 |
| **2.7** | Grandparent Killer (`ply-2` `Killer0`) | `v1.3.15` T2 `5+0.05` 4,000g | **-2.00 ± 5.93** (49.71%, LLR -0.31) | ❌ Do not revisit |
| **1.7** | Randomized Draw Score `(Nodes & 2) - 1` | `v1.3.15` T1 `3+0.03` 250g | **-25.06 ± 24.44** (46.40%, 2.17% LOS) | ❌ Do not revisit |
| **3.13** | `opponentWorsening` in LMR (initial integer) | `v1.3.17` T2 `5+0.05` 1,576g | **-9.12** (stopped) | Retried W3 (`-256`) → ✅ Shipped `v1.3.33` |
| **2.12b** | Improving-Scaled ProbCut Beta (`-50*improving`) | `v1.3.17` T2 `5+0.05` 4,000g | **-3.47 ± 5.92** (49.50%, LLR -0.48) | Retried W3 → ❌ Failed T2 |
| **1.9** | Verified Null Move Pruning (VNMP) | `v1.3.17` T2 `5+0.05` 4,000g | **-3.30 ± 4.53** (49.53%, LLR -0.59) | Deferred to LTC |
| **2.5** | Null-Move Refutation `threatMove` Exemptions | `v1.3.19` T2 `5+0.05` 1,900g | **-5.67 ± 8.86** (49.18%, 10.47% LOS) | ❌ Do not revisit |
| **3.12** | Pure Unified History `MovePicker` (no Killers/CM) | `v1.3.19` T2 `5+0.05` 716g | **-10.68 ± 14.08** (48.46%, 6.84% LOS) | Deferred |
| **3.11** | Triple Singular Ext. + Branch Cap + Cut Neg Ext | `v1.3.20` T2 `5+0.05` 4,000g | **-3.39 ± 5.91** (49.51%, LLR -0.47) | Deferred to LTC |
| **3.15** | Continuous Falling-Eval Time Management | `v1.3.21` T2 `5+0.05` 4,000g | **-0.96 ± 4.15** (49.86%, LLR -0.23) | Retried W1 → ❌ Failed T2 |
| **4.5** | Dynamic Online Adaptive LMR (Re-Search Rate) | `v1.3.22` T1 `3+0.03` 250g | **-18.08 ± 27.32** (47.40%, 9.64% LOS) | ❌ Do not revisit |
| **5.5** | Rebel's Pawn-Fork / Major-Threat RFP & NMP Brake | `v1.3.22` T1 `3+0.03` 250g | **-26.46 ± 25.17** (46.20%, 1.91% LOS) | ❌ Do not revisit |
| **5.4** | Deep Junior's King-Ring Spec. Sacrifice SEE Exempt | `v1.3.22` T1 `3+0.03` 250g | **-19.48 ± 24.85** (47.20%, 6.15% LOS) | ❌ Do not revisit |
| **3.5c** | Major-Piece Correction History | `v1.3.22` T2 `5+0.05` (aborted) | Early bust (T1 `+16.69`) | Deferred (needs incr. `MajorKey`) |
| **2.9** | Triangular PV Table + PV Preservation on TT Miss | `v1.3.22` T1 `3+0.03` 250g | **-18.08 ± 27.32** (47.40%) | Deferred (8–16T SMP) |
| **2.1** | Relative History Heuristic | `v1.3.22` T2 `5+0.05` 4,000g | **-2.69 ± 6.03** (49.61%, 19.05% LOS) | ❌ Do not revisit |
| **2.3** | Enhanced Transposition Cutoff (ETC) | `v1.3.22` T2 `5+0.05` 4,000g | **-4.43 ± 6.04** (49.36%, 7.54% LOS) | ❌ Do not revisit |
| **4.6** | Counter-Threat / Hanging Major RFP Guard | `v1.3.22` T2 `5+0.05` 4,000g | **-7.30 ± 6.04** (48.95%, 0.89% LOS) | ❌ Do not revisit |
| **5.8** | Crystal's Anti-Fortress / Breakthrough Mode | `v1.3.22` T1 `3+0.03` 250g | **-23.66 ± 21.35** (46.60%, 1.45% LOS) | Deferred (analysis/LTC) |
| **5.3** | Botvinnik-Markov Threat-Chain Extensions | `v1.3.22` T2 `5+0.05` 4,000g | **-2.26 ± 5.94** (49.68%, 22.81% LOS) | ❌ Do not revisit |
| **7.2** | Patricia King-Ring Aggression LMR (initial) | `v1.3.22` T2 `5+0.05` 4,000g | **-0.69 ± 5.98** (49.90%, 40.99% LOS) | Retried W1 → ✅ Shipped `v1.3.27` |
| **4.10** | Asymmetry-Aware Fortress & Repetition Detector | `v1.3.22` T1 `3+0.03` 250g | **-19.48 ± 19.81** (47.20%, 2.66% LOS) | Deferred (analysis/LTC) |
| **4.11** | Zobrist-Keyed Blunder Memory / Mirage Cache | `v1.3.22` T2 `5+0.05` 4,000g | **-0.43 ± 4.44** (49.94%, 42.39% LOS) | ❌ Do not revisit |
| **5.1** | Best Node Search (BNS) | `v1.3.22` T1 `3+0.03` 250g | **-63.23 ± 26.88** (41.00%, 0.00% LOS) | ❌ Do not revisit |
| **4.3** | Fragility / Critical Eval-Swing Time Extension | `v1.3.24` T2 `5+0.05` 4,000g | **0.00 ± 4.12** (50.00%, LLR -0.07) | ❌ Do not revisit |
| **4.7** | Heterogeneous Lazy SMP Tactical Scout (4T) | `v1.3.25` T2 `5+0.05` 4T, 1,780g | **-13.87 ± 8.68** (48.01%, stopped) | ❌ Do not revisit |
| **6.5** | Lock-Free Shared Correction Histories (4T) | `v1.3.25` T1 `3+0.03` 4T, 250g | **-20.87 ± 21.76** (47.00%, 2.96% LOS) | ❌ Do not revisit (false sharing) |
| **5.9** | ABDADA Lockless SMP Move Deferral (4T) | `v1.3.25` T2 `5+0.05` 4T, 2,000g | **-4.17 ± 8.37** (49.40%, 16.43% LOS) | ❌ Do not revisit |

### Wave 1–3 Tweakeroo Retry Rejections (`5+0.05`, 4,000g unless noted)

| Wave | Idea | Variant | Result |
| :---: | :---: | :--- | :---: |
| 1 | **3.8** | History Quiet Pruning (`HistoryPruningThreshold = 3818`) | Stopped @ 666g: **-16.18 ± 14.93** (47.67%) |
| 1 | **1.5** | Endgame-Safe RFP `d<=8` quad `4*d*d` / SPSA `RfpMargin=73` | **-0.87 ± 5.52** (49.88%) / **-7.47 ± 6.06** (48.93%, 0.78% LOS) |
| 1 | **2.8** | Aspiration Soft-Bounds `beta=(a+b)/2` on top of `v1.3.18` | **-2.78 ± 5.94** (49.60%, 17.93% LOS) |
| 1 | **3.15** | Continuous Falling-Eval Time Management | **-1.65 ± 3.98** (49.76%, 20.82% LOS) |
| 1 | **5.6** | Koivisto Pawn-Structure History (`& 255`, `0.25x` blend) | **-5.21 ± 6.06** (49.25%, 4.59% LOS) |
| 1 | **6.9b** | Bad Noisy Futility (`d==3`, `+200*depth`) | **-3.47 ± 4.93** (49.50%, 8.34% LOS) |
| 2 | **6.1** | Laterality-Adjusted LMR (`Laterality>=8`, `+512` frac) | **-0.78 ± 4.19** (49.89%, 35.74% LOS) |
| 2 | **3.7** | Capture LMR (`r=2` on `SEE<=0 && capHist<-4000`) | **-5.73 ± 5.30** (49.18%, 1.70% LOS) |
| 2 | **3.1** | `ttPv` TT PV-Line Tracking (`-1024` frac LMR) | **-1.65 ± 6.22** (49.76%, 30.15% LOS) |
| 3 | **2.12b** | ProbCut Beta (`-18` on `improving && depth>=7`) | **-1.13 ± 6.13** (49.84%, 35.90% LOS) |
| 3 | **3.5a** | Corrplexity RFP (widen by `\|corr\| >> 2`) | **-4.34 ± 6.16** (49.38%, 8.35% LOS) |

---

## 📊 Summary of Rejected Experiments — `v1.0.17` to `v1.3.5` (Nov 8 – Dec 12, 2026)

### `v1.3.0` – `v1.3.5` (Dual-Head NNUE Design, NPS & Search)

| Date / Ref | Candidate / Hypothesis | Test Config / Games | Elo Delta / Result | Status |
| :---: | :--- | :---: | :---: | :---: |
| **2026-12-12** | **`MlpThreshold` Coarse Grid Sweep + `T0_FullMLP` vs `T350`** | T2 `5+0.05` aborted @ 1,702g vs `v1.3.5` | **-12.5** (48.21%, 0.49% LOS, LLR -0.98) | ❌ Winner's curse in 250g sweep (`T350` kept) |
| **2026-12-12** | **Step 2.1 Weakness Fine-Tune** (`exp2_duckdb_15m × 3` on `300M`) | T2 `5+0.05`, 4,000g vs `v1.3.4` | **-11.03 ± 5.98** (48.41%, 0.01% LOS, LLR -2.12) | ❌ Re-mined on `1B` → shipped `v1.3.5` |
| **2026-12-11** | **Shared-FT Dual-Head `300M` draft** (AVX-512BW+NNZ) | `3+0.03`, 100g vs `v1.3.3` | **-13.90 ± 52.19** (48.00%; `50k`: `+7.0`) | ❌ Saturated 300M (`1B` shipped `v1.3.4` `+50.18`) |
| **2026-12-11** | **Dual-Net `1024 + 2048` (`MatGate T=300`)** | `5+0.05`, 100g vs `v1.3.3` | **-56.07 ± 40.27** (42.00%, `-1.25` plies, 0.26% LOS) | ❌ Superseded by Shared-FT Dual-Head |
| **2026-12-11** | **Dual-Net `128 + 2048` (`MatGate T=300`)** | `3+0.03`, 100g vs `v1.3.3` | **-34.9** (45.00%) | ❌ Superseded |
| **2026-12-11** | **Dual-Net `128 + 2048` Small-First (`T=450`)** | `3+0.03`, 250g vs `v1.3.3` | **-73.34 ± 27.72** (39.60%; `50k`: `+20.9`) | ❌ Double update tax on balanced nodes |
| **2026-12-11** | **Big-Only `2048` Single-Layer** (`48 MB`, 5 ep on `300M`) | `3+0.03` vs `v1.3.3` (`1024`) | **-56.1** (42.0%, `-1.08` plies; `50k`: `+17.4`) | ❌ L3 cache cliff (48 MB > 32 MB/CCD) |
| **2026-12-11** | **Single-Net Lazy Accumulators** (`1024`, fixed sibling storm) | `bench 14` (1,555,929 nodes) | **-2.7% to -3.7% NPS** (`88.3%` still materialized) | ❌ Reverted |
| **2026-12-09** | **`v1.3.3` NPS Reverts:** Lazy per-perspective accum (`-5.5%`), `ScoreQuiets` cache (`+8` nodes / slower), 4× unrolled `SubAdd*` (`-3.2%`), `QS.SearchMoves` `[NoInlining]` 11-param split (`-3%`), `GivesCheck` vacated-ray filter (equiv. fail) | `bench 14` / unit tests | All regressed NPS or failed equivalence | ❌ Reverted |
| **2026-12-07** | **Remove `0.85x` winning-lead time discount (`>=150 cp`)** | T2 `5+0.05`, 1,084g vs `v1.3.1` | **-5.77 ± 8.74** (49.17%, LLR -0.41) | ❌ Raising `150→450` shipped `v1.3.8` |
| **2026-12-07** | **Selective Check Extensions (`SEE >= 0` checks only)** | T2 `5+0.05`, 2,280g vs `v1.3.1` | **-3.05 ± 8.14** (49.56%, LLR -0.39) | ❌ Reverted |
| **2026-12-07** | **Quiet History Pruning** (`d<=4`, `hist+ch1+ch2 < -2048*d`) | T2 `5+0.05`, 2,102g vs `v1.3.1` | **-9.49 ± 14.85** (49.22%, 10.52% LOS) | ❌ Reverted |
| **2026-12-07** | **Gate `openness >= 0.55f` LMR/NMP out of `<=4` pc endgames** | T2 `5+0.05`, 904g vs `v1.3.0` | **-7.68 ± 15.28** (48.90%, 8.12% LOS) | ❌ Clamping at `<=16` pc shipped `v1.3.6` |

### `v1.2.0` – `v1.2.23` (Weakness Finder, `ArchV2`/`V3` & Early Fixes)

| Date / Ref | Candidate / Hypothesis | Test Config / Games | Elo Delta / Result | Status |
| :---: | :--- | :---: | :---: | :---: |
| **2026-12-02** | **Exp 2 on Converged `v1.2.20`** (15M DuckDB + ST9 FT) | `1+0.01`, aborted @ 4,008g vs `v1.2.20` | **-4.25 ± 7.77** (14.18% LOS) | ❌ Aborted (noisy non-SF evals) |
| **2026-12-02** | **Exp 4b Convergence Check** (6 extra ep on `v2_train_300m`) | Val loss curve | Val loss rose `0.003769 → 0.003775` | ❌ Skipped (300M converged) |
| **2026-12-01** | **NMP Zugzwang Verification Search (`d>=12`)** | `1+0.01`, aborted @ 4,196g vs `v1.2.16` | **-3.73 ± 7.25** (15.68% LOS, LLR -0.72) | ❌ Reverted |
| **2026-12-01** | **LMR `r--` for Late Killers** | `1+0.01`, 8,000g vs `v1.2.16` | **-1.95 ± 5.44** (24.05% LOS) | ❌ Reverted |
| **2026-12-01** | **TT Same-Key Replacement Slack (`d+3 >= existingDepth`)** | `1+0.01`, 8,000g vs `v1.2.16` | **-0.56 ± 5.59** (42.16% LOS) | ❌ Reverted (flat) |
| **2026-12-01** | **LMR `-1` Ply for Quiet Checking Moves** | `1+0.01`, 8,000g vs `v1.2.16` | **-0.13 ± 5.35** (48.10% LOS) | ❌ Reverted (flat) |
| **2026-12-01** | **Fail-Soft Quiescence Search** | `1+0.01`, 8,000g vs `v1.2.16` | **-4.00 ± 5.71** (8.52% LOS) | ❌ Reverted |
| **2026-12-01** | **History Bonus `depth+1` on Strong Cutoffs (`> beta+80`)** | `1+0.01`, 8,000g vs `v1.2.15` | **-3.04 ± 5.66** (14.63% LOS) | ❌ Reverted |
| **2026-12-01** | **Extend RFP to `depth <= 7`** | `1+0.01`, aborted @ 4,260g vs `v1.2.15` | **-6.77 ± 7.28** (3.41% LOS, LLR -1.18) | ❌ Aborted & Reverted |
| **2026-12-01** | **Extend Razoring to `depth <= 3`** | `1+0.01`, aborted @ 4,258g vs `v1.2.15` | **-4.24 ± 7.31** (12.75% LOS, LLR -0.80) | ❌ Aborted & Reverted |
| **2026-11-30** | **OCB `0.625x` Draw Scaling** | `1+0.01`, aborted @ 4,212g vs `v1.2.11` | **-6.60 ± 7.44** (4.10% LOS) | ❌ Aborted & Reverted |
| **2026-11-30** | **History Leaf Pruning (`d<=2`, `<-2048*d`)** | `1+0.01`, 8,000g vs `v1.2.10` | **-2.74 ± 5.55** (49.61%, 16.7% LOS) | ❌ Reverted |
| **2026-11-30** | **Singular Multi-Cut** (also `-9.9 ± 10.2` vs `v1.2.8`) | `1+0.01`, aborted @ 6,392g vs `v1.2.9` | **-4.24 ± 6.18** (8.91% LOS, LLR -1.17) | ❌ Aborted & Reverted |
| **2026-11-29** | **`cutNode` `+1` LMR** (at `1+0.01` vs `v1.2.9`) | `1+0.01`, aborted @ 3,512g vs `v1.2.9` | **-5.84 ± 8.87** (9.84% LOS) | ❌ Later passed at `5+0.05` (`v1.3.1`) |
| **2026-11-29** | **Quadratic SEE Capture Pruning Widening** | `1+0.01`, 8,000g vs `v1.2.9` | **-0.65 ± 5.75** (49.91%, 41.2% LOS) | ❌ Reverted |
| **2026-11-28** | **`ArchV2-Pairwise 1536` on `300M`** (also `-64.66` 250g vs `v1.2.0`) | `bench 12` (`-9.6%` NPS) + `1+0.01` ~370g vs `v1.2.8` | **-88.74 ± 31.97** | ❌ Reverted & Deleted |
| **2026-11-28** | **Blended `300M + 5M` Shallow Self-Play (`nodes 3000`)** | `1+0.01`, 518g vs `v1.2.8` | **-89.10 ± 24.30** (`V2BinWriter` 2× bug) | ❌ Reverted |
| **2026-11-28** | **`ArchV3` (`0x0005` sparse MLP draft, unoptimized)** | `1+0.01`, 516g vs `v1.2.8` | **-217.0 ± 29.5** (2× scale + 2–3× NPS drop) | ❌ Reverted (AVX-512 fixed in `v1.3.4`) |
| **2026-11-28** | **`ArchV2` `p=2.5` Power Loss + WDL Annealing (`0.15→0.35`)** | `1+0.01`, 8,000g vs `v1.2.8` | **+1.04 ± 6.24** (50.15%, 62.82% LOS) | ❌ Wash (not promoted) |
| **2026-11-28** | **2-Ply Continuation Correction History** (vs `v1.2.8`) | `1+0.01`, 8,000g vs `v1.2.8` | **-2.21 ± 5.81** (49.68%, 22.75% LOS) | ❌ Later shipped `v1.3.14` |
| **2026-11-28** | **Threat-Indexed Butterfly History (`[2,2,2,64,64]`)** | `1+0.01`, 8,000g vs `v1.2.8` | **-1.87 ± 5.86** (49.73%, 26.60% LOS) | ❌ Reverted |
| **2026-11-28** | **`MoveGenerator.GenerateLegalQuietChecks` in QS** | `bench 12` | **`+27.8%` nodes** (`+1.3%` NPS) | ❌ Reverted |
| **2026-11-28** | **`ttPv` Node Tracking** (`v1.2.8`) | `1+0.01`, 8,000g vs `v1.2.8` | **-2.17 ± 5.94** (49.69%, 23.67% LOS) | ❌ Reverted |
| **2026-11-28** | **Lazy NNUE Accumulator Eval** (`v1.2.8`) | `bench 12` | **`-12.5%` NPS** (`1.156M` vs `1.321M`) | ❌ Reverted |
| **2026-11-27** | **Fix 4a: Include `_qsearch.Nodes` in `_rootMoveNodes`** | `1+0.01`, aborted @ 3,312g vs `v1.2.5` | **-6.40 ± 8.76** (7.61% LOS, LLR -0.83) | ❌ Aborted & Reverted |
| **2026-11-27** | **Fix 3 / 3b: Rapid Aspiration Fail-Low + `3.5x` Hard Budget** | `1+0.01` T1 `+26.46`, T2 SPRT vs `v1.2.5` | **-9.68** (Fix 3b failed unit test) | ❌ Reverted |
| **2026-11-27** | **Fix 2 V1/V2: Remove In-Tree Syzygy / Bound-Gated TB** | T1 `1+0.01` 250g vs `v1.2.4` | V1: **-19.5 ± 32.7**; V2: **48.00%** (PVS: `43.60%`) | ❌ Replaced by `v1.2.5` |
| **2026-11-25** | **Unthrottled `ParallelClear` in `TranspositionTable.cs`** | `1+0.01`, `concurrency=14`, 516g vs `v1.2.2` | **-44.00 ± 25.16** (0.03% LOS, 448 threads) | ❌ Fixed via `ClearThreads` (`v1.2.3`) |

### `v1.0.17` – `v1.1.22` (MoE Overhaul, Retries, Watchdog & `v1.0.23–1.0.32` Sprint)

| Date / Ref | Candidate / Hypothesis | Test Config / Games | Elo Delta / Result | Status |
| :---: | :--- | :---: | :---: | :---: |
| **2026-11-24** | **`zanak_time` SPSA Retune** (50 steps / 2,000g) | `2+0.02`, 400g vs Zanak `ArchV2` | **-20.87 ± 31.08** (47.00%, 9.29% LOS) | ❌ Rejected & Reverted |
| **2026-11-24** | **SPSA `--batch core` & `--batch pruning` on `v1.2.0-cand`** | `1+0.01`, 8,000g each | `core`: **-2.82 ± 5.86**; `pruning`: **-0.48 ± 5.68** | ❌ Rejected & Reverted |
| **2026-11-23** | **`ArchV2-1024` SCReLU** (Runs 1–5: uncal. / cal. `scale=145,200`) | `1+0.01`, 250g vs `v1.1.22` | Run 1: **-389.56**; Run 2: **-40.48**; Run 4: **-27.85**; Run 5: **-12.5** | ❌ Superseded by Pairwise-Mul (`v1.2.0`) |
| **2026-11-23** | **Bundled `ArchMoE` NNUE v2 (`v2-768`, `v2-512`, Factorized FT)** | `1+0.01` / `50k` nodes vs `v1.1.21` | `v2-768`: **-477.99 / -245.20 / -132.54**; `v2-512`: **-85.04**; FactFT: **-68.99 / -32.05** | ❌ Reverted |
| **2026-11-23** | **Remove `enforce_perspective_antisymmetry()` on `ArchMoE`** | `1+0.01`, stopped @ 380g vs `v1.1.21` | **-23.81 ± 27.39** (46.58%, 4.34% LOS) | ❌ Reverted |
| **2026-11-23** | **Horizontal King-Flip (`sq^7`) on Legacy `ArchMoE`** | `1+0.01`, stopped @ 324g vs `v1.1.21` | **-61.77 ± 31.90** (41.20%, 0.01% LOS) | ❌ Reverted |
| **2026-11-22** | **Smooth `15..17`-Piece Endgame↔MG Blending** | `1+0.01`, stopped @ 3,730g vs `v1.1.19` | **-12.99 ± 7.81** (`-18.60 nElo`) | ❌ Reverted |
| **2026-11-21** | **16B / 4-Per-Cacheline `TTEntry` + XOR Torn-Read** | `1+0.01`, 8,000g vs `v1.1.12` | **-0.78 ± 5.18** (49.89%, 38.37% LOS) | ❌ Superseded by `TTRawSlot` (`v1.2.3`) |
| **2026-11-21** | **`CaptureHistory` `[16×64×8]` `PieceType`-Indexed** | `1+0.01`, 8,000g vs `v1.1.11` | **-11.56 ± 5.77** (48.34%, 0.00% LOS) | ❌ Reverted |
| **2026-11-21** | **NMP Verification Search (`d>=12`) & Mate-Beta Guard** | `1+0.01`, 8,000g vs `v1.1.10` | **+0.09 ± 5.22** (50.01%, 51.30% LOS) | ❌ Reverted (flat) |
| **2026-11-20** | **`ttCapture` Extra LMR Reduction / `ttPv` Flag** (`v1.1.9`) | `1+0.01`, 8k / 1,258g vs `v1.1.9` | `ttCapture`: **-1.17 ± 5.88**; `ttPv`: **-12.16 ± 15.00** | ❌ Reverted |
| **2026-11-20** | **Item #2/#4/#6/#9** (`QS TT poison`, `SEE X-ray`, `QS PV TT skip`, `IndexBuffer256`) | `1+0.01`, 8,000g each vs `v1.1.3–1.1.7` | **-6.34 / +0.22 / -1.91 / -2.13** | ❌ Reverted |
| **2026-11-19** | **Chronological Failed-Idea Retries vs `v1.1.1`** (NMP Improving, Node Dom., Fail-Soft QS w/ guards, 4-ply Conthist `>>3`, Razor `d=1`, ProbCut `d>=8`, Hist LMR `-3613`, Gated Cut-Node LMR) | `1+0.01` T1 / T2 vs `v1.1.1` | **-11.20 / -27.85 / -18.06 / -15.33 nElo / -5.56 / -19.48 / -21.03 / -13.90** | ❌ All failed (`CPW 4.1` passed as `v1.1.2`) |
| **2026-11-18** | **Non-Identical Math Simplifications Bundle** (`>>14`, `>>10`, `TimeManager` int) | `1+0.01`, aborted @ 1,158g vs `v1.0.32` | **-5.10 ± 16.02** (49.27%, 26.61% LOS) | ❌ Reverted (bit-identical subset shipped `v1.1.1`) |
| **2026-11-18** | **`tune_book.py prune --min-games 20 --max-win-rate 0.25`** | Opening book audit | Deleted `1. e4 c5` & `1. e4 e5` (0 moves after `1. e4`) | ❌ Redone without `prune` (ignores draws) |
| **2026-11-16** | **`v1.0.23–1.0.32` Sprint Reverts** (Check LMR `r--`, `ScoreQuiets` conthist, `improving` Shallow Futility, Symmetric QS `UpperBound`, QS quiet checks gate, SWAR openness, LMR `doDeeperSearch`, `TimeManager` double-slash & `iterDuration*2` removal) | `1+0.01`, 8,000g (or aborted) | **-1.82 / -3.87 / -4.00 / -4.73 / +0.30 / -2.35 / +0.13 / -20.50** | ❌ All reverted |
| **2026-11-09** | **BlunderWatchdog Proposals A v1/v2 & C** (`v1.0.19` watchdog post-mortem: **-52.5 Elo** MTC `5+0.05` vs OFF) | `3+0.03` / `5+0.05` vs `v1.0.20` | A v1: **-11.12 ± 28.86** (250g); A v2: **-6.38 ± 21.64** (218g `5+0.05`); C: aborted | ❌ Retired & stripped in `v1.0.22` |
| **2026-11-08** | **Candidate 1b** (leaf/QS draw + phantom-EP + futility check guard) | `1+0.01`, 250g vs `v1.0.15` | **-9.7 ± 38.6** (48.60%) | ❌ Reverted |

---

## 📊 Summary of Rejected Experiments — `v0.0.5` to `v1.0.16` (Oct 19 – Nov 8, 2026)

| Step / Ref | Candidate / Hypothesis | Phase | Match Result / Games | Elo Delta | LOS | Status |
| :---: | :--- | :---: | :---: | :---: | :---: | :---: |
| **v1.0.16 — TB 1.0** | In-Tree Syzygy Tablebase Probing (4 & 5-man) | Endgame Tablebases | 1369.0 / 2800 vs v1.0.16 | **-6.5 &plusmn; 10.2** | 10.4% | ❌ Reverted (Regression) |
| **v1.0.15 — #21** | Blanket Check Exemptions in Futility, LMP, SEE & LMR | Search Pruning | 293.0 / 620 vs v1.0.15 | **-19.1 &plusmn; 22.6** | — | ❌ Reverted (see Detail #21) |
| **v1.0.13 — CPW 4.1** | Dedicated CMH & Blended Quiet Scoring | Move Ordering | 1041.0 / 2062 vs v1.0.13 | **+3.4 &plusmn; 12.5 (Aborted)** | 70.2% | ❌ Reverted (later passed in `v1.1.2`) |
| **v1.0.13 — CPW 3.2** | Advanced Passed Pawn Pushes in QS | Quiescence | 366.0 / 758 vs v1.0.13 | **-11.9 &plusmn; 19.8** | 11.8% | ❌ Reverted |
| **v1.0.12 — CPW 2.5** | Selective / Restricted Check Extensions | Search Extensions | 113.0 / 250 vs v1.0.12 | **-33.5 &plusmn; 36.1** | 3.3% | ❌ Reverted |
| **v1.0.12 — CPW 2.4** | Passed Pawn Push Extensions (+1 ply rank 6/7) | Search Extensions | 1492.0 / 3094 vs v1.0.12 | **-12.4 &plusmn; 10.8** | 0.8% | ❌ Reverted |
| **v1.0.12 — CPW 2.3** | One-Reply / Forced Move Extensions | Search Extensions | 110.5 / 250 vs v1.0.12 | **-40.5 &plusmn; 37.8** | 1.7% | ❌ Reverted |
| **v1.0.12 — CPW 2.2** | Recapture Extensions | Search Extensions | 117.0 / 250 vs v1.0.12 | **-22.3 &plusmn; 40.6** | 13.9% | ❌ Reverted |
| **v1.0.12 — CPW 2.1** | Margin-Based Double Singular Extensions | Search Extensions | 110.0 / 250 vs v1.0.12 | **-41.9 &plusmn; 35.2** | 0.9% | ❌ Reverted |
| **v1.0.12 — CPW 1.5** | Classical Multi-Cut Pruning (Björnsson 1998) | Search Pruning | 112.0 / 250 vs v1.0.12 | **-36.3 &plusmn; 39.0** | 3.3% | ❌ Reverted |
| **v1.0.12 — CPW 4b** | Gated Cut-Node Adaptive LMR | Search Pruning | 3996.0 / 8000 vs v1.0.12 | **-0.3 &plusmn; 6.5** | 45.8% | ❌ Reverted (Neutral) |
| **v1.0.12 — CPW 4** | Naive Cut-Node Adaptive LMR | Search Pruning | 3932.0 / 8000 vs v1.0.12 | **-5.9 &plusmn; 6.6** | 3.9% | ❌ Reverted |
| **v1.0.12 — CPW 3** | History-Directed Late Move Pruning | Search Pruning | 4002.0 / 8000 vs v1.0.12 | **+0.2 &plusmn; 6.6** | 52.1% | ❌ Reverted (Neutral) |
| **v1.0.12 — CPW 2** | ProbCut with Strict SEE Safeguards | Search Pruning | 106.5 / 250 vs v1.0.12 | **-51.8 &plusmn; 31.9** | 0.06% | ❌ Reverted |
| **v1.0.12 — CPW 1** | Classical Razoring at Depth <= 3 | Search Pruning | 117.0 / 250 vs v1.0.12 | **-22.3 &plusmn; 36.0** | 11.1% | ❌ Reverted |
| **v1.0.11 — 2.14b** | Syzygy `HalfmoveClock == 0` + `TablebaseWinScore = 20000 - ply` | Endgame Tablebases | 1188.0 / 2420 vs v1.0.11 | **-6.3 &plusmn; 11.9** | LLR -0.53 | ❌ Aborted & Reverted |
| **v1.0.11 — 2.8b** | Margin-Based Double Singular Ext. (`!isPv && sScore < sBeta - m`) | Search Extensions | `bench 10` +4.3% / `bench 12` -7.8% | Rejected | — | ❌ Reverted |
| **v1.0.10 — 2.9a** | 4-Ply Conthist + Removing `ContinuationMoves` Stage (bundled) | Search Ordering | 40g aborted (7W/21L/12D) | **-127.0 &plusmn; 89.9** | 0.09% | ❌ Instant Fail & Reverted |
| **v1.0.x — 2.9** | 4-Ply Continuation History Table | Search Ordering | 115.0 / 250 vs v1.0.10 | **-27.9 &plusmn; 35.7** | 6.2% | ❌ Reverted |
| **v1.0.9 — 2.13v1** | Unscaled 1-ply + 2-ply Conthist in LMR | Search LMR | 2921.0 / 5840 vs v1.0.9 | **+0.12 &plusmn; 7.51** | LLR -0.20 | ❌ Aborted (fixed in `v1.0.11`) |
| **v1.0.9 — 2.14a** | Syzygy WDL `HalfmoveClock == 0` + `MateValue - 200` Clamp | Endgame Tablebases | 599.5 / 1222 vs v1.0.9 | **-5.9 &plusmn; 16.3** | — | ❌ Aborted & Reverted |
| **v1.0.9 — 2.8a** | Unconditional Double Singular Ext. (`sScore < singularBeta - 25`) | Search Extensions | 1410.5 / 2838 (`+41%` bench 10 nodes) | **-2.08 &plusmn; 10.84** | — | ❌ Aborted & Reverted |
| **v1.0.9 — 2.7a/b** | 12-param SPSA (stale defaults) / `core` & `b` (no drift) | Tuning | Aborted / 10k each (flat) | Aborted / Neutral | — | ❌ Reverted / Kept baseline |
| **v1.0.x — 2.10** | Fail-Soft Quiescence Search `bestScore` Tracking | Quiescence | 117.5 / 250 vs v1.0.6 | **-20.9 &plusmn; 38.0** | 13.9% | ❌ Reverted |
| **v1.0.x — 1.4** | Lazy NNUE Accumulator Evaluation on Stack | Evaluation | 236.0 / 500 vs v1.0.3 | **-19.5 &plusmn; 31.1** | 10.6% | ❌ Reverted |
| **v1.0.x — 2.3** | TT Move Ordering in Quiescence Search | Quiescence | 119.0 / 250 vs v1.0.4 | **-16.7 &plusmn; 34.1** | 16.7% | ❌ Reverted |
| **v1.0.x — 1.7** | Managed Array `ulong[]` Repetition Table | Core Board | 2418.0 / 4978 (Aborted) | **-9.9 &plusmn; 8.5** | <1% | ❌ Reverted |
| **v1.0.x — 1.4b** | Bulk Incremental Feature Updates in Accumulator | Evaluation | 243.0 / 498 vs v1.0.3 | **-8.4 &plusmn; 22.8** | 23.6% | ❌ Reverted |
| **v1.0.x — 1.9** | Dedicated Tactical Move Generator for QS | MoveGen | 505.0 / 1029 vs v1.0.3 | **-6.4 &plusmn; 21.7** | 15.3% | ❌ Reverted |
| **v1.0.x — 1.1** | Incremental `PawnKey` in `Board` | Core Board | 4961.5 / 10000 vs v1.0.0 | **-2.7 &plusmn; 6.1** | 19.6% | ❌ Reverted |
| **v1.0.x — 2.5** | Singular Extensions Multi-Cut & Negative Ext. | Search Pruning | 2668.0 / 5376 vs v1.0.5 | **-2.5 &plusmn; 7.9** | 26.5% | ❌ Reverted |
| **v1.0.x — 2.1** | Eager Quiet Move Scoring in `MovePicker` | Move Ordering | Isolated Bench Verification | Severe Cut-Slowdown | - | ❌ Reverted |
| **v1.0.x — 1.3** | SIMD Fused Copy-Add-Sub in Accumulator | Evaluation | Isolated Bench Verification | 0.0 NPS delta | - | ❌ Reverted |
| **v1.0.x — 1.5b** | 2-Row Register Blocking in `ComputeHiddenLayer` (AVX2) | Evaluation | 341k vs 352k NPS | -3% NPS | - | ❌ Reverted |
| **v1.0.x — 1.5** | 4-Row Register Blocking in `ComputeHiddenLayer` | Evaluation | Isolated Bench Verification | -39% NPS | - | ❌ Reverted |
| **v1.0.x — 2.16**| Late Move Pruning (LMP) Improving Tightening | Pruning | Bench verification (+16% nodes)| Premature Fail-Lows | - | ❌ Reverted |
| **pre-v1.0.0** | Expanded Insufficient Material (`KBvKB` opp, `KNvKN`, `KBvKN`, `KNNvK`) | Endgame Adj. | 5429 / 10000 vs `+33.0` baseline | **-3.1** vs baseline | — | ❌ Reverted |
| **pre-v1.0.0** | Unified Conthist in `ScoreQuiets()` Removing `ContinuationMoves` | Move Ordering | 400g smoke (`+37.5 → +19.1`) | **-18.4** in smoke | — | ❌ Reverted |
| **2026-10-25** | **Expert Routing Order Confirmations** (`EQAI/QAEI/IEQA/EQA` vs `EQIA`) | MoE Routing | 1,500g each (`2+0.02`) | `+6.7 / -16.7 / -10.4 / -6.3` | — | ❌ Obsolete (MoE removed in `v1.2.0`) |
| **2026-10-25** | **Micro-NNUE QS Cutoffs & Watchdog Trials 2/3/4/Phase2/7** | Micro-NNUE | 10,000g each vs `SF-2000` (base 2062) | **-33 / -179 / -47 / -23 / -2 / -4** | — | ❌ Obsolete (Micro removed in `v1.2.0`) |
| **v0.0.5 — 1.6** | Naive ProbCut (QSearch probe when eval $\ge \beta + 200$) | Pruning | 48.0 / 250 vs Step 1.4 | **-249.6 &plusmn; 44.0** | 0.0% | ❌ Reverted |
| **v0.0.5 — 3.5** | Batch BCD Simultaneous 13-Parameter SPSA Tuning | Tuning | 100.0 / 250 vs Step 3.4 | **-70.4 &plusmn; 36.0** | 0.0% | ❌ Reverted |
| **v0.0.5 — 3.6** | Batch D Pruning Thresholds SPSA Tuning | Tuning | 115.0 / 250 vs Step 3.4 | **-27.8 &plusmn; 36.0** | 6.3% | ❌ Reverted |
| **v0.0.5 — 1.3** | Improving in NMP ($r{+}{+}$ when improving) | Pruning | 119.5 / 250 vs v0.0.4 | **-15.3 &plusmn; 37.4** | 21.0% | ❌ Reverted |
| **v0.0.5 — 2.2** | Node Dominance Early Breakout ($\ge 85\%$ node share) | Time Management| 120.5 / 250 vs Step 2.3 | **-12.5 &plusmn; 34.2** | 23.6% | ❌ Reverted |
| **v0.0.5 — 3.3** | Simultaneous Batch A Pruning Tightening | Pruning | 121.0 / 250 vs Step 3.2 | **-11.1 &plusmn; 34.5** | 26.3% | ❌ Reverted |
| **v0.0.5 — 1.5v1**| Naive Combined Butterfly + 1-ply + 2-ply Conthist | Move Ordering | 124.5 / 250 vs Step 1.4 | **-1.4 &plusmn; 36.0** | 47.0% | ❌ Reverted |
| **2026-10-19** | **Native C `fathom.dll` via P/Invoke** | Endgame TB | Functional | Rejected (policy) | — | ❌ Replaced by pure C# port |
| **2026-10-19** | **Hardcoded Frozen PSTs in NNUE Feature Transformer** | NNUE Training | `micro` val loss `0.0027 → 0.0022` on removal | Replaced | — | ❌ Removed |

---

## 🧠 Key Root-Cause Lessons Learned (`v1.0.17` – `v2.0.30`)

- **Hard Neural Cutoffs vs. Soft Gating:** Hard binary early-stops (`StopNet P3.1` `-22.3`, `PruneNet Patch B` `-11.1`, `PruneNet` Gray-Zone RFP `d=5..6` `-11.7`, Extended Razoring `d=3..4` `-5.1`) consistently lose Elo even at 99%+ offline precision. `PruneNet` only works in the high-depth `d=7..8` sweet spot with strong SF-teacher veto weighting (`v2.0.29`/`v2.0.30`).
- **Self-Imitation Feedback Loops in `TimeNet`:** Training `TimeNet` on telemetry from an engine that already runs `TimeNet` amplifies variance (`P2.5b`, `P2.5d`–`P2.5g`) and plateaus near 50%. Only warm-TT calibration + `StopNet` Head 1 (`next_iter_nodes`, `v2.0.19`) + surgical `LongFischer` Head 1 (`v2.0.23`) yielded consistent gains.
- **`CorrectionHistory` Persistence & Runaway:** Keeping `CorrectionHistory` across moves without resetting caused ~`-56` to `-93` Elo collapse (Digest `09`). Even after resetting, open-loop `searchScore - rawEval` feedback caused 16-thread deep runaway (`+2.43` in equal Scheveningen), fixed in `v2.0.20` by residual `searchScore - staticEval`.
- **Small-Sample Screening Traps:** 250-game Tier 1 sweeps suffered severe winner's curse (e.g., `T0_FullMLP` looked `+20.9` in 250g but lost `-12.5` over 1,702g; `P3.1` looked good offline; `v1.3.15` `2.4` looked `+26.5` in 250g but lost `-4.26` over 4,000g). Always gate with Tier 2 `5+0.05` (4,000g) and Tier 3 LTC for endgame/TM patches.
- **Data Diversity Beats Repeated Fine-Tuning:** Over-repeating small weakness sets (`×880`, `×600`, or stale DuckDB opponent evals) overfits and washes out. Lower val loss on the same dataset (`exp_2b_cont_20ep`, `exp_d11_hard_anchor`, `exp4b`) consistently failed to beat converged baselines. Fresh, diverse, scale-matched data (`1B SF + 1B Leela T76 K=450` in `v1.3.35`) won decisively.
- **Cache Footprint Cliffs in NNUE:** `48 MB` `2048` single-layer and `38 MB` `1536` pairwise spilled Zen 4's `32 MB/CCD` L3 cache, costing `-1.08` plies (`-56` to `-89` Elo) at blitz time controls.
- **Cold-TT vs. Warm-TT Skew:** All `v1.3.36–v1.3.38` SPSA batches and pre-`v2.0.8` time-management tuning ran with TT wiped on every `isready` ping (`Warmup()` bug fixed in `v2.0.8`, `+96 Elo`).

---

---

## 🔬 Detailed Root Cause Analyses & Future Revisit Conditions

### 0f. In-Tree Syzygy Tablebase Probing (-6.5 Elo — Regression)
- **Hypothesis:** Following the Stockfish tablebase probing architecture—probing Syzygy WDL in-tree at non-root plies (`ply > 0`) when piece count $\le 5$ (on zero halfmove clock moves or at depth $\ge \text{probeDepth}$) and returning bounded mate-tier scores ($\pm 20000$ or $0.00$)—will resolve late endgames deterministically and boost playing strength.
- **Match Results:**
  - *Tier 2 SPRT Validation vs v1.0.16 (2,800 games at `1+0.01`, both engines with 5-man Syzygy tables):* Score 1369.0 / 2800 (48.89%, W: 1042, L: 1104, D: 654), **-6.5 &plusmn; 10.2 Elo**, LOS: 10.4%. Early games exhibited steep deficits up to $-50$ Elo before partially stabilizing. **Aborted & Reverted**.
- **Root Cause:**
  1. **Tablebase Horizon Cliff (Discrete vs Continuous Score Discontinuity):** Syzygy returns discrete, quantized evaluations ($0.00$ for draw, $\pm 20000$ for win/loss). In contrast, NNUE provides continuous centipawn evaluations (e.g. $+350\text{ cp}$ for a dominant piece advantage). When an engine searches a transition into a theoretically drawn 5-piece endgame (such as KRP vs KR), the tablebase instantly returns $0.00$. The minimax search perceives this as an unacceptable $-350\text{ cp}$ collapse and refuses to trade pieces, actively preferring objectively inferior or blunder-prone piece-keeping moves to avoid the perceived "loss of score".
  2. **Search Discontinuities & PVS Window Thrashing:** Discrete jumps from continuous leaf evaluations directly into near-mate bounds ($\pm 20000$) shattered alpha-beta pruning assumptions and window bounds ($[\alpha, \beta]$), triggering excessive full-window re-searches and search instability.
  3. **File I/O Latency in Bullet Time Controls:** Probing disk-backed Syzygy `.rtbw` files in-tree during $1+0.01$ bullet matches introduced microsecond latency spikes that starved deeper tactical plies of clock budget.
  4. **Mismatch with 4–5 Man Table Limits:** Full 6-man and 7-man tables (hundreds of gigabytes) encompass widespread middlegame-to-endgame transitions. With only 4-man and 5-man tables, in-tree probing is triggered too late to assist deep endgames cleanly, serving mostly to distort the critical 6-piece &rarr; 5-piece transition horizon.
- **Revisit Conditions:**
  1. Limit Syzygy probing strictly to the **root node** (`ply == 0`) for DTZ moves and root-move blunder filtering (pruning root moves that convert a tablebase win into a draw/loss or a draw into a loss), leaving the in-tree search tree entirely driven by continuous NNUE evaluations.
  2. If in-tree probing is ever re-attempted, compress tablebase scores dynamically so winning TB positions scale smoothly with continuous NNUE scores rather than snapping to a hard discrete cliff.

---

### 0e. Gated Cut-Node Adaptive LMR (-0.3 Elo — Neutral Wash)
- **Hypothesis:** Gating Cut-Node Adaptive LMR with $\text{depth} \ge 6$, $\text{movesSearched} \ge 4$, and $\text{conthist} \le 0$ will eliminate the re-search cascades, shallow tactical blunders, and timeout surges seen in the naive version, unlocking true positive Elo.
- **Match Results:**
  - *Tier 1 Sanity (250 games at `1+0.01`):* 130.5 / 250 (52.20%, W: 118, L: 107, D: 25), **+15.3 &plusmn; 35.5 Elo**, LOS: 80.2%, Timeouts: Dev 32 vs Base 34. (Passed sanity gate).
  - *Tier 2 Validation SPRT (8,000 games at `1+0.01`):* 3996.0 / 8000 (49.95%, W: 3388, L: 3396, D: 1216), **-0.3 &plusmn; 6.5 Elo**, LOS: 45.8%, Timeouts: Dev 528 vs Base 558, LLR: -0.38 [-2.94, +2.94].
- **Root Cause:** The gating completely fixed the timeout deficit and eliminated the tactical regression from naive Cut-Node LMR (improving score from $-5.9$ Elo to $-0.3$ Elo across 8,000 games). However, across the full 8,000 games, the $+1$ reduction on quiet moves at Cut-nodes provided no measurable net advantage: Anak already heavily reduces late quiet moves via its topology-adjusted logarithmic LMR table and continuation history modifiers. Adding another layer of reduction on top produced an exact wash.
- **Revisit Conditions:** Only revisit if integrated as a soft dynamic reduction factor (e.g. $+0.5$ in integer arithmetic or fractional LMR) or tied to opponent threat analysis.

---

### 0d. Naive Cut-Node Adaptive LMR (-5.9 Elo)
- **Hypothesis:** Passing a boolean `cutNode` down PVS calls and applying $+1$ extra LMR reduction to quiet moves on expected Cut-nodes will prune inferior branches faster where a beta cutoff is expected.
- **Match Results:**
  - *Tier 1 Sanity (250 games at `1+0.01`):* 127.0 / 250 (50.80%, W: 112, L: 108, D: 30), **+5.6 &plusmn; 38.5 Elo**, LOS: 61.2%.
  - *Tier 2 Validation SPRT (8,000 games at `1+0.01`):* 3932.0 / 8000 (49.15%, W: 3356, L: 3492, D: 1152), **-5.9 &plusmn; 6.6 Elo**, LOS: 3.89%, LLR: -1.66.
- **Root Cause:**
  1. *Re-search Cascades & Clock Bleed:* Applying $+1$ reduction to all quiet moves unconditionally caused moves that were actually strong to fail low at reduced depth, only to trigger full-depth re-searches. This caused excessive node re-search cascades and clock overruns in complex endgames (Dev suffered 109 timeouts in games 6,501–8,000 vs 35 for Base).
  2. *Shallow Tactical Blindness:* At shallow depths ($\text{depth} < 6$), reducing quiet moves by $+1$ pruned tactical defenses, converting winning positions into blunders.
- **Revisit Conditions (Attempted as 1.4b):** Gate with:
  1. $\text{depth} \ge 6$ (never reduce shallow trees).
  2. $\text{movesSearched} \ge 4$ (protect the first 3 alternatives to TT move).
  3. $\text{conthist} \le 0$ (do not reduce moves with strong positive continuation history).

---

### 0c. History-Directed Late Move Pruning (+0.2 Elo — Neutral Wash)
- **Hypothesis:** At shallow depths ($\text{depth} \le 4$), quiet moves with severely negative butterfly and continuation history scores ($\text{historyScore} < -\text{threshold} \times \text{depth}$) are virtually hopeless; pruning them outright will accelerate the search and allow deeper effective search depth.
- **Match Results:**
  - *Tier 1 Sanity (250 games at `1+0.01`):* 125.0 / 250 (50.00%, W: 92, L: 92, D: 66), **-0.0 &plusmn; 32.8 Elo**.
  - *SPSA Optimization (8,000 games across 80 steps):* Early stopped upon parameter stabilization. Threshold converged from initial guess 4000 to **3613**.
  - *Tier 2 Validation SPRT (8,000 games at `1+0.01`):* 4002.0 / 8000 (50.02%, W: 3434, L: 3430, D: 1136), **+0.2 &plusmn; 6.6 Elo**, LLR: -0.26 [-2.94, +2.94].
- **Root Cause:** In Anak, moves with deeply negative history scores are already ordered at the very tail end of the move list and subjected to aggressive Late Move Reductions (LMR) with history malus, which already reduces them to depth 1. Searching a quiet move at depth 1 takes virtually no nodes, but provides an essential tactical safety net that catches rare counter-intuitive quiet defenses or waiting moves. Completely skipping that 1-ply search yielded negligible node savings while occasionally causing blunders, producing an exact wash (+0.2 Elo across 8,000 games).
- **Revisit Conditions:** Only revisit if integrated directly into the LMR reduction formula (e.g. extending LMR reductions rather than hard pruning) or paired with threat-detection safeguards.

---

### 0a. ProbCut with Strict SEE Safeguards (-51.8 Elo)
- **Hypothesis:** At depth $\ge 5$, performing a shallow verification search ($\text{depth} - 4$) with an elevated threshold ($\beta + 200$) strictly on winning/neutral tactical captures/promotions ($\text{SEE} \ge 0$) will safely prune branches that are virtually guaranteed to fail high.
- **Match Result:** 106.5 / 250 (42.60%, W: 71, L: 108, D: 71) vs v1.0.12 baseline, **-51.8 &plusmn; 31.9 Elo** (0.06% LOS). Hard regression (< 47.0%) triggered immediate revert.
- **Root Cause:** At shallow reduced depth ($\text{depth} - 4$, which equals depth 1 when node depth is 5), speculative tactical captures easily beat the elevated beta because the opponent's defensive refutation or counter-trap (e.g. counter-trapping the queen, counter-sacrifices, or Zwischenzugs) requires 2 or 3 plies to detect. Because the shallow search falsely claimed a fail-high, ProbCut triggered a premature beta cutoff on the entire parent subtree, converting winning or equal positions into tactical blunders.
- **Revisit Conditions:** Only revisit at much deeper starting depths ($\text{depth} \ge 8$ or $10$), with dynamic margins linked to opponent piece count and threat detection, or when `probCutDepth` is at least 3 or 4 plies deep.

---

### 0b. Classical Razoring at Depth <= 3 (-22.3 Elo)
- **Hypothesis:** At shallow depths ($\text{depth} \le 3$), if static eval is hopelessly below alpha ($\text{staticEval} + 300 + 150d \le \alpha$), dropping early into Quiescence Search with bound $\alpha - \text{margin}$ will prune fruitless subtrees early.
- **Match Result:** 117.0 / 250 (46.80%, W: 90, L: 106, D: 54) vs v1.0.12 baseline, **-22.3 &plusmn; 36.0 Elo** (11.1% LOS). Hard regression (< 47.0%) triggered immediate revert.
- **Root Cause:** In modern NNUE engines, positions where static evaluation is severely behind often hinge on critical quiet defensive resources (king escapes, interpositions, pawn shield maneuvers, counter-attacks, trapping an attacking piece). Because Quiescence Search strictly explores captures and promotions, falling back to QS when static evaluation was low completely pruned all candidate non-tactical moves, causing tactical blunders and dropped games in positions that were otherwise defensible.
- **Revisit Conditions:** Only reconsider if combined with threat detection (e.g. only if opponent has no queen/major piece threats) or restricted strictly to depth 1 where QS explores checking moves.

---

### 1. 4-Ply Continuation History Table (-27.9 Elo)
- **Hypothesis:** Tracking move response correlations 4 plies back (the current side's move 2 turns ago) would refine quiet move ordering.
- **Match Result:** 115.0 / 250 (46.0%) vs v1.0.10, **-27.9 &plusmn; 35.7 Elo** (6.2% LOS).
- **Root Cause:** In fast games, 4 plies in the search tree often span different board topologies and tactical sub-plans. Incorporating 4-ply history diluted the strong tactical correlation signals from 1-ply (immediate response to opponent) and 2-ply (follow-up to our immediate previous move), while bloating memory footprint and cache contention.
- **Revisit Conditions:** Only revisit if heavily scaled down (e.g. weighted at 10–15% of 1-ply score) or restricted exclusively to deep quiet endgame positions.

---

### 2. Fail-Soft Quiescence Search `bestScore` Tracking (-20.9 Elo)
- **Hypothesis:** Tracking `bestScore` in QS and returning fail-soft scores (and storing `bestScore` in TT) would improve score accuracy for `AlphaBeta` and `CorrectionHistory`.
- **Match Result:** 117.5 / 250 (47.0%) vs v1.0.6, **-20.9 &plusmn; 38.0 Elo** (13.9% LOS).
- **Root Cause:** Quiescence search is an asymmetric cut-off heuristic: captures with $\text{SEE} < 0$ and moves failing delta pruning are completely pruned without search, and quiet moves are omitted. Because unsearched moves are pruned, any score $< \alpha$ does NOT represent the true minimax value of the tactical position. Leaking incomplete, pruning-skewed floor values into parent PVS re-search windows and TT bounds caused severe search tree instability.
- **Revisit Conditions:** Requires strict safeguards:
  1. Never store `TTFlags.UpperBound` in QS if any candidate tactical moves were pruned by Delta or SEE.
  2. Clamp `bestScore` to `Math.Max(bestScore, standPat)` when not in check (the player always retains the option to stand pat).

---

### 3. TT Move Ordering in Quiescence Search (-16.7 Elo)
- **Hypothesis:** Probing the Transposition Table in QS and searching `entry.BestMove` first would increase cutoffs.
- **Match Result:** 119.0 / 250 (47.6%) vs v1.0.4, **-16.7 &plusmn; 34.1 Elo** (16.7% LOS).
- **Root Cause:** Although benchmark tree size dropped by -8.2% (719k to 660k nodes), prioritizing TT moves caused tactical inaccuracies when TT entries were upper bounds or stale from previous iterations, bypassing delta/SEE pruning in QS.
- **Revisit Conditions:** Only probe TT in QS if entry depth $\ge 1$ and flag is `Exact` or `LowerBound` with $\text{SEE} \ge 0$.

---

### 4. Naive ProbCut (-249.6 Elo)
- **Hypothesis:** At depth $\ge 5$, performing a shallow QSearch probe when static eval $\ge \beta + 200$ would detect early fail-highs.
- **Match Result:** 48.0 / 250 (19.2%) vs Step 1.4, **-249.6 &plusmn; 44.0 Elo** (0.0% LOS).
- **Root Cause:** Naive ProbCut without Static Exchange Evaluation (SEE) or material verification pruned essential defensive tactical lines where the opponent had sacrificial winning counter-attacks.
- **Revisit Conditions:** Re-investigate only with strict SEE verification ($\text{SEE} \ge 0$), non-pawn material checks, and running a reduced-depth search ($\text{depth} - 4$) rather than a raw QSearch probe.

---

### 5. Singular Extensions Multi-Cut & Negative Extension (-2.5 Elo)
- **Hypothesis:** Multi-Cut prunes search when an alternative move beats beta at reduced depth; negative extension (`singularExtension = -1`) searches non-singular moves shallower.
- **Match Result:** 2668.0 / 5376 (49.63%) vs v1.0.5, **-2.5 &plusmn; 7.9 Elo** (26.5% LOS).
- **Root Cause:** While fixed-depth bench nodes dropped by -28.5%, it was an illusion: searching non-singular moves 1 ply shallower caused tactical blind spots in complex positions. When the TT move failed low, the engine either played an inferior move or wasted clock researching.
- **Revisit Conditions:** Keep Singular Extension +1 / +2 (Double Extension on wide margin), but completely omit Negative Extension.

---

### 6. Dedicated Tactical Move Generator in QS (-6.4 Elo)
- **Hypothesis:** Generating only captures and promotions when `!inCheck` in `QuiescenceSearch` would eliminate generating and filtering discarded quiet moves.
- **Match Result:** 505.0 / 1029 (49.08%) vs v1.0.3, **-6.4 &plusmn; 21.7 Elo** (15.3% LOS).
- **Root Cause:** While it achieved a +5.4% NPS speedup in isolated benchmarks, in tournament play it altered subtle move-ordering tie-breakers among equal-scoring captures in QSearch selection sort.
- **Revisit Conditions:** Repurposed exclusively for the candidate blunder checker at the root, where move ordering tie-breakers against baseline search are irrelevant.

---

### 7. Incremental `PawnKey` in `Board` (-2.7 Elo)
- **Hypothesis:** Maintaining `ulong PawnKey` incrementally in `Board` during `MakeMove` and `UnmakeMove` would speed up `CorrectionHistory` probing.
- **Match Result:** 4961.5 / 10000 (49.62%) vs v1.0.0, **-2.7 &plusmn; 6.1 Elo** (19.6% LOS).
- **Root Cause:** `MakeMove` and `UnmakeMove` execute millions of times per node across the entire search tree. In contrast, `CorrectionHistory` is only probed at leaf evaluation or quiet move cutoffs. Copying and maintaining extra `PawnKey` fields on every move imposed a per-node tax that outweighed the small savings of lazily bit-scanning 8–12 pawns on demand.
- **Revisit Conditions:** Permanent reject unless the board representation is refactored into a pointer-based state stack.

---

### 8. Lazy NNUE Accumulator Evaluation on Stack (-19.5 Elo)
- **Hypothesis:** Deferring accumulator vector copying and incremental updates until `Evaluate()` is invoked would save compute on cut nodes.
- **Match Result:** 236.0 / 500 (47.2%) vs v1.0.3, **-19.5 &plusmn; 31.1 Elo** (10.6% LOS).
- **Root Cause:** Checking dirty stack flags and looking up stack metadata inside the critical leaf evaluation path adds branching overhead. Additionally, falling back to full `ComputeFull` when non-evaluating evasion plies precede a leaf evaluation introduces latency spikes during sharp tactical exchanges.
- **Revisit Conditions:** Eager incremental updates remain strictly superior for low-depth alpha-beta search.

---

### 9. Bulk Incremental Feature Updates in Accumulator (-8.4 Elo)
- **Hypothesis:** Fusing piece additions and subtractions into single-pass SIMD updates (`Update1Add1Sub` and `Update1Add2Sub`) would cut accumulator memory loads/stores by 50–67% and eliminate loop overhead.
- **Match Result:** 243.0 / 498 (48.8%) vs v1.0.3, **-8.4 &plusmn; 22.8 Elo** (23.6% LOS).
- **Root Cause:** Loading and widening 2–3 feature weight vectors concurrently inside the inner SIMD loop doubles register pressure (requiring 8–11 SIMD registers). On modern x86 hardware with 32–48 KB L1 cache, sequential single-feature updates with 128-bit SIMD (`SubFeature` then `AddFeature`) run with minimal register pressure (only 4–5 registers) and execute cleanly out of L1 cache. The increased register contention resulted in lower overall search throughput (256k vs 300k NPS).
- **Revisit Conditions:** Only reconsider on architectures with 32+ architectural vector registers (e.g. AVX-512 with 32 ZMM registers).

---

### 10. Node Dominance Early Breakout (-12.5 Elo)
- **Hypothesis:** Breaking iterative deepening early if the best move has accumulated $\ge 85\%$ of all node visits at root would bank clock time.
- **Match Result:** 120.5 / 250 (48.2%) vs Step 2.3, **-12.5 &plusmn; 34.2 Elo** (23.6% LOS).
- **Root Cause:** Aborting iterative deepening solely when move visits $\ge 85\%$ broke tactical verification of late refutations; in sharp positions, a failing-low blunder often appears only in the final 10% of deeper iterations.
- **Revisit Conditions:** Must require score lead $> 150\text{ cp}$ over runner-up AND multi-depth stability before early termination.

---

### 11. Managed Array `ulong[]` Repetition Table (-9.9 Elo)
- **Hypothesis:** Replacing inline struct `RepetitionTable` with `ulong[]` would reduce `Board` struct size.
- **Match Result:** 2418.0 / 4978 (Aborted), **-9.9 &plusmn; 8.5 Elo** (<1% LOS).
- **Root Cause:** In C#, `Board` is a struct copied by value. Making `_history` a managed `ulong[]` caused both root and search boards to share the exact same underlying array reference. Search plies overwrote the real game history, causing false threefold repetition claims during winning games and missed repetitions when losing.
- **Revisit Conditions:** **Permanently rejected.** Value-type inline arrays (`[InlineArray]`) or fixed buffers must always be used for board history state.

---

### 12. Improving in NMP (-15.3 Elo)
- **Hypothesis:** Adding $r{+}{+}$ during Null Move Pruning when the position is improving would speed up search in advantageous positions.
- **Match Result:** 119.5 / 250 (47.8%) vs v0.0.4, **-15.3 &plusmn; 37.4 Elo** (21.0% LOS).
- **Root Cause:** Increasing NMP reduction when improving caused critical tactical zugzwang defenses and counter-sacrifices to be missed, turning won positions into losses.
- **Revisit Conditions:** Keep NMP reduction strictly dependent on depth, static eval vs beta, and pawn topology openness.

---

### 13. Classical Multi-Cut Pruning (-36.3 Elo)
- **Technique:** Section 1.5 in `docs/CPW_TECHNIQUES_TRACKER.md` (Björnsson & Marsland 1998, 2001).
- **Hypothesis:** At expected Cut-nodes with depth $\ge 6$, checking the top $M = 6$ moves at reduced depth ($\text{depth} - 1 - 3$) and pruning immediately when $C \ge 2$ moves fail high ($\ge \beta$) would save searching remaining moves and avoid full-depth re-searches.
- **Match Result:** Tier 1 Sanity (250 games at `1+0.01` vs v1.0.12): Score 112.0 / 250 (44.80%, W: 95, L: 121, D: 34), **-36.3 &plusmn; 39.0 Elo**, LOS: 3.25%. Timeouts: Dev 15 vs Base 18.
- **Root Cause:**
  1. **Premature Speculative Cutoffs without Full Verification:** Unlike LMR (which verifies any fail-high with a full-depth re-search before cutting off), classical Multi-Cut returns $\beta$ immediately based on 2 reduced-depth searches at $d - 4$. In modern engines with deep tactics, two superficially active moves (sacrifices, aggressive checks) often fail high at shallow depths because the opponent's refutation only appears 3–4 plies later. Cutting off without verification caused severe tactical blunders.
  2. **Overhead on All-Nodes:** At All-nodes of depth $\ge 6$, searching up to 6 moves at $d - 4$ is pure overhead because no move beats $\beta$.
  3. **Redundancy with Modern LMR:** Modern engines already search late quiet moves at logarithmic depth reductions. Multi-Cut was developed in 1998 for engines that searched all non-tactical moves at full depth ($d - 1$). In the modern LMR era, unverified shallow cutoffs introduce severe search instability for zero net benefit.
- **Revisit Conditions:** Modern engines (e.g. Stockfish) have completely abandoned classical Multi-Cut in favor of Singular Extensions and History-directed LMR. Classical Multi-Cut is permanently retired.

---

### 14. Margin-Based Double Singular Extensions (-41.9 Elo)
- **Technique:** Section 2.1 in `docs/CPW_TECHNIQUES_TRACKER.md`.
- **Hypothesis:** Restricting double singular extension (+2 plies) to cases where the singular verification search fails low by an additional safety margin below `singularBeta` (`sScore < singularBeta - (DoubleSingularMargin * depth)`) would prevent over-extending borderline singular moves and reduce search tree bloat.
- **Match Result:** Tier 1 Sanity (250 games at `1+0.01` vs v1.0.12): Score 110.0 / 250 (44.00%, W: 93, L: 123, D: 34), **-41.9 &plusmn; 35.2 Elo**, LOS: 0.90%. Timeouts: Dev 31 vs Base 25.
- **Root Cause:**
  1. **Alpha-Bound Truncation in Verification Search:** The singular verification search is conducted with a narrow scout window `[singularBeta - 1, singularBeta]`. In alpha-beta search with pruning, failing moves frequently return scores bounded at or close to `alpha` (`singularBeta - 1`). Consequently, `sScore` almost never drops below `singularBeta - (6 * depth)` (which requires alternative moves to return $> 36\text{ cp}$ below `alpha`).
  2. **Complete Starvation of +2 Extensions:** Because the extra margin was virtually unattainable through the scout window, the double extension rate collapsed to near 0%. Almost all singular moves in non-PV fail-high positions that previously received $+2$ plies were demoted to $+1$ ply.
  3. **Tactical Truncation on Forcing Lines:** In Anak, the established $+2$ extension on Cut-nodes (`!isPv && ttScore >= beta`) is a vital tactical engine: it rapidly establishes conclusive refutations on critical forcing moves. Starving these nodes of their second extension resulted in tactical failures and blunders in sharp positions.
- **Revisit Conditions:** Retain the baseline singular extension formulation (`singularExtension = (!isPv && ttScore >= beta) ? 2 : 1`). Any multi-margin extension requires re-architecting the verification search window or using open fail-soft bounds.

---

### 15. Recapture Extensions (-22.3 Elo)
- **Technique:** Section 2.2 in `docs/CPW_TECHNIQUES_TRACKER.md`.
- **Hypothesis:** Extending by $+1$ ply when the current move is a recapture on the exact square of the opponent's previous capture (`move.To == prev1To` with non-negative SEE) would ensure tactical piece exchanges are fully resolved in the main tree, mitigating the horizon effect.
- **Match Result:** Tier 1 Sanity (250 games at `1+0.01` vs v1.0.12): Score 117.0 / 250 (46.80%, W: 99, L: 115, D: 36), **-22.3 &plusmn; 40.6 Elo**, LOS: 13.92%. Timeouts: Dev 32 vs Base 25.
- **Root Cause:**
  1. **Redundancy with Quiescence Search (QS):** In modern engines like Anak, tactical piece trades and recaptures are already handled cleanly and completely by the Quiescence Search at leaf nodes (which evaluates all captures until a quiet position is reached).
  2. **Search Tree Dilation & Clock Pressure:** Adding an extension in the main tree on trade sequences inflates the branching factor and consumes node budget on forcing exchanges that QS resolves for free. This node dilation caused severe clock overruns (32 timeouts vs 25) and shallower overall iteration depth in non-tactical phases.
- **Revisit Conditions:** Modern engines have permanently retired manual capture/recapture extensions in favor of Quiescence Search and Singular Extensions. Permanently retired.

---

### 16. One-Reply / Forced Move Extensions (-40.5 Elo)
- **Technique:** Section 2.3 in `docs/CPW_TECHNIQUES_TRACKER.md`.
- **Hypothesis:** When the current position has exactly 1 legal move (`picker.HasOnlyOneLegalMove()`), extending search by $+1$ ply has a branching factor of 1 ($b = 1$) and should prevent horizon truncation on forced sequences at negligible node cost.
- **Match Result:** Tier 1 Sanity (250 games at `1+0.01` vs v1.0.12): Score 110.5 / 250 (44.20%, W: 91, L: 120, D: 39), **-40.5 &plusmn; 37.8 Elo**, LOS: 1.68%. Timeouts: Dev 15 vs Base 6.
- **Root Cause:**
  1. **Interaction with Blanket Check Extensions:** In Anak, check extension already exists unconditionally: every check position receives `if (inCheck) depth++`. When black is in check and has only 1 evasion, adding a one-reply extension stacked with the check extension produced a $+2$ plies extension, rapidly expanding check-forcing subtrees far deeper than the nominal search horizon.
  2. **Explosion at the Successor Node:** Although the one-reply node itself has $b = 1$, the opponent's reply at the very next ply is typically NOT forced (branching factor $b \ge 30$). Searching all 30 of the opponent's replies at full extended depth multiplied the size of the subtree exponentially, consuming search time on forcing sequences and causing a 2.5x increase in timeout losses (15 timeouts vs 6).
- **Revisit Conditions:** Modern engines (like Stockfish) avoid hard-coded ply extensions for checks and one-replies, relying instead on Singular Extensions and Quiescence Search. Permanently retired.

---

### 17. Passed Pawn Push Extensions (-12.4 Elo)
- **Technique:** Section 2.4 in `docs/CPW_TECHNIQUES_TRACKER.md`.
- **Hypothesis:** Extending by $+1$ ply when an unblocked passed pawn advances to the 6th or 7th rank (`rank >= 6` or `rank <= 1`) would prevent horizon truncation in pawn promotion races and deep endgames.
- **Match Result:**
  - Tier 1 Sanity (250 games at `1+0.01` vs v1.0.12): Score 126.5 / 250 (50.60%, W: 103, L: 100, D: 47), **+4.2 &plusmn; 38.2 Elo**, LOS: 58.51%. Graduated to Tier 2.
  - Tier 2 Validation (SPRT [0.0, 3.0] vs v1.0.12, 3,094 games): Score 1492.0 / 3094 (48.22%, W: 1287, L: 1397, D: 410), **-12.4 &plusmn; 10.8 Elo**, LLR: -1.24, LOS: 0.84%. **Failed (Regression) &rarr; Rejected & Reverted**.
- **Root Cause:**
  1. **Tree Dilation in Complex Positions:** While passed pawn extensions demonstrated clear node-count speedups in pure, isolated endgame positions (such as the canonical test suites), in real middlegames and complex endgames with multiple pieces, pushing a passed pawn to the 6th/7th rank opens dozens of tactical responses for the defending side. Extending the pusher by $+1$ ply forces the entire subtree of defensive resources to be searched deeper as well, bloating the tree and starving critical tactical variations elsewhere.
  2. **Redundancy with Multi-Tier Neural Networks:** Modern NNUE evaluation already heavily prioritizes advanced passed pawns and applies nonlinear bonuses to passers on the 6th and 7th ranks. The engine naturally targets and plays these pawn pushes without needing artificial search tree dilation.
- **Revisit Conditions:** Modern engines have moved away from manual geometric/piece-specific ply extensions in favor of singular extensions and time management extensions. Permanently retired.

---

### 18. Selective / Restricted Check Extensions (-33.5 Elo)
- **Technique:** Section 2.5 in `docs/CPW_TECHNIQUES_TRACKER.md`.
- **Hypothesis:** Restricting blanket $+1$ check extensions (`if (inCheck) depth++`) to PV-only nodes (`isPv && inCheck`) or completely removing them will eliminate search tree bloat and improve NPS/throughput without missing critical tactical lines.
- **Match Results:**
  - *Variant A (Complete Removal of Check Extensions):* Tier 1 Sanity (250 games at `1+0.01` vs v1.0.12): Score 121.0 / 250 (48.40%, W: 101, L: 109, D: 40), **-11.1 &plusmn; 38.9 Elo**, LOS: 28.65%.
  - *Variant B (PV-Only Check Extensions):* Tier 1 Sanity (250 games at `1+0.01` vs v1.0.12): Score 113.0 / 250 (45.20%, W: 78, L: 102, D: 70), **-33.5 &plusmn; 36.1 Elo**, LOS: 3.34%. **Hard Regression (< 47.0%) &rarr; Rejected & Reverted**.
- **Root Cause:**
  1. **Scout / Cut-Node Premature Cutoffs & Inaccuracy:** In modern PVS engines, over 90% of searches occur at non-PV nodes using null-window scout searches (`[alpha, alpha + 1]`). When non-PV check extensions are disabled, scout searches reach leaf/quiescence depth 1 ply earlier. If the opponent delivers a series of checks, the scout search fails to see the refutation (or erroneously evaluates an escape as winning), leading to either false cutoffs or expensive re-search storms when PV verification is forced.
  2. **Tactical Depth Deficit:** In complex mating or forcing check situations, 1 ply of depth is decisive. Blanket check extensions (`if (inCheck) depth++`) remain the gold standard in Anak for maintaining complete tactical vision across all branches.
- **Revisit Conditions:** Retain baseline blanket check extensions (`if (inCheck && depth < MaxSearchDepth) depth++;`). Only revisit if combined with comprehensive evasion tree searching and tactical check generation in Quiescence Search.

---

### 19. Advanced Passed Pawn Pushes in Quiescence Search (-11.9 Elo)
- **Technique:** Section 3.2 in `docs/CPW_TECHNIQUES_TRACKER.md`.
- **Hypothesis:** Generating and searching quiet pawn pushes advancing to the 7th rank (for White) or 2nd rank (for Black) at the QS root (`qsDepth == 0`) with non-negative SEE (`see >= 0`) will resolve immediate promotion threats at leaf nodes and avoid horizon effect blunders.
- **Match Results:**
  - *Tier 1 Sanity (250 games at `1+0.01` vs v1.0.13):* Score 126.0 / 250 (50.40%, W: 101, L: 99, D: 50), **+2.8 &plusmn; 31.9 Elo**, LOS: 56.81%, PairsRatio: 1.10.
  - *Tier 2 SPRT Validation (758 games at `1+0.01` vs v1.0.13):* Score 366.0 / 758 (48.28%, W: 279, L: 305, D: 174), **-11.9 &plusmn; 19.8 Elo**, LOS: 11.82%, PairsRatio: 0.91, LLR: -0.31. **Regression &rarr; Aborted & Reverted**.
- **Root Cause:**
  1. **Asymmetric Tactical Horizon in QS:** In Quiescence Search, move generation is strictly limited to captures and promotions (and checks at QS root). When an advanced quiet pawn push to the 7th rank is searched in QS, the pusher gets an extra ply to threaten promotion, but the defending side only has captures and check evasions available in QS—they cannot play quiet blockading or defensive moves (e.g. `...Kd7`, `...Rd8`, or `...Bc8`).
  2. **False Cutoffs & Premature Fail-Highs:** Because the defender is starved of quiet defensive resources in QS, the engine erroneously assumes the pawn will promote cleanly on the next ply, creating false fail-high cutoffs and over-optimistic evaluations on lines where the opponent easily refutes or rounds up the pawn on the actual board.
  3. **Redundancy with Multi-Tier NNUE:** Modern NNUE evaluation already heavily prioritizes passed pawns and proximity to queening statically without needing speculative quiet moves in Quiescence Search.
- **Revisit Conditions:** Quiescence search should strictly remain restricted to captures, promotions, and checks. Permanently retired.

---

### 20. Dedicated Countermove History Table & Blended Quiet Move Scoring (+3.4 Elo — Stagnant / Flat)
- **Technique:** Section 4.1 in `docs/CPW_TECHNIQUES_TRACKER.md`.
- **Hypothesis:** Blending 1-ply Continuation History (Countermove History, CMH, $2\times$ weight) and 2-ply Continuation History (Followup History, FMH) directly into quiet move scoring ($\text{score} = \text{Butterfly} + 2 \times \text{CMH} + \text{FMH}$) and removing the standalone positive-only `ContinuationMoves` stage will eliminate redundant move-picker loops and improve quiet move ordering quality.
- **Match Results:**
  - *Tier 1 Sanity (250 games at `1+0.01` vs v1.0.13):* Score 126.5 / 250 (50.60%, W: 103, L: 100, D: 47), **+4.2 &plusmn; 37.6 Elo**, LOS: 58.64%, PairsRatio: 1.00. (Passed sanity gate).
  - *Tier 2 Validation SPRT (2,062 games at `1+0.01` vs v1.0.13):* Score 1041.0 / 2062 (50.48%, W: 769, L: 749, D: 544), **+3.4 &plusmn; 12.5 Elo**, LOS: 70.17%, PairsRatio: 1.01, LLR: 0.13 (4.4% towards H1). **Aborted & Reverted**.
- **Root Cause:**
  1. **Disruption of Staged Pruning Pipeline:** Anak's move picker was carefully tuned around a strict staged sequence: TT Move -> Good Captures -> Killer 0/1 -> Countermove -> Positive Continuation Moves -> Butterfly Quiets -> Bad Captures. Trying all positive continuation moves first before ANY negative/neutral continuation quiet moves provided an effective soft-stage filter that allowed high-probability tactical responses to fail high early without computing full linear combinations for all 30+ quiet moves.
  2. **Dilution of Butterfly History Signal:** Butterfly history tracks global square-to-square move quality across the entire tree, while 1-ply continuation history is sparse and highly context-dependent. Giving 1-ply continuation $2\times$ weight promoted moves that were successful in isolated branches but strategically terrible in the current position, displacing well-established butterfly killer moves.
- **Revisit Conditions:** Only revisit if continuation history tables are tuned with continuous SPSA weights or normalized relative to history sample counts (Technique 4.2).

---

### 21. Blanket Check Exemptions in Shallow Futility, LMP, SEE Pruning, and LMR (-19.1 Elo)
- **Hypothesis:** Exempting all giving-check moves (`!board.GivesCheck(move)`) from Shallow Futility Pruning, Late Move Pruning (LMP), and SEE Pruning, while reducing LMR on quiet checks (`isTactical: givesCheck` and skipping `!improving` reduction), would prevent pruning sacrificial mating checks at shallow depths.
- **Match Results:**
  - *Tier 2 SPRT Validation (620 games at `1+0.01` vs v1.0.15):* Score 293.0 / 620 (47.26%, W: 208, L: 242, D: 170), **-19.1 &plusmn; 22.6 Elo** (`-23.14 nElo`), LLR: -0.38. **Regression &rarr; Aborted & Reverted**.
- **Root Cause:**
  1. **Compounding with Unconditional $+1$ Check Extension:** Anak already applies an unconditional $+1$ ply check extension (`if (inCheck && depth < MaxSearchDepth) depth++;`) at the start of every node in check. Exempting negative-SEE spite checks (`Qxf7+`, `Qh4+`, `Bc5+`) from SEE pruning and shallow futility pruning caused useless spite checks to survive at shallow depths and immediately receive a $+1$ ply extension, exploding the branching factor.
  2. **Double-Rewarding Checks in LMR:** Because checks already receive $+1$ ply from the check extension at the child node, reducing `r` by an additional 1–2 plies in LMR resulted in searching non-critical checks 2–3 plies deeper than equivalent quiet moves, starving main variations of search depth in bullet time controls.
- **Revisit Conditions:** Never exempt negative-SEE checks from SEE pruning or reduce LMR on checks while blanket $+1$ check extension (`if (inCheck) depth++`) is active.
