# Anak Engineering & AI Agent Rules

This file defines the mandatory operational constraints, benchmarking standards, and evaluation protocols for all AI agents working on the Anak Chess Engine repository.

---

## 1. Mandatory Operational Constraints

### Git Operations
- **DO NOT perform any state-modifying Git operations without explicit user approval.**
- Specifically, the agent MUST NOT run or request execution of:
  - `git commit`
  - `git checkout` / `git switch` (changing branches)
  - `git branch` (creating or deleting branches)
  - `git push`
  - `git merge` / `git rebase`
  - `git reset` / `git restore`
  - `git stash`
- **Release Procedure Exception:** When the user explicitly requests a release (e.g., "release", "make a release", "create a release tag"), the agent is permitted to execute the standard release pipeline:
  1. Stage release changes (`git add ...`)
  2. Commit release (`git commit -m "release(vX.Y.Z): ..."`)
  3. Create annotated tag (`git tag -a vX.Y.Z -m "..."`)
  4. Push to remote with tags (`git push origin main --tags`)
- Read-only queries (`git status`, `git diff`, `git log`) are permitted at any time.

### Automated Testing
- **ALWAYS run all automated unit tests (`dotnet test -c Release`) to validate changes.**
- Never consider any task complete unless 100% of unit tests pass with zero errors or regressions.

### One Change, One Test (Strict Patch Isolation)
- **NEVER bundle unrelated engine changes into a single benchmark or release.**
- Every search, evaluation, pruning, time-management, or bug-fix change must be implemented, benchmarked (e.g. 8,000-game self-play / SPRT against the current baseline), and accepted or rejected **in isolation**.
- Bundling independent changes risks masking a regressing change behind a winning one; only tightly coupled changes that cannot function separately may be tested together.

---

## 2. Benchmarking & Elo Evaluation Protocol

To balance **consistency, compute budget, and real-life playing strength**, all optimization candidates must adhere to the **3-Tier Testing Pyramid**.

### Release Policy (Major.Minor.Patch)
- **Patch releases (`x.y.Z`):** CCRL / SPRT ratings are **recommended** but **not required** (e.g. for pure NPS throughput, bug fixes, zero-regression refactoring, or math simplifications where 100% equivalence is verified).
- **Major (`X.y.z`) and Minor (`x.Y.z`) releases:** Blitz SPRT validation + CCRL-anchored Blitz Gauntlet re-anchor are **mandatory**.

### Tier 1: Quick Sanity Gate (250 Games)
- **Time Control:** `3+0.03` (or `--nodes 50000` on laptop/battery)
- **Purpose:** Fast filter to catch broken logic, tactical blunders, or heavy regressions without ultra-bullet (`1+0.01`) clock noise.
- **Decision Rules:**
  - **Hard Regression:** Score $< 47.0\%$ ($< -20\text{ Elo}$, LOS $< 15\%$) &rarr; **Reject & Revert immediately**.
  - **Neutral / Flat:** Score $47.0\% - 52.0\%$ (within $\pm 15\text{ Elo}$) &rarr; **Do NOT auto-reject**. Graduate to Tier 2 Blitz SPRT (or Tier 3 LTC for endgame/TM patches).
  - **Positive:** Score $> 52.0\%$ &rarr; **Graduate to Tier 2 Validation**.

### Tier 2: Primary Blitz Validation via SPRT (STC)
- **Why Blitz instead of Ultra-Bullet (`1+0.01`):** Ultra-bullet over-selects for shallow speed/tricks at depth 8–10 and under-weights deep pruning, endgame selectivity, and time management. All standard patch gates run at blitz depth ($\ge 13$ plies).
- **Engine Command:**
  ```bash
  python tools/fastchess/run_elo_bench.py --baseline <active_baseline> --sprt 0.0 2.0 --max-games 4000 --tc 5+0.05 --hash 64 --concurrency 12
  ```
- **Stopping Conditions:**
  - **Pass (H1 accepted / Positive Gain):** Candidate is proven stronger (H1 accepted or positive Elo/score gain at 4,000 games). **Accept feature** (or graduate Category B features to Tier 3 LTC).
  - **Fail (H0 accepted / Regression):** Candidate fails to beat baseline or regresses. **Reject & revert.**

### Tier 3: Long Time Control (LTC) Gate for Scaling, Endgame & TM Features
- **Scope:** Required for Category B features (endgame pruning, check extensions, singular extensions, correction history, time management) that require deeper search ($\text{depth} \ge 16$).
- **Time Control:** `20+0.2` or `30+0.3` (`--hash 128 --sprt 0.0 2.0 --max-games 2000`) or fixed nodes (`--nodes 100000` / `200000`).

### Consistent Absolute Elo Estimation (CCRL Gauntlet Anchor)
- **Self-play SPRT is a Pass/Fail gate, NOT an absolute Elo meter.** Chaining small self-play SPRT deltas across many patches drifts away from real-world strength.
- **Release Elo Anchor:** For every Minor (`x.Y.0`) and Major (`X.0.0`) release, compute the official estimated Elo via a standardized multi-engine Blitz Gauntlet (`10+0.1`, 128 MB hash, 300+ games per opponent) against the fixed CCRL reference engines bracketing Anak's strength (e.g., `Laser-1.7`, `Stormphrax-1.0.0`, `Clover-3.1`, `Seer-2.4.0`, `Ethereal-13.00`, `Berserk-8`).

---

## 3. Feature Categorization Guide

- **Category A (Speed & Move Ordering):** Mailbox arrays, bitboard chains, flattened history tables, shallow SEE pruning, move picker sort order, `cutNode` LMR, history pruning.
  - *Primary Validator:* Tier 1 Sanity (`3+0.03`) &rarr; Tier 2 Blitz STC SPRT (`5+0.05`).
- **Category B (Endgame, Positional, Extensions & Time Management):** Endgame pruning/LMR, check extensions, correction history, repetition detection, singular extensions, time management.
  - *Primary Validator:* Tier 1 Sanity (`3+0.03`) &rarr; Tier 2 Blitz STC SPRT (`5+0.05`) &rarr; Tier 3 LTC (`20+0.2` / `30+0.3`).

---

## 4. Hardware Independence (Fixed-Node Alternative)
When testing on laptops, battery power, or across different machines (Main PC vs. Laptop), wall-clock time controls suffer from thermal throttling and clock jitter. In these scenarios, use **Fixed-Node Testing** (`--nodes 50000` or `--nodes 100000` with `--sprt 0.0 3.0`):
- 100% deterministic search trees.
- Zero variance from CPU throttling, battery drain, or OS background activity.
