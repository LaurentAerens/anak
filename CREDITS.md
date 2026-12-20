# Credits & Third-Party Assets

Anak and Zanak acknowledge and credit the creators, researchers, and open-source computer chess community members whose code, algorithms, datasets, formats, tools, and ideas shaped both engines.

---

## Author & Maintainer

- **Author**: **Laurent Aerens** (Belgium) — Creator and lead developer of **Anak** and **Zanak**.

---

## 1. Opening Books

### `Performance.bin` (`book.bin`)
- **Curator / Author**: **Marc Lacrosse** (Belgian FIDE Master and longtime contributor to chess software, Scid, and opening theory).
- **Format**: Standard PolyGlot binary opening book (`.bin`, 16 bytes per entry).
- **Content**: Grandmaster opening theory across major starting moves (`1.e4`, `1.d4`, `1.c4`, `1.Nf3`), Sicilian lines, French and Caro-Kann structures, Queen's Gambit, Indian Defenses, and flank openings.
- **License**: Permissive / BSD-compatible distribution (widely bundled across open-source chess engines, Scid, and `python-chess`).
- **Engine Probing**: Evaluated at engine root via `Anak.Data.PolyGlot.PolyGlotBook` with configurable selection modes (`WeightedRandom`, `BestMove`, `UniformRandom`).

### `rodent.bin`
- **Author**: **Paweł Kozioł** (author of the Rodent chess engine).
- **Usage**: Used in `tools/lichess-bot` (`uniform_random` opening selection) for live Lichess bot play.

---

## 2. Endgame Tablebases: Syzygy 3-Piece & 4-Piece (`.rtbw` & `.rtbz`)

