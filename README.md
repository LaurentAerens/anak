# Anak

[![CI](https://github.com/LaurentAerens/anak/actions/workflows/ci.yml/badge.svg)](https://github.com/LaurentAerens/anak/actions/workflows/ci.yml)
[![Release](https://github.com/LaurentAerens/anak/actions/workflows/release.yml/badge.svg)](https://github.com/LaurentAerens/anak/actions/workflows/release.yml)
[![License: GPL v3](https://img.shields.io/badge/License-GPLv3-blue.svg)](LICENSE)
[![.NET](https://img.shields.io/badge/.NET-11.0-512BD4.svg)](https://dotnet.microsoft.com/)
[![Elo Rating](https://img.shields.io/badge/CCRL%20Anchored%20Elo-3515%20%C2%B1%2019-brightgreen.svg)](docs/BENCHMARKS.md)

**Anak** is a high-performance UCI chess engine authored by **Laurent Aerens** (Belgium), architected for `.NET 11` (`net11.0`) and compiled with NativeAOT. It combines hardware SIMD intrinsics, zero-GC allocation discipline, Magic Bitboards, an **Alpha-Beta (Negamax / PVS)** search engine with Lazy SMP, pure managed **Syzygy endgame tablebase probing**, a **PolyGlot opening book reader**, and a **Shared-FT Dual-Head NNUE** evaluation pipeline.

---

## Architecture & Features

```mermaid
flowchart TD
    Protocol["Anak.Protocol<br/><i>UCI Loop · Bench · Analysis CLI</i>"]
    Search["Anak.Search<br/><i>Alpha-Beta PVS · Lazy SMP · 20-byte TTEntry</i>"]
    Data["Anak.Data<br/><i>Shared-FT Dual-Head NNUE · Syzygy EGTB · PolyGlot Book</i>"]
    Core["Anak.Core<br/><i>Bitboards · Magic MoveGen · SEE · Zobrist · Pawn Topology</i>"]

    Protocol --> Search
    Search --> Data
    Search --> Core
    Data --> Core
```

- **Alpha-Beta (Negamax / PVS) Search**: Fail-soft Negamax with Iterative Deepening, Aspiration Windows, Reverse Futility Pruning (RFP), Null Move Pruning (NMP), Singular/Check Extensions, Late Move Reductions (LMR), staged MovePicker with SEE, Continuation History, compact 20-byte `TTEntry` (3 entries per cluster), and lock-free Lazy SMP.
- **Shared-FT Dual-Head NNUE (`anak.nnue`, arch `0x0005`)**: `(16 king buckets × 768 mirrored) -> 1024×2` feature transformer with pairwise multiplication and 8 material-phase output buckets. Each bucket has two co-calibrated heads: a fast `Skip (1024 -> 1)` head for lopsided/QSearch positions (`|skipCp| >= 350`) and a residual `MLP (1024 -> 16 -> 32 -> 1)` head for close/critical positions. About 24 MB (L3-resident), trained on 1B positions, with AVX2 / AVX-512 SIMD inference. Replaced the earlier 6-expert MoE (`Open`/`Closed`/`Endgame`/`Queenless`/`Imbalance`/`Attack`) in v1.2.0.
- **Zero-GC Allocation Discipline**: Move generation and search loops run with zero heap allocations, leveraging C# `InlineArray`, compact 16-bit structs, and pre-allocated arenas.
- **Pure Managed Syzygy Tablebases**: Probing of 3-to-6 piece Syzygy WDL and DTZ tablebases implemented in 100% pure managed C# without native C/C++ dependencies. Shipped with complete 3-piece and 4-piece tables.
- **PolyGlot Opening Book Support**: Built-in `.bin` opening book reader with weighted-random, best-move, and uniform-random selection modes. Shipped with `book.bin` (based on `Performance.bin`).

---

## Downloads & CPU Architecture Selection Guide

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

Anak communicates using the standard Universal Chess Interface (UCI) protocol and works with any chess GUI (e.g., [Arena](http://www.playwitharena.de/), [Cutechess](https://cutechess.com/), [Banksia](https://banksiagui.com/), [Nibbler](https://github.com/rooklift/nibbler), [En Croissant](https://encroissant.org/), [ChessBase](https://chessbase.com/)).

### Key UCI Options

| Option | Type | Default | Description |
|---|---|---|---|
| `Hash` | spin | `64` | Transposition Table size in megabytes (1 to 65,536 MB). |
| `Threads` | spin | `1` | Number of concurrent search worker threads (1 to 128). |
| `UseNnue` | check | `true` | Enables Shared-FT Dual-Head NNUE neural network evaluation. |
| `NnuePath` | string | `"./networks"` | Directory containing NNUE network files. |
| `OwnBook` | check | `true` | Enables PolyGlot opening book probing. |
| `BookFile` | string | `"book.bin"` | Path to PolyGlot `.bin` opening book file. |
| `BookMode` | combo | `WeightedRandom` | Opening book move picker: `WeightedRandom`, `BestMove`, `UniformRandom`. |
| `SyzygyPath` | string | `""` | Directory containing Syzygy `.rtbw` and `.rtbz` files (defaults to `./syzygy`). |
| `SyzygyProbeDepth` | spin | `1` | Minimum search depth to probe Syzygy tablebases (1 to 100). |

*Note: Internal search heuristic thresholds (LMR, RFP, NMP, History margins) are also configurable via UCI and can be tuned using the built-in [SPSA tuner](tools/tuning/README.md).*

---

## Building & Running

### Prerequisites
- [.NET 11 SDK](https://dotnet.microsoft.com/download) (or higher)

### Build Solution
```bash
# Build the entire solution in Release mode
dotnet build Anak.sln -c Release

# Publish NativeAOT standalone binary using architecture-specific profile:
dotnet publish src/Anak.Protocol -p:PublishProfile=win-x64-avx2      # Windows AVX2
dotnet publish src/Anak.Protocol -p:PublishProfile=linux-x64-avx2    # Linux AVX2
dotnet publish src/Anak.Protocol -p:PublishProfile=osx-arm64         # macOS ARM64
```

### Run Tests
```bash
# Execute unit, perft, and search regression tests
dotnet test -c Release
```

### CLI Utilities & Benchmarks
```bash
# Run standardized engine benchmark (depth 10, 1 thread, 64 MB hash)
dotnet run --project src/Anak.Protocol -c Release -- bench

# Custom benchmark parameters: bench [depth] [threads] [hash_mb]
dotnet run --project src/Anak.Protocol -c Release -- bench 12 4 128

# Analyze a position (FEN) or PGN game file
dotnet run --project src/Anak.Protocol -c Release -- analyze --fen "r1bqkb1r/pppp1ppp/2n5/4p3/2B1n3/5N2/PPPP1PPP/RNBQK2R w KQkq - 0 5" --depth 14
dotnet run --project src/Anak.Protocol -c Release -- analyze --pgn game.pgn --depth 12

# Run Perft move generation verification
dotnet run --project src/Anak.Protocol -c Release -- --perft 5
```

---

## Experimental Sub-Project: Zanak

**Zanak** ([`src/Zanak/README.md`](src/Zanak/README.md)) is a fun experimental side-project in this repository built around **ZAP (Zero-branching Accelerated Probe)**—combining zero-branching greedy probes with **Principal Variation Search (PVS) / null-window-style refutation** and **Proof-Number Search (PNS)-style priority expansion**.

- Runs as a standalone UCI engine (`dotnet run --project src/Zanak -c Release`) and is published as pre-releases on the [Releases page](https://github.com/LaurentAerens/anak/releases) tagged with `zanak-v*`.
- Includes the [Search Movie tool](tools/search_movie/README.md) for side-by-side Anak vs. Zanak search visualizations.

---

## Bundled Assets

Anak ships ready-to-play with tournament-grade assets out-of-the-box:

1. **PolyGlot Master Opening Book (`book.bin`)**: Compiled and curated by **Marc Lacrosse** (based on `Performance.bin`), containing 92,954 master opening positions. Auto-detected in the working directory or binary root.
2. **Syzygy Endgame Tablebases (`syzygy/`)**: Complete **3-piece and 4-piece** WDL and DTZ endgame suite (70 files, 4.14 MB total) created by **Ronald de Man**. Covers all basic endgame distributions. 5- and 6-piece tables can be downloaded and referenced via `SyzygyPath`.

For full attribution and licenses, see [CREDITS.md](CREDITS.md).

---

## Developer Tooling & Documentation

- **[Elo Benchmarks & Rating Progression](docs/BENCHMARKS.md)**: Full rating history, SPRT regression benchmarks, and automated match runner instructions (`run_elo_bench.bat`).
- **[NNUE Training Pipeline](training/README.md)**: High-speed PyTorch pipeline (>1,000,000 pos/sec), zero-copy `.binpack` memory mapping, and auto-export tools.
- **[SPSA Search Tuner](tools/tuning/README.md)**: Automated Simultaneous Perturbation Stochastic Approximation tool for search margins and heuristic tuning.
- **[Developer UI & Visualizer](tools/Anak.UI/README.md)**: Interactive desktop board visualizer with real-time search telemetry and self-play inspection (`dotnet run --project tools/Anak.UI -c Release`).

---

## Author & License

<img align="right" width="140" src="assets/logo.jpg" alt="Anak Chess Engine Logo" />

- **Author**: **Laurent Aerens** (Belgium) — [@laerens](https://github.com/laerens)
- **License**: Licensed under the **[GNU General Public License v3.0](LICENSE)** (GPLv3).
- **Credits & Acknowledgments**: See [CREDITS.md](CREDITS.md).
