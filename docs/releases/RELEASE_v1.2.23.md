# Anak v1.2.23 Release Notes

**Release Date:** 2026-12-02  
**Category:** Time Management / Multi-TC SPSA Retune (Patch Release)  
**Estimated Rating:** **3334 ± 5 Elo** (1T)

---

## Summary

`v1.2.23` applies a **multi-TC SPSA time management retune** across four time controls (`1+0.01`, `3+0.03`, `6+0.06`, and sudden-death `3+0.0`; 200 iterations / `9,600` tuning games) calibrated to the `v1.2.22` search and converged NNUE.

In 8,000 games at `1+0.01`, `v1.2.23` gained **`+3.30 ± 5.20` logistic Elo** (**`+4.83 ± 7.61` fastchess nElo**, **`89.34%` LOS**, `PairsRatio: 1.08`, `0` timeouts vs `1` for `v1.2.22`) over `v1.2.22`.

### Key Changes

1. **Multi-TC SPSA Dynamic Time Management Retune (`TimeManager.cs`, `UciOption.cs`, `AlphaBetaTests.cs`)**
   - Cycled SPSA (`--batch time`, 9 parameters) across `1+0.01`, `3+0.03`, `6+0.06`, and `3+0.0` to prevent hyper-bullet overfitting and decouple base-clock division (`TimeMovesToGo`) from increment usage (`TimeIncFactor`).
   - Tuned parameter updates (`v1.2.22` → `v1.2.23`):
     - `TimeMovesToGo`: `38 → 36`
     - `TimeIncFactor`: `73 → 78`
     - `TimeHardMultiplier`: `181 → 183`
     - `TimeSoftHardRatio`: `60 → 60`
     - `TimeFlipScale`: `150 → 149`
     - `TimeStableScale`: `75 → 76`
     - `TimeScoreDropScale`: `131 → 134`
     - `TimeFailLowScale`: `140 → 142`
     - `ScoreDropThreshold`: `45 → 45`

---

## Validation

- **Unit Tests:** `dotnet test -c Release` — **420 / 420 passed** (0 failed, 0 skipped; 100% fixed-depth search equivalence with `v1.2.22`).
- **8,000-Game Self-Play (`v1.2.23` vs `v1.2.22` at `1+0.01`):** `4038.0 / 8000` (`50.48%`, `2430W / 2354L / 3216D`), **`+3.30 ± 5.20` logistic Elo** (**`+4.83 ± 7.61` fastchess nElo**, **`89.34%` LOS**, `LLR: +0.66`, `Ptnml(0-2): [253, 829, 1746, 933, 239]`, `0` timeouts).
