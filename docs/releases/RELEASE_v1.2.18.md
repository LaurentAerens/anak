# Anak v1.2.18 Release Notes

**Release Date:** 2026-12-01  
**Category:** NNUE / Multi-Opponent Weakness Fine-Tuning (Patch Release)  
**Estimated Rating:** **3310 ± 5 Elo** (1T)

---

## Summary

`v1.2.18` scales weakness-guided NNUE warm-start fine-tuning (**Experiment 2**) across **all engine tiers (`2000–3400 Elo`)** from `weakness_finder.duckdb`, adding **`+7.25 ± 5.52` logistic Elo** (**`+10.01 ± 7.61` fastchess nElo**, **`99.50%` LOS**) on top of `v1.2.17` (`+12.1 Elo` / `+16.4 nElo` total over `v1.2.16`'s base NNUE).

Starting cleanly from the original `v1.2.16` `anak.nnue` weights via `--init-nnue`, the network was fine-tuned on a **15M-position** shuffled dataset combining `98.26%` general `v2_train_300m.v2bin` positions with `1.74%` (`255,683`) noise-filtered, 1-ply sign-balanced, real-WDL weakness positions (`229,008` multi-opponent high-disagreement plies across Clover-3.1, Weiss-1.4, Altair-5.0.0, Laser-1.7, Weiss-1.0, FabChess, Lynx, etc. + `26,675` clean ST9 Stockfish-9 positions).

### Key Changes

1. **Multi-Opponent Weakness Fine-Tuned NNUE (`networks/anak.nnue`)**
   - Warm-started from original `v1.2.16` `anak.nnue` and fine-tuned on 15M positions (`lr = 3e-5 → 5e-6`, `batch_size = 4096`, `wdl = 0.25`, best `EMA Val Loss = 0.003265` at Epoch 1).
   - Noise filter drops in-check positions, capture/promotion moves, and `|eval| > 1200`; 1-ply sign-balancing (`pos=116,319 / neg=107,902`) eliminates sign skew while retaining true game WDL.
2. **Multi-Opponent DuckDB Dataset Builder (`training/data_prep/build_exp2_duckdb_finetune.py`)**
   - Extracts high-disagreement quiet positions from all `Clover-3.1` games and all loss/draw games across every weaker tier in `weakness_finder.duckdb`, merges with cleaned `weakness_training_st9.epd`, and mixes with `v2_train_300m.v2bin`.

---

## Validation

- **Unit Tests:** `dotnet test -c Release` — **420 / 420 passed** (0 failed, 0 skipped; `baseline_snapshots_64.json` regenerated for the `v1.2.18` NNUE).
- **8,000-Game Self-Play (`v1.2.18` vs `v1.2.17` at `1+0.01`):** `4083.5 / 8000` (`51.04%`, `2487W / 2320L / 3193D`), **`+7.25 ± 5.52` logistic Elo** (**`+10.01 ± 7.61` fastchess nElo**, **`99.50%` LOS**, `LLR: +1.69`, `Ptnml(0-2): [265, 906, 1545, 965, 319]`, `0` timeouts).
