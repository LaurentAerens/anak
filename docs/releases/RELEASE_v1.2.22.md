# Anak v1.2.22 Release Notes

**Release Date:** 2026-12-01  
**Category:** Search / SPSA Parameter Retune & UCI `RazorMargin` Exposure (Patch Release)  
**Estimated Rating:** **3331 ± 5 Elo** (1T)

---

## Summary

`v1.2.22` exposes `RazorMargin` as a tunable UCI SpinOption (default `301`, range `100–600`) and applies a full 15-parameter SPSA search retune (`v1221_search`, 137 iterations / `8,768` tuning games) calibrated to the converged `v1.2.21` NNUE and all `v1.2.9–v1.2.16` search additions (Shallow Razoring, `ttCapture` LMR, Singular Negative Extensions, Check Extension Ply Cap, `depth >= 3` IIR, `depth <= 4` LMP, and TT `UpperBound` `Move.Null`).

In 8,000 games at `1+0.01`, `v1.2.22` gained **`+3.30 ± 5.62` logistic Elo** (**`+4.47 ± 7.61` fastchess nElo**, **`87.53%` LOS**) over `v1.2.21`.

### Key Changes

1. **Exposed `RazorMargin` UCI Option (`AlphaBetaEngine.cs`, `SearchHeuristics.cs`, `UciOption.cs`, `UciEngineAdapter.cs`)**
   - Wired `RazorMargin` into UCI options (`100–600`) and synced all search `SpinOption` defaults directly to `SearchHeuristics.Tuned*`.
2. **SPSA 15-Parameter Search Retune (`SearchHeuristics.cs`, `tools/tuning/spsa.py`)**
   - Added `--batch v1221_search` to `tools/tuning/spsa.py` and converged via early stopping at step 137 / 200 (`8,768` games).
   - Tuned parameter updates (`v1.2.21` → `v1.2.22`):
     - `LmrBase`: `83 → 81`, `LmrDivision`: `228 → 226`
     - `RfpMargin`: `74 → 75`, `RfpImprovingMultiplier`: `111 → 109`
     - `RazorMargin`: `300 → 301`, `NmpBase`: `3 → 4`, `AspirationDelta`: `19 → 18`
     - `SingularMargin`: `6 → 6`, `QsDeltaMargin`: `188 → 190`
     - `FutilityMarginD1D2`: `150 → 149`, `FutilityMarginD3`: `124 → 125`
     - `LmpBase`: `4 → 4`, `LmpMultiplier`: `2 → 3`
     - `SeeCaptureMargin`: `61 → 63`, `SeeQuietMargin`: `34 → 35`

---

## Validation

- **Unit Tests:** `dotnet test -c Release` — **420 / 420 passed** (0 failed, 0 skipped; `baseline_snapshots_64.json` regenerated for `v1.2.22`).
- **8,000-Game Self-Play (`v1.2.22` vs `v1.2.21` at `1+0.01`):** `4038.0 / 8000` (`50.48%`, `2490W / 2414L / 3096D`), **`+3.30 ± 5.62` logistic Elo** (**`+4.47 ± 7.61` fastchess nElo**, **`87.53%` LOS**, `LLR: +0.59`, `Ptnml(0-2): [288, 943, 1507, 929, 333]`, `0` timeouts).
