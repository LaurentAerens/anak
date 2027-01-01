# Anak Benchmarking, Elo Evaluation & Testing Guide

> **Target Audience:** Engine developers, contributors, and maintainers.  
> **Related Files:** [`AGENTS.md`](../AGENTS.md) (strict AI rules), [`RELEASE_NOTES.md`](releases/RELEASE_NOTES.md) (release history), [`CPW_TECHNIQUES_TRACKER.md`](CPW_TECHNIQUES_TRACKER.md) (active optimization tracker), [`FAILED_IDEAS.md`](FAILED_IDEAS.md) (rejected experiments).

---

## The Core Philosophy: Balancing Consistency, Compute & Real-Life Strength

In chess engine development, testing balances three competing goals:
1. **Consistency:** Not accepting noise, regressions, or false positives.
2. **Compute Budget:** Avoiding unnecessary hours of 100% CPU, battery drain, or thermal throttling.
3. **Real-Life Playing Strength:** Ensuring optimizations translate into real Elo gains at blitz and longer depths ($\ge 13$ plies), not just ultra-bullet (`1+0.01`) noise.

Anak uses a **Blitz-First 3-Tier Testing Pyramid** combined with **Feature Categorization** and **Fixed-Node** options.

---

## The 3-Tier Testing Pyramid

```mermaid
flowchart TD
    Candidate["New Engine Feature / Bugfix"] --> UnitTests["Unit Tests (dotnet test -c Release)"]
    UnitTests -->|100% Pass| Tier1["Tier 1: Sanity Gate (250 Games @ 3+0.03)"]

    Tier1 -->|"Score < 47.0% / Hard Regression"| Revert["Revert Immediately"]
    Tier1 -->|"Score 47.0% - 52.0% / Neutral"| Review["Review Category (A vs B)"]
    Tier1 -->|"Score > 52.0% / Positive"| Tier2["Tier 2: Blitz STC SPRT [0, 2] @ 5+0.05"]

    Review -->|"Category A"| Tier2
    Review -->|"Category B"| Tier3["Tier 3: LTC Gate (20+0.2 / 30+0.3)"]

    Tier2 -->|"H1 Accepted / Positive at 4,000g"| Accept["Accept (or graduate Cat B to Tier 3)"]
    Tier2 -->|"H0 Accepted / Regression"| Revert
    Tier3 -->|"Positive at depth >= 16"| Accept
```

### 1. Tier 1: Quick Sanity Gate (250 Games)
- **Time Control:** `3+0.03` (or `--nodes 50000` on laptop/battery)
- **Purpose:** Fast filter to catch broken logic, tactical blunders, or heavy regressions without ultra-bullet (`1+0.01`) clock noise.
- **Decision Rules:**
  - **Hard Regression (< 47.0%, < -20 Elo, LOS < 15%):** Reject & revert immediately.
  - **Neutral / Flat (47.0% – 52.0%, within ±15 Elo):** Do **not** auto-reject. Graduate to Tier 2 Blitz SPRT (or Tier 3 LTC for endgame/TM patches).
  - **Positive (> 52.0%):** Graduate to Tier 2 validation.

### 2. Tier 2: Primary Blitz Validation via SPRT (STC)
- **Why Blitz instead of Ultra-Bullet (`1+0.01`):** Ultra-bullet over-selects for shallow speed/tricks at depth 8–10 and under-weights deep pruning, endgame selectivity, and time management. Standard patch gates run at blitz depth ($\ge 13$ plies).
- **Engine Command:**
  ```bash
  python tools/fastchess/run_elo_bench.py --baseline <active_baseline> --sprt 0.0 2.0 --max-games 4000 --tc 5+0.05 --hash 64 --concurrency 12
  ```
- **Stopping Conditions:**
  - **Pass (H1 accepted / positive gain at 4,000 games):** Accept feature (or graduate Category B features to Tier 3 LTC).
  - **Fail (H0 accepted / regression):** Reject & revert.

### 3. Tier 3: Long Time Control (LTC) Gate
- **Scope:** Required for Category B features (endgame pruning, check extensions, singular extensions, correction history, time management) that require deeper search (depth $\ge 16$).
- **Time Control:** `20+0.2` or `30+0.3` (`--hash 128 --sprt 0.0 2.0 --max-games 2000`) or fixed nodes (`--nodes 100000` / `200000`).

### Absolute Elo Estimation (CCRL Gauntlet Anchor)
Self-play SPRT is a **pass/fail gate**, not an absolute Elo meter — chaining small self-play deltas drifts over time. For every Minor (`x.Y.0`) and Major (`X.0.0`) release, official Elo is anchored with a standardized multi-engine Blitz Gauntlet (`10+0.1`, 128 MB hash, 300+ games per opponent) against CCRL reference engines bracketing Anak's strength (e.g., `Laser-1.7`, `Stormphrax-1.0.0`, `Clover-3.1`, `Seer-2.4.0`, `Ethereal-13.00`, `Berserk-8`).

---

## Hardware Independence (Fixed-Node Alternative)

Wall-clock time controls suffer from thermal throttling, battery power limits, and OS background load. When testing on laptops, battery power, or across different machines, use **Fixed-Node Testing** (`--nodes 50000` or `--nodes 100000` with `--sprt 0.0 3.0`):
- **100% deterministic search trees** regardless of CPU frequency scaling.
- **Zero variance** from clock jitter, GC pauses, or background load.

---

## Feature Categorization Guide

| Category | Typical Features | Natural Search Depth | Primary Validation Path |
| :--- | :--- | :---: | :--- |
| **Category A: Speed & Move Ordering** | Mailbox arrays, bitboard chains, flattened history tables, shallow SEE pruning, move picker sort order, `cutNode` LMR, history pruning | Depth 10–14 | Tier 1 Sanity (`3+0.03`) → Tier 2 Blitz STC SPRT (`5+0.05`) |
| **Category B: Endgame, Positional, Extensions & TM** | Endgame pruning/LMR, check extensions, correction history, repetition detection, singular extensions, time management | Depth 16+ | Tier 1 Sanity (`3+0.03`) → Tier 2 Blitz STC SPRT (`5+0.05`) → Tier 3 LTC (`20+0.2` / `30+0.3`) |

---

## CLI Quick-Reference

```bash
# 1. Run full unit test suite (required before every benchmark)
dotnet test -c Release

# 2. Tier 1 Sanity Gate (250 games @ 3+0.03)
python tools/fastchess/run_elo_bench.py --baseline <active_baseline> --games 250 --tc 3+0.03 --concurrency 12

# 3. Deterministic Fixed-Node Sanity Check (laptop/battery safe)
python tools/fastchess/run_elo_bench.py --baseline <active_baseline> --games 250 --nodes 50000 --concurrency 8

# 4. Tier 2 Blitz STC SPRT Validation
python tools/fastchess/run_elo_bench.py --baseline <active_baseline> --sprt 0.0 2.0 --max-games 4000 --tc 5+0.05 --hash 64 --concurrency 12

# 5. Tier 3 LTC Gate (Category B features)
python tools/fastchess/run_elo_bench.py --baseline <active_baseline> --sprt 0.0 2.0 --max-games 2000 --tc 20+0.2 --hash 128 --concurrency 8
```
