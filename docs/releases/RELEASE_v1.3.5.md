# Anak v1.3.5 Release Notes

**Release Date:** 2026-12-12  
**Category:** 1B GPU Hard-Example Mined Dual-Head NNUE Fine-Tune (Patch Release)  
**Estimated Rating:** **3529 ± 8 Elo** (**`+2.69 ± 7.61` normalized Elo** / **`+1.07 ± 10.77` fastchess nElo** / **`+0.61 ± 6.10` logistic Elo** vs `v1.3.4` in 4,000 games at `5+0.05`, **`57.74%` LOS**)

---

## Summary

`v1.3.5` upgrades Anak's Shared-FT Dual-Head NNUE (`0x0005`, `24.14 MB` L3-resident) via **GPU hard-example mining** directly against `v1.3.4` on the 1,000,000,000-position dataset, followed by a 1B-anchored warm-start fine-tune.

### Key Changes

1. **Dual-Head (`0x0005`) GPU Hard-Example Miner (`training/cuda_v2/mine_hard_examples.cu`)**
   - Added full Dual-Head (`0x0005`) CUDA forward-pass support (`score_err_dualhead_kernel`) to evaluate `v1.3.4` directly on the RTX 4090 at streaming speed.
   - Scanned **516.5M** records from the 1B dataset (`v2_train_1b.v2bin`) in `85.95s` to mine **30,000,000 fresh `v1.3.4` hard examples** (`15.12M` positive, `14.80M` negative, `min_prob_err = 0.14`, `max_abs_cp = 1200`).

2. **1B-Anchored Hard-Example Fine-Tuning (`networks/anak.nnue`)**
   - Warm-started from `v1.3.4` on the full `1B` anchor dataset + `30M` freshly mined hard examples repeated `3×` (`1,088M` records/epoch) for 2 epochs (`LR 1.2e-4 -> 5e-6`, `WDL = 0.35`, `SkipAux = 0.20`), reaching **`0.004731`** EMA Val Loss in `11m 33s` without catastrophic forgetting.

---

## Validation

- **Unit Tests:** `dotnet test -c Release` — **437 / 437 passed** (`0` failed, `0` skipped).
- **Tier 1 Sanity (`3+0.03`, 250 games vs `v1.3.4`):** `141.0 / 250` (`56.40%`, `+71 -39 =140`, **`+44.72 ± 23.83` logistic Elo**, **`99.99%` LOS**).
- **Tier 2 Blitz Validation (`5+0.05`, 64 MB hash, 1T, 4,000 games vs `v1.3.4`):** `2003.5 / 4000` (`50.09%`, `+908 -901 =2191`, `Ptnml(0-2): [34, 494, 946, 483, 43]`, **`+0.61 ± 6.10` logistic Elo**, **`+1.07 ± 10.77` fastchess nElo**, **`+2.69 ± 7.61` normalized Elo**, **`57.74%` LOS**, `LLR: -0.04`).
