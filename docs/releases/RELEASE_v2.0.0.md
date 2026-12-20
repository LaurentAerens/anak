# Anak v2.0.0 — From a 2000 Elo Experiment to 3515 CCRL (and Back to the Madness)

> **Version:** `v2.0.0` *(Milestone release — same code as `v1.3.38`, grounded via 7-engine CCRL gauntlet + retuned opening book)*  
> **Previous Milestone:** `v1.3.33` (3592 ± 6 Elo, 1T self-play)  
> **Grounded Strength:** **`3515 ± 19` CCRL** *(95% CI logistic MLE across 1,400 games at `5+0.05` against Clover-3.1, Seer-2.4.0, Ethereal-13.00, Berserk-8, Koivisto-8.0, Clover-6.2, and Alexandria-7.0.0; top-5 closer bracket fits `3539 ± 22`)*  
> **Note:** `v2.0.0` introduces no separate search or eval code changes over `v1.3.38` (which wraps up the fresh 2B 50% Stockfish / 50% Leela net retrain of +8.77 Elo, core/LMR/time-management SPSA retunes, and a freshly retuned opening book). It exists purely as a milestone marking everything that happened between `v1.0.0` and now.

---

Two months ago, I started Anak with a pretty modest goal: I wanted to finally understand bitboards and NNUE from the inside out, and maybe end up with a 2000+ Elo engine I could be proud of.

When `v1.0.0` dropped on October 27, 2026 at **~2261 Elo**, that original box was already ticked. I didn't expect what happened next—over 70 releases later, Anak is grounded at **3515 ± 19 CCRL** (after briefly reading 3635 in drifted self-play—always re-anchor your ratings!), built in pure C# and .NET NativeAOT. Since `v2.0.0` builds on `v1.3.38` without separate engine code changes, this release note isn't about a single new feature—it's a look back at the full journey from `v1.0.0` to `v2.0.0` and a chance to celebrate how far we got.

## The Detours That Shaped It

From day one, I wanted to try *weird* things instead of just writing another textbook alpha-beta clone.

* **The MCTS chapter:** The very first versions of Anak (`v0.0.1` & `v0.0.2`, ~1616 Elo) actually started with Monte Carlo Tree Search (PUCT). It was fun to build, and it taught me a ton, before getting dropped right before `v1.0.0` when `v0.0.3` made the jump to Alpha-Beta PVS.
* **Holding on to Multi-NNUE:** For a *long* time, I refused to let go of the multi-network idea. It started as separate expert networks routed by pawn topology (`open`, `closed`, `endgame`, `queenless`, `imbalance`, `attack`, plus a `micro` watchdog), evolved into a unified Shared-FT Mixture-of-Experts network in `v1.0.22`, and only finally gave way when `ArchV2` (a single unified Pairwise-1024 INT16 net with Finny tables) delivered **+81.69 Elo** in `v1.2.0`—leaving no room left to argue.

Along the way, I learned an absurd number of search, pruning, and evaluation techniques—and accidentally reached the point where I can almost read C++ purely from digging through Stockfish's source code to figure out *why* an idea works and how to adapt it to Anak.

## What We Actually Built (v1.0.0 → v2.0.0)

Looking at the changelog in one sitting is wild. A few highlights from the climb:

* **NNUE Evolution (from Multi-Expert to "Big/Small" Dual-Head):**
  * Replaced the 6-expert MoE architecture with `ArchV2` Pairwise-1024 INT16 + Finny tables (`v1.2.0`, +81.69 Elo).
  * Built native RTX 4090 CUDA trainers (`train_v2.cu`, `train_v3.cu`), a C++20 binpack unpacker, and a GPU hard-example miner (`mine_hard_examples.cu`) — full credit to AI (Gemini) on this tooling, because I genuinely don't understand most of that CUDA code myself.
  * Moved to the **Shared-FT Dual-Head ("big/small")** architecture (`v1.3.4`, `0x0005`, 24.14 MB L3-resident): a fast `Skip (1024 -> 1)` head for lopsided/QSearch nodes paired with a nonlinear residual `MLP (1024 -> 16 -> 32 -> 1)` head for close, critical positions, trained on 1B positions (**+50.18 Elo**, 100% LOS).
  * Closed out the `v1.3.x` line with a 50% Stockfish / 50% Leela data retrain (`v1.3.35`, +8.77 Elo) and final core, fractional LMR, and multi-TC time-management SPSA retunes culminating in `v1.3.38` (**3515 ± 19 CCRL**).
* **Transposition Table Tuning & Concurrency:**
  * Started with a 32-byte 64-byte-aligned TT tagged with `ExpertId` for multi-NNUE isolation.
  * Shrunk `TTEntry` from 32 bytes to 20 bytes (+50% capacity in `v1.0.22`), fixed deep `BestMove` overwrites (`v1.1.5`), and stopped bogus fail-low moves from overwriting good entries by storing `Move.Null` on `UpperBound` (`v1.2.16`, +12.32 Elo).
  * Rebuilt it into a lockless, XOR-checksummed 32-bit word-aligned `TTRawSlot` supporting Lazy SMP up to 1024 threads and 4 TB hash (`v1.2.3`), then tuned it down to native 64-bit x86-64 slots (`v1.3.3`).
