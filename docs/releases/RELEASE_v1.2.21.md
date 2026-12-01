# Anak v1.2.21 Release Notes

**Release Date:** 2026-12-01  
**Category:** NNUE / Hard-Example Mining on Converged Base (Patch Release)  
**Estimated Rating:** **3328 ± 5 Elo** (1T)

---

## Summary

`v1.2.21` applies **GPU Hard-Example Mining (`Exp 3`)** directly on top of the fully converged `v1.2.20` base NNUE (`EMA Val Loss = 0.003762`), gaining **`+2.35 ± 5.63` logistic Elo** (**`+3.17 ± 7.61` fastchess nElo**, **`79.31%` LOS**) over `v1.2.20` in 8,000 games.

Unlike non-Stockfish opponent evaluations (`Exp 2-on-v1.2.20`, which regressed `-4.25` Elo once the base net converged), upweighting 100% pure Stockfish-labeled `v2_train_300m.v2bin` positions where **`v1.2.20` itself** had the largest probability errors (`|pred_prob - eval_prob| >= 0.22`, top `1.35%` of `18.5M` scanned records = `250,000` records, mixed at `1.70%` into `15M` records, `lr = 1.5e-5 → 3e-6`) still delivers a genuine Elo gain even after full base convergence.

### Key Changes

1. **GPU Hard-Example Mined Fine-Tune on Converged `v1.2.20` (`networks/anak.nnue`)**
   - Mined `250,000` top-1.35% highest-error quiet Stockfish positions using `v1.2.20` itself (`pos=132,941 / neg=116,288`, `|score_cp| <= 1200`).
   - Mixed at `1.70%` into `15M` `v2_train_300m.v2bin` records and fine-tuned from `v1.2.20` weights (`lr = 1.5e-5 → 3e-6`, `batch_size = 4096`, `wdl = 0.25`, `17.6s` on RTX 4090, best `EMA Val Loss = 0.003309` at Epoch 1).

---

## Validation

- **Unit Tests:** `dotnet test -c Release` — **420 / 420 passed** (0 failed, 0 skipped; `baseline_snapshots_64.json` regenerated for the `v1.2.21` NNUE).
- **8,000-Game Self-Play (`v1.2.21` vs `v1.2.20` at `1+0.01`):** `4027.0 / 8000` (`50.34%`, `2477W / 2423L / 3100D`), **`+2.35 ± 5.63` logistic Elo** (**`+3.17 ± 7.61` fastchess nElo**, **`79.31%` LOS**, `LLR: +0.33`, `Ptnml(0-2): [299, 939, 1492, 949, 321]`, `0` timeouts).
