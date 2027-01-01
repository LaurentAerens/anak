# Anak

[![CI](https://github.com/LaurentAerens/anak/actions/workflows/ci.yml/badge.svg)](https://github.com/LaurentAerens/anak/actions/workflows/ci.yml)
[![Release](https://github.com/LaurentAerens/anak/actions/workflows/release.yml/badge.svg)](https://github.com/LaurentAerens/anak/actions/workflows/release.yml)
[![License: GPL v3](https://img.shields.io/badge/License-GPLv3-blue.svg)](LICENSE)
[![.NET](https://img.shields.io/badge/.NET-11.0-512BD4.svg)](https://dotnet.microsoft.com/)
[![v2.0.0 CCRL Anchor](https://img.shields.io/badge/v2.0.0%20CCRL%20Anchor-3515%20%C2%B1%2019-brightgreen.svg)](docs/BENCHMARKS.md)

**Anak** is a UCI chess engine written by **Laurent Aerens** (Belgium) for `.NET 11` (`net11.0`) and compiled with NativeAOT. It combines SIMD intrinsics, zero-GC search loops, Magic Bitboards, an **Alpha-Beta (Negamax / PVS)** search with Lazy SMP, pure managed **Syzygy tablebases**, a **PolyGlot opening book reader**, a **Shared-FT Dual-Head NNUE** evaluator, and compact **neural helpers** for time management and pruning (`TimeNet`, `StopNet`, `PruneNet`).

```mermaid
flowchart LR
    UCI["UCI go (clock / position)"] --> TimeNet["TimeNet (ATMN v3)<br/>Once per move<br/>38 features · 61.7 KB"]
    TimeNet -->|"soft/hard budget<br/>& target depth"| ID["Iterative Deepening<br/>(Lazy SMP)"]

    ID --> AB["Alpha-Beta PVS<br/>(Negamax)"]
    AB -->|"high-depth non-PV"| PruneNet["PruneNet (APRN v1)<br/>26 → 24 → 16 → 2<br/>4.5 KB"]
    PruneNet -->|"fail-high / fail-low veto"| AB

    AB -->|"leaf / QSearch"| FT["Shared Feature Transformer<br/>(16×768) → 1024×2"]
    FT --> Skip["Skip Head<br/>1024 → 1"]
    Skip -->|"|score| >= MlpThreshold"| Eval["Static Eval"]
    Skip -->|"close / critical"| MLP["Residual MLP Head<br/>1024 → 16 → 32 → 1"]
    MLP --> Eval

    ID -->|"after each depth ≥ 4"| StopNet["StopNet (ASPN v2)<br/>18 → 64 → 32 → 2<br/>13.2 KB"]
    StopNet -->|"early stop, doomed cutoff<br/>& aspiration scaling"| ID
```

---

## Key Features

- **Alpha-Beta (Negamax / PVS) Search**: Fail-soft Negamax with Iterative Deepening, Aspiration Windows, Reverse Futility Pruning (RFP), Null Move Pruning (NMP), ProbCut, Razoring, Internal Iterative Reductions (IIR), Singular/Check Extensions, fractional Late Move Reductions (LMR), staged `MovePicker` with SEE, Continuation & Correction History, Cuckoo upcoming repetition detection, compact 20-byte `TTEntry` (3 entries per 64-byte cluster), and lock-free Lazy SMP.
- **Shared-FT Dual-Head NNUE (`anak.nnue`, arch `0x0005`)**: `(16 king buckets × 768 mirrored) -> 1024×2` feature transformer with pairwise multiplication, Finny Table accumulator cache, and 8 material-phase output buckets. Each bucket has two co-calibrated heads: a fast `Skip (1024 -> 1)` head for lopsided/QSearch positions (`|skipCp| >= MlpThreshold`, default `350`) and a residual `MLP (1024 -> 16 -> 32 -> 1)` head for close/critical positions. AVX2 / AVX-512 SIMD inference, ~24.1 MB (L3-resident).
- **Neural Time Management & Pruning**: Three compact, zero-allocation SIMD MLPs embedded in `Anak.Search`:
  - **`TimeNet` (`timenet.bin`, `ATMN` v3)**: Root-level MLP run once before depth 1 to size soft/hard time budgets and expected target depth from clock, board, movegen, and rolling search history features.
  - **`StopNet` (`stopnet.bin`, `ASPN` v2)**: Per-iteration MLP run after each completed depth (`depth >= 4`) on live search telemetry. Predicts `P(best_move_changes_deeper)` and `log(next_iter_ms / iter_ms)` to skip doomed iterations, stop early when deeper search has low value of information, and adapt next-ply aspiration windows.
  - **`PruneNet` (`prunenet.bin`, `APRN` v1)**: Depth-gated non-PV pruning MLP that predicts fail-high / fail-low logits for RFP-style horizon pruning vetoes.
- **Zero-GC Allocation Discipline**: Move generation and search run with zero heap allocations using C# `InlineArray`, compact structs, and pre-allocated arenas.
- **Pure Managed Syzygy Tablebases**: 3-to-6 piece WDL and DTZ probing in 100% managed C# with zero native dependencies. Ships with complete 3- and 4-piece tables.
- **PolyGlot Opening Book**: Built-in `.bin` reader supporting `WeightedRandom`, `BestMove`, and `UniformRandom` selection modes. Ships with `book.bin` (based on `Performance.bin`).

### Neural Networks Overview

| Network | File | Format | Architecture / Features | Size | When It Runs | Purpose |
|---|---|---|---|---|---|---|
| **Dual-Head NNUE** | `networks/anak.nnue` | `0x0005` | `(16×768) -> 1024×2 -> Skip / MLP` | ~24.1 MB | Leaf / QSearch / Eval | Position evaluation (fast Skip + residual MLP heads) |
| **TimeNet** | `networks/timenet.bin` | `ATMN` v3 | 38 features, SCReLU + LinearSkip | 61.7 KB | Once per move (at `Init`) | Soft/hard time budget & expected target depth |
| **StopNet** | `networks/stopnet.bin` | `ASPN` v2 | `18 -> 64 -> 32 -> 2` (SCReLU) | 13.2 KB | Per completed depth (`>= 4`) | Doomed-iteration cutoff, early stop & aspiration scaling |
| **PruneNet** | `networks/prunenet.bin` | `APRN` v1 | `26 -> 24 -> 16 -> 2` (SCReLU + LinearSkip) | 4.5 KB | High-depth non-PV nodes | Fail-high / fail-low logits for pruning vetoes |

<details>
<summary><strong>Solution Layout</strong></summary>

| Project | Role |
|---|---|
| `src/Anak.Core` | Bitboards, Magic MoveGen, SEE, Zobrist hashing, Cuckoo repetition, Pawn topology |
| `src/Anak.Data` | Shared-FT Dual-Head NNUE evaluator, Finny tables, Syzygy EGTB, PolyGlot book, binpack I/O |
| `src/Anak.Search` | Alpha-Beta PVS engine, Lazy SMP, 20-byte `TTEntry`, `TimeNet` / `StopNet` / `PruneNet` |
| `src/Anak.Protocol` | UCI loop, `bench`, `analyze`, `perft`, `datagen` CLI |
| `src/Zanak` | Standalone experimental ZAP search engine |

</details>

---

## Downloads & CPU Architecture Selection

Precompiled native single-file binaries are available on the [Releases](https://github.com/LaurentAerens/anak/releases) page for Windows, Linux, and macOS:

| Binary Asset | Architecture Target | Recommended Hardware |
|---|---|---|
| **`anak-*-x64-avx512.*`** | `x86-64-v4` (AVX-512) | **Maximum Speed**: AMD Ryzen 7000/8000/9000 (Zen 4, Zen 5), Intel 11th Gen Core, Intel Xeon Scalable. |
| **`anak-*-x64-avx2.*`** | `x86-64-v3` (AVX2 + BMI2) | **Recommended for Most PCs**: AMD Ryzen 1000–5000, Intel Core 4th–14th Gen. |
| **`anak-*-x64-generic.*`** | `x86-64-v2` (SSE4.2 + POPCNT) | **Universal Fallback**: Older PCs, budget laptops, VMs without AVX2 passthrough. |
| **`anak-macos-arm64.*`** | ARM64 (NEON) | **Apple Silicon Macs**: M1, M2, M3, M4 (Air, Pro, Max, Ultra). |
| **`anak-linux-arm64.*`** | ARM64 (NEON) | **ARM Linux**: Raspberry Pi 4/5, AWS Graviton, Ampere Altra servers. |

> [!TIP]
> If unsure, **`avx2`** works on almost all modern PCs manufactured after 2013.

---

## UCI Protocol & GUI Integration

Anak implements the Universal Chess Interface (UCI) protocol and works with any compatible chess GUI ([Arena](http://www.playwitharena.de/), [Cutechess](https://cutechess.com/), [Banksia](https://banksiagui.com/), [Nibbler](https://github.com/rooklift/nibbler), [En Croissant](https://encroissant.org/), [ChessBase](https://chessbase.com/)).

### Key UCI Options

| Option | Type | Default | Description |
|---|---|---|---|
| `Hash` | spin | `64` | Transposition Table size in MB (`1` to `4,194,304`). |
| `Threads` | spin | `1` | Number of concurrent search worker threads (`1` to `1,024`). |
| `Move Overhead` | spin | `TimeManager.SafetyLagMs` | Safety buffer in ms subtracted from remaining clock (`0` to `5,000`). |
| `UseNnue` | check | `true` | Enables Shared-FT Dual-Head NNUE evaluation. |
| `NnuePath` | string | `"./networks"` | Directory containing NNUE network files. |
| `MlpThreshold` | spin | `350` | Skip-head centipawn threshold above which the residual MLP head is bypassed (`0` to `5,000`). |
| `TimeNetFile` | string | `""` | Path to a custom `TimeNet` (`ATMN`) binary; empty loads the embedded `timenet.bin`. |
| `TimeNetFastPathMs` | spin | `0` | Bypass `TimeNet` when initial effective clock is below this threshold in ms (`0` = always enabled outside `< 500ms` scrambles). |
| `OwnBook` | check | `true` | Enables PolyGlot opening book probing. |
| `BookFile` | string | `"book.bin"` | Path to PolyGlot `.bin` opening book file. |
| `BookMode` | combo | `WeightedRandom` | Opening book selection mode: `WeightedRandom`, `BestMove`, `UniformRandom`. |
| `SyzygyPath` | string | `""` | Directory containing Syzygy `.rtbw` and `.rtbz` files (auto-detects `./syzygy`). |
| `SyzygyProbeDepth` | spin | `1` | Minimum search depth to probe Syzygy tablebases (`1` to `100`). |

*Note: Internal search heuristic margins (LMR, RFP, NMP, History, Correction History, Futility, LMP, SEE, Razoring, ProbCut, IIR) as well as `TimeNet*`, `StopNet*`, and `PruneNet*` parameters are also exposed as UCI options for tuning with the [SPSA tuner](tools/tuning/README.md).*

---

## Building, Testing & CLI

### Prerequisites
- [.NET 11 SDK](https://dotnet.microsoft.com/download) (or higher)

### Build & Publish
```bash
# Build the solution in Release mode
dotnet build Anak.sln -c Release

# Publish NativeAOT standalone binary using an architecture-specific profile:
dotnet publish src/Anak.Protocol -p:PublishProfile=win-x64-avx2
dotnet publish src/Anak.Protocol -p:PublishProfile=linux-x64-avx2
dotnet publish src/Anak.Protocol -p:PublishProfile=osx-arm64
```

### Run Tests
```bash
dotnet test -c Release
```

### CLI Utilities
```bash
# Print engine version
dotnet run --project src/Anak.Protocol -c Release -- --version

# Standardized benchmark (default: depth 10, 1 thread, 64 MB hash)
dotnet run --project src/Anak.Protocol -c Release -- bench [depth] [threads] [hash_mb]

# Analyze a FEN or PGN game file
dotnet run --project src/Anak.Protocol -c Release -- analyze --fen "r1bqkb1r/pppp1ppp/2n5/4p3/2B1n3/5N2/PPPP1PPP/RNBQK2R w KQkq - 0 5" --depth 14
dotnet run --project src/Anak.Protocol -c Release -- analyze --pgn game.pgn --depth 12

# Perft move-generation verification
dotnet run --project src/Anak.Protocol -c Release -- --perft 5

# Self-play training data generation
dotnet run --project src/Anak.Protocol -c Release -- datagen --games 1000 --threads 8 --depth 8 --output ./data
```

---

## Experimental Sub-Project: Zanak

**Zanak** ([`src/Zanak/README.md`](src/Zanak/README.md)) is an experimental side-project built around **ZAP (Zero-branching Accelerated Probe)** — combining zero-branching greedy probes with **PVS-style null-window refutation** and **PNS-style priority expansion**.

- Runs as a standalone UCI engine: `dotnet run --project src/Zanak -c Release`.
- Published as pre-releases on the [Releases page](https://github.com/LaurentAerens/anak/releases) tagged `zanak-v*`.
- Paired with the [Search Movie tool](tools/search_movie/README.md) for side-by-side Anak vs. Zanak visualizations.

---

## Bundled Assets

1. **PolyGlot Master Opening Book (`book.bin`)**: Compiled and curated by **Marc Lacrosse** (based on `Performance.bin`), containing 92,954 master opening positions. Auto-detected in the working directory or binary root.
2. **Syzygy Endgame Tablebases (`syzygy/`)**: Complete **3-piece and 4-piece** WDL and DTZ endgame suite (70 files, 4.14 MB total) created by **Ronald de Man**. 5- and 6-piece tables can be downloaded separately and configured via `SyzygyPath`.

See [CREDITS.md](CREDITS.md) for full attribution and licenses.

---

## Documentation & Tooling

- **[Documentation Index](docs/README.md)**: Policies, release history, engineering trackers, and idea archives.
- **[Elo Benchmarks & Rating Progression](docs/BENCHMARKS.md)**: Full rating history (`v0.0.1` → latest) and CCRL-anchored gauntlet results.
- **[Benchmarking Policy](docs/BENCHMARKING_POLICY.md)**: 3-Tier Testing Pyramid and SPRT / fixed-node validation protocol.
- **[Developer Tooling Overview](tools/README.md)**: Index of all tools under `tools/`:
  - [`fastchess`](tools/fastchess/README.md) — Automated Elo & SPRT runner (`run_elo_bench.py`)
  - [`tuning`](tools/tuning/README.md) — SPSA search & time-management tuner (`spsa.py`)
  - [`anak_weakness_finder`](tools/anak_weakness_finder/README.md) — DuckDB match failure analytics & Stockfish oracle auditor
  - [`Anak.UI`](tools/Anak.UI/README.md) — Interactive desktop board visualizer with live telemetry
  - [`version_bench`](tools/version_bench/README.md) & [`search_movie`](tools/search_movie/README.md) — Cross-version benchmarks and visualizations
- **[NNUE Training Pipeline](training/README.md)**: PyTorch training pipeline (>1M pos/sec), `.binpack` loading, and export scripts.

---

## Author & License

<img align="right" width="140" src="assets/logo.jpg" alt="Anak Chess Engine Logo" />

- **Author**: **Laurent Aerens** (Belgium) — [@laerens](https://github.com/laerens)
- **License**: **[GNU General Public License v3.0](LICENSE)** (GPLv3)
- **Credits & Acknowledgments**: See [CREDITS.md](CREDITS.md)