* **Search, Pruning & Time Management:**
  * Fixed `CorrectionHistory` bound filtering and scaling for a massive **+204.5 Elo** breakthrough (`v1.0.5`), later expanding it across pawn, non-pawn, and 1-/2-ply continuation tables.
  * Fixed `HistoryTable` bonus scaling for another **+99.80 Elo** jump (`v1.1.8`), later adding pawn-threat dual tables and 4-ply continuation history.
  * Stacked modern pruning and reductions: improving-aware LMP up to depth 8, RFP to depth 6, ProbCut, Singular Negative Extensions & Multi-Cut, IIR on cut/PV nodes, Cuckoo Hashing upcoming repetition detection, `1024`-scaled fractional LMR, and `opponentWorsening`.
  * Built dynamic time management with fail-low extensions (`+25.0 Elo`), best-move node-fraction scaling (`+22.79 Elo`), phase-aware curves, and root Shannon entropy scaling.
* **Low-Level C# & Pure-NPS Engineering:**
  * Proved how far you can push C# when you care about cache lines and instructions: NativeAOT with AVX-512BW / AVX-VNNI / AVX2 / BMI2 / NEON, `[module: SkipLocalsInit]`, flattened 1D arrays, inline `[InlineArray(64)]` mailboxes, zero-allocation `IndexBuffer128` / `ScoreBuffer128`, branchless NNZ bitmasking, and bulk pawn movegen.
  * Took raw throughput from ~166k NPS in the early days to **368k NPS** (`v1.0.12`, 2.21× speedup), and all the way to **~1.79M NPS** on `bench 14` (`v1.3.3`, +27.4% NPS in a single overhaul).
* **Self-Contained Pure Managed C# Extras:**
  * Built-in pure C# Syzygy 3-4-5 WDL/DTZ tablebase probing with no native DLL dependencies, embedded NNUE weights so release binaries run standalone anywhere, and a freshly retuned PolyGlot opening book.

## The Tools That Kept Us Honest (and Entertained)

Half the reason Anak climbed this fast—and stayed fun the whole way—is the ecosystem of tools we built around it. Some of them were pure survival gear for Elo gains; others existed just because watching chess engines do weird things is cool:

* **The Workhorses (where the Elo actually came from):**
  * **`fastchess` SPRT & CCRL Gauntlet Runners:** Automated self-play SPRT gates for every isolated patch, plus the 20+ engine reference ladder (`run_gauntlet.py`) that kept our ratings grounded in reality when self-play started drifting.
  * **SPSA Tuning Harness (`tools/tuning/spsa.py`):** A pure-Python tuner that squeezed real Elo out of core search thresholds, fractional LMR, and multi-TC time management without guessing magic numbers by hand—alongside the RL opening book tuner (`tune_book.py`).
  * **Anak Weakness Finder (`tools/anak_weakness_finder/`):** A DuckDB-backed match failure analyzer with a Stockfish oracle auditor that dug through game PGNs to surface recurring tactical blind spots, blunders, and opening weaknesses.
* **The Fun & Showcase Stuff:**
  * **Search Movie (`tools/search_movie/`):** Side-by-side MP4/GIF visualizations of Anak vs. Zanak thinking through positions in real time.
  * **Version Bench & Round-Robin (`tools/version_bench/`):** Automatically builds old Anak and Zanak releases from git tags so we can race past versions against each other in a single-position bench or a full bullet round-robin tournament.
  * **Anak.UI (`tools/Anak.UI/`):** A desktop board visualizer for inspecting live search telemetry and self-play games.
  * **Lichess Bot (`tools/lichess-bot/`):** Containerized deployment setup powering [`@zanak-bot`](https://lichess.org/@/zanak-bot) online (with `zanak_policy` and `pipe_shim` rounding out the supporting plumbing).

## A Quick Shoutout to Zanak

I can't look back at this journey without mentioning **Zanak**. It literally started as a drunk-night idea, turned into a full sleepless night mapping out the details, and somehow evolved into an actual, working engine with real playing strength. It's even contributed back to Anak—`Board.CopyShallow`, for example, was originally written for Zanak, though since Anak has priority, I tested and shipped it there first (`v1.3.2`) alongside `HasAnyLegalMove` and packed TT tricks. I'm genuinely proud of how far that wild side experiment got.

## The Progression So Far

* `v0.0.1` (2026-10-19): **~1616 Elo** — MCTS + early NNUE bootstrap
* `v1.0.0` (2026-10-27): **~2261 Elo** — Original 2000+ goal cleared
* `v1.1.0` (2026-11-17): **~2965 Elo** — CCRL-anchored milestone
* `v1.2.0` (2026-11-24): **~3264 Elo** — `ArchV2` unified NNUE & Finny tables
* `v1.3.0` (2026-12-02): **~3449 Elo** — 5-engine CCRL gauntlet re-anchor
* `v1.3.33` (2026-12-18): **3592 ± 6 Elo** — 1T self-play progression *(pre-anchor)*
* `v1.3.38` / `v2.0.0` (2026-12-20): **`3515 ± 19` CCRL** — Re-anchored via 7-engine CCRL gauntlet (1,400 games, `5+0.05`)

## What Comes Next: Back to Crazy Ideas

At this point, Anak is reaching a stage where most straightforward Elo gains come from adapting well-known ideas from other top engines (sometimes with my own tweaks). That's great for pushing numbers, and I've learned a ton doing it—but it's not why I started.

After `v2.0.0` ships, I want to give myself permission to go back to **crazy ideas** again: experiments that take way too long to get barely working and will probably result in little to no Elo gain at all. The kind of stuff that makes chess engine development fun in the first place.

Thanks to everyone who tested, followed along, or played games against Anak and Zanak on the way to `v2.0.0`. Here's to whatever weird idea keeps me awake next.
