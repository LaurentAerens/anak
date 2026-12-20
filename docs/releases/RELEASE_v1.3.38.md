# Anak v1.3.38 — Multi-TC Time Management SPSA Retune (+2.43 Elo / +4.82 nElo)

**Release Date:** 2026-12-20  
**Category:** Time Management Patch Release  
**Estimated Rating:** **3635 ± 8 Elo** (`+2.43 ± 5.43` logistic Elo / `+4.82 ± 10.77` fastchess nElo vs `v1.3.37` in 4,000 games at `5+0.05`, **`81.00%` LOS**)

## What Changed
- **Multi-TC Time Management SPSA Retune (`src/Anak.Search/Time/TimeManager.cs`, `src/Anak.Protocol/Uci/UciOption.cs`):**
  - Tuned via 80 steps × 32 games/step (`2,560` games at alternating `3+0.03,6+0.06`, `tools/tuning/spsa_time_v1337.json`):
    - `TimeMovesToGo`: `36` → **`30`**
    - `TimeIncFactor`: `78` → **`81`**
    - `TimeHardMultiplier`: `183` → **`180`**
    - `TimeSoftHardRatio`: `60` → **`57`**
    - `TimeFlipScale`: `149` → **`154`**
    - `TimeStableScale`: `76` → **`72`**
    - `TimeScoreDropScale`: `134` → **`139`**
    - `TimeFailLowScale`: `142` → **`138`**
    - `ScoreDropThreshold`: `45` → **`41`**

## Validation (`Anak-Dev` vs `Anak v1.3.37`)
- **Tier 2 Blitz Validation (`5+0.05`, 64 MB hash, 1T, `openings.epd`, 4,000 games):**
  - **Score:** `2014.0 / 4000` (`50.35%`, `931W / 903L / 2166D`)
  - **Pentanomial Pairs:** `Ptnml(0-2): [29, 377, 1162, 401, 31]` (`LLR: +0.25`, `PairsRatio: 1.06`)
  - **Elo:** `+2.43 ± 5.43` logistic Elo (`+4.82 ± 10.77` fastchess nElo, **`81.00%` LOS**)
  - **PGN:** [`anak_dev_vs_v1.3.37_20261220_072434.pgn`](../../tools/fastchess/results/anak_dev_vs_v1.3.37_20261220_072434.pgn)
- **Unit Tests:** `dotnet test -c Release` — **438 / 438 passed** (`0` failed, `0` skipped).
