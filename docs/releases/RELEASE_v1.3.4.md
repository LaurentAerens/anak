# Anak v1.3.4 Release Notes

**Release Date:** 2026-12-12  
**Category:** Shared-FT Dual-Head NNUE & 1B-Position Training (Patch Release)  
**Estimated Rating:** **3526 ± 13 Elo** (**`+50.18 ± 12.44` logistic Elo** / **`+83.57 ± 17.49` fastchess nElo** vs `v1.3.3` in 1,520 games at `5+0.05`, **`100.00%` LOS**, SPRT `[0.00, 3.00]` H1 accepted)

---

## Summary

`v1.3.4` introduces Anak's **Shared-FT Dual-Head NNUE** architecture (`0x0005`, `24.14 MB`) trained on **1,000,000,000 clean positions** — breaking the **3500 Elo** milestone with a **`+50.18 Elo`** Blitz gain over `v1.3.3` while keeping the entire Feature Transformer L3-cache resident.

### Key Changes

1. **Shared-FT Dual-Head NNUE Architecture (`NnueConstants.cs`, `NnueWeights.cs`, `MultiTierNnueEvaluator.cs`)**
   - Keeps the `16×768 -> 1024` INT16 Feature Transformer at `24 MB` (fitting cleanly inside a single 32 MB L3 cache CCD, avoiding the L3-spill cliff of wider single-layer nets).
   - Attaches two co-calibrated heads per output bucket (`8` material-phase buckets):
     - **Fast Skip Head (`1024 -> 1`):** Evaluates lopsided / QSearch positions (`|skipCp| >= MlpThreshold`, default `350`) with zero MLP overhead (`1.88M NPS` standalone).
     - **Big Residual MLP Head (`1024 -> 16 -> 32 -> 1`):** Adds nonlinear multi-concept evaluation on close/critical positions (`|skipCp| < MlpThreshold`).
   - Added `MlpThreshold` UCI spin option (default `350`, range `0..5000`).

2. **Branchless NNZ + AVX-512BW Single-Register L1 Inference (`NnueInference.cs`)**
   - Extracts 16-bit non-zero chunk bitmasks during the fused AVX-512BW / AVX2 Pairwise-Mul + Skip pass (`ExtractMostSignificantBits`).
   - Evaluates the transposed `[HL/4][16][4]` INT8 L1 layer in a single `Vector512<int>` register over only non-zero chunks via `BitOperations.TrailingZeroCount` (zero branch mispredictions), cutting MLP latency by **3×** (`+48%` Full-MLP NPS, `+33%` Gated NPS).

3. **1B-Position CUDA Training (`training/cuda_v2/train_v3.cu`)**
   - Added co-calibrated auxiliary skip-head loss (`--skip-aux 0.20`), WDL annealing (`--wdl-start 0.15 --wdl-end 0.35`), `--init-nnue` warm-start, and `--extra-data` fine-tuning support.
   - Trained for 10 epochs (`10B` position-views) on 1B clean positions unpacked from `d11`/`d10`/`d9` binpacks, reaching **`0.004714`** EMA Val Loss.

---

## Validation

- **Unit Tests:** `dotnet test -c Release` — **437 / 437 passed** (`0` failed, `0` skipped), including bit-exact SIMD-vs-scalar parity tests for both `Skip` and `Skip + MLP` heads.
- **Tier 1 Sanity (`3+0.03`, 250 games vs `v1.3.3`):** `147.5 / 250` (`59.00%`, `+86 -41 =123`, **`+63.23 ± 24.72` logistic Elo**, `100.00%` LOS).
- **Tier 2 Blitz SPRT (`5+0.05`, 64 MB hash, 1T vs `v1.3.3`):** **H1 Accepted** (`LLR: +2.96`, `1,520` games, `869.0 / 1520 = 57.17%`, `+494 -276 =750`, `Ptnml(0-2): [6, 124, 324, 255, 49]`, **`+50.18 ± 12.44` logistic Elo**, **`+83.57 ± 17.49` fastchess nElo**, **`100.00%` LOS**).
