# Anak `v1.3.23` — Root Node-Distribution Shannon Entropy Time Management (+2.87 Elo / +7.49 nElo)

**Release Date:** 2026-12-15  
**Estimated Elo:** **3569 ± 6 (1T)** (`+2.87 ± 4.12` logistic Elo / `+7.49 ± 10.77` fastchess nElo vs `v1.3.22`, `91.35%` LOS)

## Summary of Changes

### Root Node-Distribution Shannon Entropy Time Management (`AlphaBetaEngine.cs`)
- **Problem:** `bestMoveFraction` alone cannot distinguish between a two-way candidate race (`45%` vs `45%`) and a chaotic multi-way tactical position (`45%` vs five `11%` moves).
- **Solution:** In `RunMainSearch` (`currentDepth >= 6`), compute the normalized Shannon entropy `normEntropy = H(p) / ln(activeMoves)` across `_rootCandidates` node counts and apply `entropyScale = Clamp(0.85 + normEntropy * 0.45, 0.85, 1.30)` to `nodeScale` (clamped `[0.50, 1.80]`).
  - Concentrates time savings when search effort is dominated by a single move (`normEntropy` low).
  - Extends soft time budget when node effort is spread across many competing root candidates (`normEntropy` high).

## Validation

### Tier 1 Sanity (`3+0.03`, `64 MB` hash, 1T, 250 games vs `v1.3.22`)
- **Score:** `131.5 / 250` (`52.60%`, `66W / 53L / 131D`)
- **Elo:** `+18.08 ± 20.76` logistic Elo / `+37.62 ± 43.07` nElo (`95.66%` LOS)

### Tier 2 Blitz SPRT (`5+0.05`, `64 MB` hash, 1T, 4,000 games vs `v1.3.22`)
- **Score:** `2016.5 / 4000` (`50.41%`, `862W / 829L / 2309D`)
- **Elo:** `+2.87 ± 4.12` logistic Elo / `+7.49 ± 10.77` fastchess nElo (`91.35%` LOS, `LLR: +0.43`)
- **Pentanomial:** `Ptnml(0-2): [14, 220, 1500, 251, 15]`
- **PGN:** `tools/fastchess/results/anak_dev_vs_v1.3.22_20261215_204038.pgn`

### Unit Tests
- `dotnet test -c Release`: `437 / 437` passed (`0` failed, `0` skipped).