- **Author & Inventor**: **Ronald de Man** ([syzygy1](https://github.com/syzygy1))
- **Format**: Syzygy Win-Draw-Loss (`.rtbw`) and Distance-to-Zero (`.rtbz`) endgame tablebases.
- **Files Shipped with Anak**: Complete 3-piece and 4-piece endgame tablebase suite (35 WDL files + 35 DTZ files = 70 files total, ~4.14 MB):
  - **3-Piece Tables** (10 files): `KBvK`, `KNvK`, `KPvK`, `KQvK`, `KRvK` (`.rtbw` & `.rtbz`)
  - **4-Piece Tables** (60 files): Complete coverage of all 4-piece endgame combinations (`.rtbw` & `.rtbz`).
- **Hosting & Public Mirrors**:
  - Main mirror: [http://tablebase.sesse.net/syzygy/](http://tablebase.sesse.net/syzygy/) (hosted by Steinar H. Gunderson / Sesse)
  - Cygni mirror: [https://chess.cygni.se/syzygy/](https://chess.cygni.se/syzygy/)
- **Engine Implementation**: Pure managed C# Syzygy prober (`Anak.Data.Syzygy.SyzygyWdl` and `Anak.Data.Syzygy.SyzygyDtz`) built with zero unmanaged DLL dependencies. Automatically discovers `./syzygy` locally or obeys the UCI `SyzygyPath` option.

### Extended 5-Piece & 6-Piece Syzygy Tablebases
Users who require 5-piece (~940 MB) or 6-piece (~150 GB) Syzygy tablebases can download the tables from the mirrors above and configure Anak via the standard UCI option:
```uci
setoption name SyzygyPath value /path/to/syzygy/
```

---

## 3. Tooling, Training Data & Community Benchmarks

- **fast-chess**: Automated tournament runner and SPRT engine test suite ([Disservin/fast-chess](https://github.com/Disservin/fast-chess)).
- **Ordo**: Elo rating calculator used for CCRL-anchored gauntlet calibration ([Miguel A. Ballicora / Ordo](https://github.com/michiguel/Ordo)).
- **python-chess**: Python chess library used for dataset validation, verification, and preprocessing ([niklasf/python-chess](https://github.com/niklasf/python-chess)).
- **lichess-bot**: Bridge used to host `@zanak-bot` on Lichess (`tools/lichess-bot/`, [lichess-bot-devs/lichess-bot](https://github.com/lichess-bot-devs/lichess-bot)).
- **Stockfish `nnue-pytorch` / `nodchip` Binpack Format**: C++ `.binpack` decoding and training data entry headers in `training/cpp_binpack/` (`nodchip.h`, `binpack.h`, `arithmetic.h`, `chess.h`, `training_data_entry.h`), originating from **Stockfish / `nnue-pytorch`** (Tomasz Sobczyk / Sopel, Nodchip, and contributors).
- **Leela Chess Zero (`lc0`) Training Data**: Self-play training data (`farseerT76`, paired 50/50 with Stockfish data for the 2B dual-head NNUE retrain in `v1.3.35` / `v2.0.0`) from the **Leela Chess Zero** project ([LeelaChessZero/lc0](https://github.com/LeelaChessZero/lc0) and contributors).
- **TCEC & CCRL Reference Engines**: TCEC game archives (used in early dataset downloaders) and open-source CCRL reference engines (`Laser`, `Weiss`, `Ethereal`, `Koivisto`, `Berserk`, `Stormphrax`, `Clover`, `Seer`) used as external Elo anchors.

---

## 4. Anak — Search, Evaluation & Pruning Inspirations

Anak's search, evaluation, and move-generation pipeline incorporates original ideas alongside techniques inspired by the open-source computer chess community:

### Stockfish
([official-stockfish/Stockfish](https://github.com/official-stockfish/Stockfish) — Tord Romstad, Marco Costalba, Joona Kiiski, Gary Linscott, and the Stockfish contributors)
- **NNUE & Training Data**:
  - Incremental SIMD NNUE evaluation (`v0.0.3`), Pairwise-1024 INT16 architecture (`v1.2.0`), **Finny Tables** king-bucket accumulator cache (`v1.2.0`, `NnueFinnyTable.cs`), sparse NNZ transposed L1 matmul (`v1.1.17`), and Shared-FT Dual-Head NNUE ideas (`v1.3.4`).
  - Stockfish depth-9 / depth-11 `.binpack` evaluation datasets used in Anak's training and weakness-finder oracle pipelines.
- **Search, Pruning & Extensions**:
  - Foundational Alpha-Beta PVS techniques: Singular Extensions (`v1.1.6`) & Negative Singular Extensions (`v1.2.12`), Singular Search Multi-Cut Pruning (`v1.3.29`), ProbCut (`v1.1.22`), Reverse Futility Pruning (`v0.0.4`, `v1.0.31`), Adaptive Null Move Pruning (`v0.0.4`), Internal Iterative Reductions (`v1.2.14`, PV/Cut stale-TT IIR `v1.3.30`), and Razoring (`v1.2.10`).
  - LMR & Depth Adjustments: Improving heuristic (`v0.0.5`, `v1.0.29`), `opponentWorsening` LMR reduction (`v1.3.33`), continuous history-scaled LMR (`v1.1.9`), deeper/shallower LMR re-search (`v1.1.10`), `ttCapture` +1 LMR (`v1.2.11`), Cut-Node tracking & extra LMR (`v1.3.1`), Hindsight Reductions & Extensions (`v1.3.13`), Extended LMR-Depth Futility Pruning (`v1.3.19`), Post-LMR False Fail-High Continuation History Malus (`v1.3.20`), and Fractional Fixed-Point `1024`-scaled LMR (`v1.3.26`).
  - History & Correction Tables: 1D/2-ply/4-ply Continuation History (`v1.0.1`, `v1.0.11`, `v1.3.17`), History malus capping (`v1.0.10`), Fail-low parent quiet history bonus (`v1.3.31`), High-Margin `depth+1` History Bonus (`v1.3.28`), Threat-indexed quiet history (`v1.3.7`), Capture History, Multi-Key Correction History (`v1.0.5`, `v1.0.7`, `v1.1.12`, `v1.2.8`), and 2-Ply Continuation Correction History (`v1.3.14`).
  - Ordering, TT & Bounds: Depth-scaled LMP (`v1.3.11`), History-modified Quiescence SEE pruning (`v1.3.32`), Check-Evasion History Ordering in Quiescence Search (`v1.3.16`), Quiescence stand-pat refinement with TT `LowerBound` (`v1.0.30`), storing `Move.Null` on TT `UpperBound` (`v1.2.16`), and Squared-Score Aspiration Windows (`v1.3.18`).
  - SMP, Draw Scaling & Time Management: Lazy SMP weighted best-move voting and depth-skip thread diversity (`v1.1.21`, `v1.3.25`), 50-move `HalfmoveClock` drawishness scaling (`v1.1.19`), best-move stability (`v0.0.5`), score-drop panic (`v0.0.5`), fail-low soft-time extension (`v1.0.14`), single-legal-move cap (`v1.1.13`), and best-move node-fraction scaling (`v1.1.14`).

### Other Open-Source Engines & Named Authors
- **Marcel van Kervinck**: Cuckoo Hashing `O(ply)` upcoming 1-move repetition detection (`v1.3.15`, `CuckooRepetition.cs`).
- **Obsidian** (Gabriele Lombardo, [gab8192/Obsidian](https://github.com/gab8192/Obsidian)): Prior-move history malus on immediate non-PV transposition table lower-bound cutoffs (`v1.3.9`).
- **Stormphrax** (Ciekce, [Ciekce/Stormphrax](https://github.com/Ciekce/Stormphrax)): Intermediate re-search depth reduction on high-LMR (`r >= 5`) fail-highs (`v1.3.10`).
- **PlentyChess** (Yoshie2000, [Yoshie2000/PlentyChess](https://github.com/Yoshie2000/PlentyChess)) & **Viridithas** (cosmobobak, [cosmobobak/viridithas](https://github.com/cosmobobak/viridithas)): Threat-indexed quiet history concepts (`v1.3.7`).
- **Pradyumna Kannan**: PEXT bitboard sliding attack generation (`Bmi2.X64.ParallelBitExtract`, `v1.1.16`).
- **Bob Hyatt (Crafty)**: Lockless Transposition Table slot synchronization (`v1.2.3`).

### Chess Programming Wiki (CPW) & Classical Computer Chess
- **Board & Move Generation**: Bitboards, Magic Bitboards, Zobrist Hashing, inline `Piece[64]` mailbox (`v1.0.2`), bulk pawn move generation (`v1.1.20`), and 2-fold in-tree/QSearch repetition detection (`v1.0.9`, `v1.0.16`).
- **Classical Search & Ordering**: Negamax / Principal Variation Search (Tony Marsland & Murray Campbell, 1982), Iterative Deepening, Aspiration Windows, Quiescence Search with checks (`v1.0.13`) and TT move ordering (`v1.0.26`), Static Exchange Evaluation (`SEE`, `v1.0.6`, `v1.1.1`), MVV-LVA (`v1.3.12`), Killer Moves, CounterMove Heuristic (`v1.0.27`, `v1.0.32`), Butterfly History, and Staged Move Generation (`MovePicker`).
- **Parameter Tuning**: SPSA (Simultaneous Perturbation Stochastic Approximation, James C. Spall) for search and time-management tuning.

---

## 5. Zanak (`ZAP`) — Search & Architecture Inspirations

**Zanak** (`src/Zanak/`) is built around an original experimental search paradigm — **ZAP (Zero-branching Accelerated Probe)** — using linear greedy trajectory probes ("spines"), shock-responsibility ranking, dual-role Refutation/Promotion worker squads, subtree splicing, and back-credit propagation. Alongside its original design, Zanak draws on the following inspirations and shared components:

- **Conceptual Search Framing**:
  - **Principal Variation Search (PVS)** null-window refutation framing (Tony Marsland & Murray Campbell / CPW).
  - **Proof-Number Search (PNS)** priority-driven line expansion framing (Victor Allis / CPW).
  - **Limited / Dynamic Discrepancy Search (LDS / DDS)** (William D. Harvey & Matthew L. Ginsberg) — conceptual parallel to retrospective discrepancy exploration along a greedy spine.
- **Adapted Heuristics & Data Structures**:
  - **MVV-LVA & SEE** (`zanak-v1.3.3`, `zanak-v1.3.5` value-tiered LVA recaptures) — CPW.
  - **2-slot Killer Moves & Quiet History** (`zanak-v1.3.2`) — CPW classical move-ordering heuristics.
  - **Lockless Transposition Table** (`zanak-v1.3.1`) — Bob Hyatt (Crafty).
  - **Fast Range Reduction (`BigMul`)** (`zanak-v1.3.3` TT indexing) — Daniel Lemire.
- **Shared Anak & Community Components**:
  - **Shared-FT Dual-Head NNUE & Finny Tables** (`ZanakNnueEvaluator.cs`) — Stockfish-inspired NNUE architecture.
  - **Syzygy Tablebases** (Ronald de Man) & **PolyGlot Opening Books** (Marc Lacrosse, Paweł Kozioł).
