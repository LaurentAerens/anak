# Anak Chess Engine — SPSA Tuning Framework

Production-ready, pure-Python **Simultaneous Perturbation Stochastic Approximation (SPSA)** tuning harness for the Anak chess engine (and, via `--engine zanak`, the experimental Zanak engine).

SPSA is the standard gradient-free optimization algorithm used by top chess engines (Stockfish, Berserk, Ethereal) to tune search heuristics, pruning margins, and evaluation parameters against stochastic game noise.

---

## 1. Targeted Search Heuristics

`spsa.py` selects its parameter set with `--batch` (default `core`; see §1.1). The `search` batch contains the 13 classic Anak search/time heuristics below (plus `RfpImprovingMultiplier`, `SingularMargin`, `QsDeltaMargin`, `HistoryPruningThreshold`); the first 9 are:

| Parameter | UCI Option | Default | Range | Description |
| :--- | :--- | :---: | :---: | :--- |
| **LMR Base** | `LmrBase` | `83` (0.83) | `40 .. 160` | Constant term in Late Move Reduction formula: $R = \text{base} + \frac{\ln(d) \cdot \ln(m)}{\text{div}}$ |
| **LMR Division** | `LmrDivision` | `224` (2.24) | `120 .. 400` | Logarithmic divisor scaling LMR reductions for deep/late quiet moves |
| **RFP Margin** | `RfpMargin` | `77` | `30 .. 150` | Reverse Futility Pruning (Static Null Move) multiplier: $\text{margin} = \text{rfp} \cdot \text{depth}$ |
| **NMP Base** | `NmpBase` | `3` | `1 .. 6` | Base reduction for dynamic Null Move Pruning: $R = \text{nmp} + \lfloor d / 6 \rfloor + \dots$ |
| **Aspiration Delta** | `AspirationDelta` | `20` | `10 .. 50` | Initial search aspiration window radius: $[\text{score} - \delta, \text{score} + \delta]$ |
| **Continuation History Reward** | `ConthistReward` | `2611` | `1000 .. 5000` | Threshold above which 1-ply continuation history reduces LMR ($r{-}{-}$) |
| **Continuation History Penalty** | `ConthistPenalty` | `3805` | `1500 .. 7000` | Magnitude below which 1-ply continuation history increases LMR ($r{+}{+}$) |
| **History Threshold** | `HistoryThreshold` | `2130` | `800 .. 4000` | Butterfly history score threshold for LMR adjustments ($\pm H$) |
| **Score-Drop Panic Threshold** | `ScoreDropThreshold` | `45` | `15 .. 120` | Centipawn score-drop threshold triggering soft time limit extension |

> The defaults above are the script's SPSA starting points (`DEFAULT_PARAMETERS` in `spsa.py`), not necessarily the values currently shipped in the engine.

### 1.1 Parameter Batches (`--batch`)

| Batch | Contents |
| :--- | :--- |
| `core` (default) | `LmrBase`, `LmrDivision`, `RfpMargin`, `RfpImprovingMultiplier`, `AspirationDelta`, `HistoryThreshold` |
| `search` | The 13 `DEFAULT_PARAMETERS` listed above |
| `pruning` | Futility D1/D2/D3, `LmpBase`, `LmpMultiplier`, `SeeCaptureMargin`, `SeeQuietMargin` |
| `v1221_search` | 15 search parameters (LMR/RFP/Razor/NMP/aspiration/singular/QS delta/futility/LMP/SEE) |
| `b`, `corr`, `time`, `bcd` | History bonus/malus + correction-history (`b`, `corr`), `Time*` management scales (`time`), or the combined batch B/C/D set (`bcd`) |
| `weakness`, `history_pruning` | Watchdog / Syzygy-depth / QS-check-depth set; `HistoryPruningThreshold` only |
| `all` | `search` + `bcd` + `weakness` |
| `zanak_time`, `zanak_curve`, `zanak_search`, `zanak_pickup`, `zanak_all` | Zanak `TimeParams` clock/survivor scaling, depth-curve modifiers, `ZapParams` search margins, crosspoint pickup weights, or all of them (requires `--engine zanak`) |

Use `--param <Name>` to tune a single named parameter instead of a batch.

---

## 2. Quick Dry-Run Verification

To verify parameter perturbation, gradient calculation, JSON tracking, and C# snippet generation without requiring `fastchess` or a compiled engine:

```bash
python tools/tuning/spsa.py --dry-run --steps 10 --games-per-step 20
```

---

## 3. Launching Live SPSA Tuning on Multi-Core Systems

### Step 1: Ensure Anak Engine is Published

Publish Anak in `Release` configuration:

```bash
dotnet publish src/Anak.Protocol/Anak.Protocol.csproj -c Release -o tools/fastchess/bin/anak
```

