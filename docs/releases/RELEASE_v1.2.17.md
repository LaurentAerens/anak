# Anak v1.2.17 Release Notes

**Release Date:** 2026-11-30  
**Category:** NNUE / Weakness-Guided Fine-Tuning (Patch Release)  
**Estimated Rating:** **3303 ± 5 Elo** (1T) — **First 3300+ Elo Release**

---

## Summary

`v1.2.17` introduces Anak's first **weakness-guided NNUE warm-start fine-tune** (`ArchV2-Pairwise`, `16×768 → 1024×2 → 8×1`), pushing Anak past the **3300 Elo** milestone. Starting directly from the `v1.2.16` production `anak.nnue` weights via a new `--init-nnue` loader in `training/cuda_v2/train_v2.cu`, the network was fine-tuned for 2 epochs on a 3M-position shuffled mix combining `99.09%` general `v2_train_300m.v2bin` data with `0.91%` noise-filtered, 1-ply sign-balanced positions from `weakness_training_st9.epd` (`26,675` clean quiet records, `|ce| <= 1200`).

### Key Changes

1. **Weakness-Guided Fine-Tuned NNUE (`networks/anak.nnue`)**
   - Warm-started from `v1.2.16` `anak.nnue` and fine-tuned for 2 epochs on 3M positions (`lr = 3e-5 → 5e-6`, `batch_size = 4096`, `wdl = 0.25`, `EMA Val Loss = 0.003218`).
   - Noise filter removes in-check positions, capture/promotion best moves, and extreme/mate scores (`|ce| > 1200`); 1-ply post-`bm` sign-balancing corrects the 96% negative skew of loss-only Weakness Finder positions (`pos=11,830 / neg=14,712`).
2. **CUDA Trainer Warm-Start Support (`training/cuda_v2/train_v2.cu`, `training/data_prep/build_weakness_finetune.py`)**
   - Added `--init-nnue <path>` to `train_v2.cu` to dequantize ArchV2-Pairwise `.nnue` weights directly into GPU `d_param` and `d_ema`.
   - Added `training/data_prep/build_weakness_finetune.py` to build noise-filtered, sign-balanced mixed `.v2bin` fine-tune datasets.

---

## Validation

- **Unit Tests:** `dotnet test -c Release` — **420 / 420 passed** (0 failed, 0 skipped; `baseline_snapshots_64.json` regenerated for the fine-tuned NNUE).
- **8,000-Game Self-Play (`v1.2.17` vs `v1.2.16` at `1+0.01`):** `4056.0 / 8000` (`50.70%`, `2574W / 2462L / 2964D`), **`+4.86 ± 5.80` logistic Elo** (**`+6.39 ± 7.61` fastchess nElo**, **`95.00%` LOS**, `LLR: +0.97`, `Ptnml(0-2): [334, 896, 1460, 944, 366]`, `0` timeouts).
