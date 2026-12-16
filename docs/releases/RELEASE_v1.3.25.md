# Anak `v1.3.25` — Lazy SMP Thread Diversity (+0.87 Elo / +1.60 nElo @ 4T)

**Release Date:** 2026-12-16  
**Estimated Elo:** **3572 ± 6 (1T/4T)** (`+0.87 ± 8.29` logistic Elo / `+1.60 ± 15.23` fastchess nElo vs `v1.3.24` at 4 threads, `58.13%` LOS)

## Summary of Changes

### Lazy SMP Thread Diversity (`AlphaBetaEngine.cs`)
- **Problem:** Helper threads (`Id > 0`) previously only varied `startDepth`, `(currentDepth + Id) & 3 == 0` depth skipping, and `AspirationDelta`, causing them to search largely identical subtrees.
- **Solution:** Added deterministic per-helper-thread search diversity in `SearchWorker`:
  - `_rfpMarginOffset`: `±8` cp per depth (`(id & 1) == 1 ? 8 : -8`) for helper threads (`0` for `Id == 0`).
  - `_lmrOffset`: `±1` ply LMR offset (`id % 3 == 1 ? 1 : (id % 3 == 2 ? -1 : 0)`) applied when `r >= 2` (`0` for `Id == 0`).

## Validation

### Tier 1 Sanity (`3+0.03`, `64 MB` hash, 4T, 250 games vs `v1.3.24`)
- **Score:** `125.0 / 250` (`50.00%`, `56W / 56L / 138D`)
- **Elo:** `0.00 ± 26.18` logistic Elo (`50.00%` LOS)

### Tier 2 Blitz SPRT (`5+0.05`, `64 MB` hash, 4T, 2,000 games vs `v1.3.24`)
- **Score:** `1002.5 / 2000` (`50.12%`, `444W / 439L / 1117D`)
- **Elo:** `+0.87 ± 8.29` logistic Elo / `+1.60 ± 15.23` fastchess nElo (`58.13%` LOS, `LLR: +0.02`)
- **Pentanomial:** `Ptnml(0-2): [11, 244, 491, 237, 17]`
- **PGN:** `tools/fastchess/results/anak_dev_vs_v1.3.24_20261216_012457.pgn`

### Unit Tests
- `dotnet test -c Release`: `437 / 437` passed (`0` failed, `0` skipped).