### Step 2: Launch the Tuner

#### On an 8-Core System:
```bash
python tools/tuning/spsa.py --steps 50 --games-per-step 30 --concurrency 8 --tc 2+0.02
```

#### On a 16-Core / 32-Thread System:
```bash
python tools/tuning/spsa.py --steps 100 --games-per-step 40 --concurrency 16 --tc 2+0.02
```

#### Ultra-Fast Smoke Tuning (1+0.01 Time Control):
```bash
python tools/tuning/spsa.py --steps 25 --games-per-step 20 --concurrency 12 --tc 1+0.01
```

---

## 4. Resuming an In-Progress Session

If a tuning run is interrupted (or you wish to continue training), simply pass `--resume`:

```bash
python tools/tuning/spsa.py --resume --steps 100 --concurrency 16
```

The harness automatically restores parameter states, step history, and decay counters from `tools/tuning/spsa_progress.json` (`spsa_progress_zanak.json` with `--engine zanak`, or the file given via `--output`). Pass the same `--batch` that created the progress file.

---

## 5. Command-Line Options

| Flag | Default | Description |
| :--- | :---: | :--- |
| `--steps` | `50` | Total SPSA optimization steps / matches |
| `--games-per-step` | `30` | Number of games per step match (15 opening pairs with swapped colors) |
| `--tc` | `2+0.02` | Time control (seconds base + increment) |
| `--concurrency` | `min(16, CPU)` | Parallel games executed by `fastchess` |
| `--hash` | `16` | Hash table size in MB per engine instance |
| `--threads` | `1` | `Threads` UCI option per engine instance |
| `--dry-run` | `False` | Run simulated matches without invoking `fastchess` |
| `--resume` | `False` | Resume previous tuning session from `spsa_progress.json` |
| `--fastchess` | Auto | Custom path to `fastchess` executable |
| `--anak` | Auto | Custom path to `anak` executable (auto-detected in `tools/fastchess/bin/anak/` or `src/Anak.Protocol/bin/Release/net11.0/`) |
| `--engine` | `anak` | Engine to tune: `anak` or `zanak` |
| `--zanak` | Auto | Custom path to `zanak` executable (auto-detected in `src/Zanak/bin/Release/net11.0/` or `tools/fastchess/bin/zanak/`) |
| `--batch` | `core` | Parameter batch (see §1.1) |
| `--param` | None | Tune a single parameter by name |
| `--openings` | Auto | Custom path to openings suite (`.epd`) |
| `--early-stop` | `False` | Stop when parameters stabilise (`--patience` default `40`, `--min-steps` default `80`) |
| `--output` | `spsa_progress.json` | Path to progress tracking JSON file (`spsa_progress_zanak.json` for `--engine zanak`) |

---

## 6. Other Tuning Scripts

| Script | Purpose |
| :--- | :--- |
| `offline_tuner.py` | Game-free sweep of one UCI option (`--param`, `--values`, `--depth`) over a labeled EPD dataset (`--dataset`, default `tools/tuning/quiet-labeled.epd`) using Texel-style MSE |
| `tune_book.py` | Reinforcement-learning PolyGlot book tuner (`stats`, `inspect`, `tune`, `prune` subcommands; default book `book.bin`, `--duckdb` ingests the weakness-finder database) |
| `tune_routing.py` | **Legacy:** tuned the removed 6-expert MoE routing options (`ExpertRouteOrder`, `Expert*`); those UCI options no longer exist in the Shared-FT Dual-Head NNUE (arch `0x0005`) engine |

The `spsa_*.json` files in this directory are progress logs from past runs.

---

## 7. Applying Tuned Parameters to Anak

At the end of each step and upon completion, `spsa.py` prints ready-to-copy C# code snippets (for Zanak: `src/Zanak/Search/ZapParams.cs` and `src/Zanak/Time/TimeParams.cs`) and saves progress into the JSON file. Example for Anak:

```csharp
// In src/Anak.Search/Minimax/Pruning/SearchHeuristics.cs:
public const int TunedLmrBase = 80;             // default: 75  (0.80)
public const int TunedLmrDivision = 235;        // default: 225 (2.35)
public const int TunedRfpMargin = 72;           // default: 75
public const int TunedNmpBase = 3;              // default: 3
public const int TunedAspirationDelta = 28;      // default: 25

// In SearchHeuristics.cs static constructor:
double reduction = 0.80 + (Math.Log(depth) * Math.Log(moves) / 2.35);

// In SearchHeuristics.GetNmpReduction:
int baseR = 3 + (depth / 6);

// In AlphaBetaEngine.cs (Reverse Futility Pruning):
int rfpMargin = 72 * depth;

// In AlphaBetaEngine.cs (Aspiration Windows):
int delta = 28;
```
