# Anak v1.2.19 Release Notes

**Release Date:** 2026-12-01  
**Category:** NNUE / GPU Hard-Example Mining Fine-Tuning (Patch Release)  
**Estimated Rating:** **3317 ± 5 Elo** (1T)

---

## Summary

`v1.2.19` introduces **GPU Hard-Example Mined NNUE Fine-Tuning (Experiment 3)**, gaining **`+7.08 ± 5.53` logistic Elo** (**`+9.75 ± 7.61` fastchess nElo**, **`99.40%` LOS**) over `v1.2.18` (`+19 Elo` cumulative over `v1.2.16`'s base NNUE).

Using a new native CUDA hard-example miner (`training/cuda_v2/mine_hard_examples.cu`), the `v1.2.16` `anak.nnue` network streamed through `17.8M` records of `v2_train_300m.v2bin` in `2.92s` on the RTX 4090 to extract the top `1.40%` highest-error quiet positions (`250,000` records where `|pred_prob - eval_prob| >= 0.22` and `|score_cp| <= 1200`, naturally sign-balanced `130,761` pos / `118,414` neg with true Stockfish scores and game WDL). Mixing these `250,000` mined hard examples (`1.70%`) into `15M` shuffled `v2_train_300m.v2bin` records and warm-start fine-tuning from `v1.2.16` weights (`17.4s` on RTX 4090) produced Anak's strongest NNUE yet.

### Key Changes

1. **GPU Hard-Example Mined Fine-Tuned NNUE (`networks/anak.nnue`)**
   - Warm-started from original `v1.2.16` `anak.nnue` and fine-tuned on `15M` positions (`98.30%` `v2_train_300m` + `1.70%` GPU-mined hard examples, `lr = 3e-5 → 5e-6`, `batch_size = 4096`, `wdl = 0.25`, best `EMA Val Loss = 0.003274` at Epoch 1).
2. **Native CUDA Hard-Example Miner (`training/cuda_v2/mine_hard_examples.cu`)**
   - Evaluates `v2_train_300m.v2bin` at ~6M positions/sec on RTX 4090 and exports records exceeding `--min-prob-err` within `--max-abs-cp`.

---

## Validation

- **Unit Tests:** `dotnet test -c Release` — **420 / 420 passed** (0 failed, 0 skipped; `baseline_snapshots_64.json` regenerated for the `v1.2.19` NNUE).
- **8,000-Game Self-Play (`v1.2.19` vs `v1.2.18` at `1+0.01`):** `4081.5 / 8000` (`51.02%`, `2517W / 2354L / 3129D`), **`+7.08 ± 5.53` logistic Elo** (**`+9.75 ± 7.61` fastchess nElo**, **`99.40%` LOS**, `LLR: +1.64`, `Ptnml(0-2): [285, 862, 1571, 969, 313]`, `0` timeouts).
