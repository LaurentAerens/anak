# Anak v1.2.20 Release Notes

**Release Date:** 2026-12-01  
**Category:** NNUE / Extended Training Convergence (Patch Release)  
**Estimated Rating:** **3326 ± 5 Elo** (1T)

---

## Summary

`v1.2.20` (**Experiment 4 — Pure `v2_train_300m` Control**) proves that the `v1.2.16` production NNUE was significantly undertrained. Warm-starting from the original `v1.2.16` `anak.nnue` weights and training for **3 additional epochs over all 300M pure `v2_train_300m.v2bin` records** (zero weakness/mined data, `5.7 min` on RTX 4090) gained **`+8.56 ± 5.63` logistic Elo** (**`+11.58 ± 7.61` fastchess nElo**, **`99.86%` LOS**) over `v1.2.19` (`+28 Elo` cumulative over `v1.2.16`'s base NNUE).

### Key Changes

1. **Extended Pure-Dataset NNUE Convergence (`networks/anak.nnue`)**
   - Warm-started from original `v1.2.16` `anak.nnue` via `--init-nnue` and trained 3 full epochs (`900M` total position updates) on pure `training/data/v2_train_300m.v2bin` (`lr = 3e-5 → 5e-6`, `batch_size = 16384`, `wdl = 0.25`, Train Loss `0.003073 → 0.003049`, `EMA Val Loss = 0.003762` improving every epoch).

---

## Validation

- **Unit Tests:** `dotnet test -c Release` — **420 / 420 passed** (0 failed, 0 skipped; `baseline_snapshots_64.json` regenerated for the `v1.2.20` NNUE).
- **8,000-Game Self-Play (`v1.2.20` vs `v1.2.19` at `1+0.01`):** `4098.5 / 8000` (`51.23%`, `2531W / 2334L / 3135D`), **`+8.56 ± 5.63` logistic Elo** (**`+11.58 ± 7.61` fastchess nElo**, **`99.86%` LOS**, `LLR: +2.00`, `Ptnml(0-2): [277, 925, 1456, 1008, 334]`, `0` timeouts).
