# Anak `v1.3.26` — Fractional Fixed-Point LMR (`1024`-Scaled) (+0.17 Elo / +0.31 nElo)

**Release Date:** 2026-12-16  
**Estimated Elo:** **3572 ± 6 (1T)** (`+0.17 ± 6.07` logistic Elo / `+0.31 ± 10.77` fastchess nElo vs `v1.3.25`, `52.24%` LOS)

## Summary of Changes

### Fractional `1024`-Scaled LMR (`AlphaBetaEngine.cs`)
- **Problem:** Integer LMR truncated `baseVal + ln(depth)*ln(moves)/divVal` before adding topology, history (`statScore / 8192`), and heuristic adjustments, losing sub-ply precision.
- **Solution:**
  - Store `Math.Round(reduction * 1024.0)` in `_lmrTable` and expose `GetLmrReductionScaled(depth, moveIndex)` (`1024` units = `1` ply).
  - Accumulate all quiet LMR adjustments in `1024`-scaled fixed-point units (including smooth `statScore >> 3` instead of integer `statScore / 8192`) and round `(rScaled + 512) >> 10` at the end.
  - Provides a zero-regression foundation for sub-ply SPSA tuning and fractional LMR modifiers.

## Validation

### Tier 2 Blitz SPRT (`5+0.05`, `64 MB` hash, 1T, 4,000 games vs `v1.3.25`)
- **Score:** `2001.0 / 4000` (`50.02%`, `918W / 916L / 2166D`)
- **Elo:** `+0.17 ± 6.07` logistic Elo / `+0.31 ± 10.77` fastchess nElo (`52.24%` LOS, `LLR: -0.05`)
- **Pentanomial:** `Ptnml(0-2): [39, 481, 955, 489, 36]`
- **PGN:** `tools/fastchess/results/anak_dev_vs_v1.3.25_20261216_200326.pgn`

### Unit Tests
- `dotnet test -c Release`: `437 / 437` passed (`0` failed, `0` skipped).
