# Anak AI Agent Operational Rules & Benchmarking Policy

See full specifications in [`AGENTS.md`](file:///c:/Users/laerens/source/repos/Personal/anak/AGENTS.md).

## Quick Summary for Agents
1. **NO state-modifying Git operations** (`commit`, `checkout`, `switch`, `push`, `branch`, `reset`, `restore`, `stash`) without explicit user permission.
   - *Exception:* When the user explicitly requests a release, execute the automated release sequence: stage files, commit release, create annotated tag, and push commit + tags.
2. **Always run unit tests** (`dotnet test -c Release`) and ensure 100% passing tests before completing any task.
3. **One Change, One Test (Strict Patch Isolation):** Never bundle unrelated engine changes into a single benchmark or release — test and accept/reject each independent change in isolation so a winning change cannot mask a regression.
4. **Follow the Blitz-First 3-Tier Testing Pyramid & Release Policy**:
   - **Patch releases (`x.y.Z`):** CCRL/SPRT ratings recommended, not required (e.g. pure NPS/throughput, bug fixes, zero-regression equivalence).
   - **Major/Minor releases (`X.y.z` / `x.Y.z`):** Blitz SPRT + CCRL-anchored Blitz Gauntlet (`10+0.1`) required.
   - **Tier 1 (250 games at `3+0.03` or `nodes 50000`):** Quick sanity check. Auto-revert only on hard regression (< 47%). Neutral (47%-52%) is not auto-rejected.
   - **Tier 2 (Blitz STC SPRT `[0, 2]` at `5+0.05`, 64MB hash, up to 4,000 games):** Primary pass/fail gate for all search changes (avoids `1+0.01` ultra-bullet overfitting). Positive Elo/score gains at 4,000 games are accepted.
   - **Tier 3 (Blitz LTC at `20+0.2` / `30+0.3` or `nodes 100000`):** Required for scaling, endgame, extensions, and time-management features.
   - **Absolute Elo Estimation:** Self-play SPRT is pass/fail only; release Elo is always anchored via a real-engine Blitz Gauntlet (`10+0.1`).
