# Anak `v1.3.24` — Winning-Position Checking-Move LMR Reduction (+2.08 Elo / +4.78 nElo)

**Release Date:** 2026-12-15  
**Estimated Elo:** **3571 ± 6 (1T)** (`+2.08 ± 4.70` logistic Elo / `+4.78 ± 10.77` fastchess nElo vs `v1.3.23`, `80.77%` LOS)

## Summary of Changes

### Winning-Position Checking-Move LMR Reduction (`AlphaBetaEngine.cs`)
- **Problem:** When Anak already holds a decisive advantage (`eval >= +400 cp`), late checking moves were still reduced by full LMR, occasionally missing forced mating sequences or delaying conversion.
- **Solution:** In `AlphaBeta<TNode>` quiet LMR, when `eval >= 400` and `GivesCheckCached(in board, move, ref givesCheckState)` is true, reduce `r` by `2` plies (`r -= 2`, clamped `[0, depth - 2]`).

## Validation

### Tier 1 Sanity (`3+0.03`, `64 MB` hash, 1T, 250 games vs `v1.3.23`)
- **Score:** `135.5 / 250` (`54.20%`, `64W / 43L / 143D`)
- **Elo:** `+29.25 ± 20.46` logistic Elo / `+61.96 ± 43.07` nElo (`99.76%` LOS)

### Tier 2 Blitz SPRT (`5+0.05`, `64 MB` hash, 1T, 4,000 games vs `v1.3.23`)
- **Score:** `2012.0 / 4000` (`50.30%`, `880W / 856L / 2264D`)
- **Elo:** `+2.08 ± 4.70` logistic Elo / `+4.78 ± 10.77` fastchess nElo (`80.77%` LOS, `LLR: +0.25`)
- **Pentanomial:** `Ptnml(0-2): [20, 293, 1346, 325, 16]`
- **PGN:** `tools/fastchess/results/anak_dev_vs_v1.3.23_20261215_221231.pgn`

### Unit Tests
- `dotnet test -c Release`: `437 / 437` passed (`0` failed, `0` skipped).
