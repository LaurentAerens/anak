# Anak Documentation Index

Central directory for Anak's engineering policies, benchmark archives, release history, and optimization roadmaps.

---

## Core Policies & Benchmarks

| Document | Description |
|---|---|
| [`BENCHMARKING_POLICY.md`](BENCHMARKING_POLICY.md) | 3-Tier Testing Pyramid (Sanity Gate → SPRT → MTC), feature categorization, and fixed-node testing rules. |
| [`BENCHMARKS.md`](BENCHMARKS.md) | Full Elo rating progression (`v0.0.1` → `v1.2.2`), Ordo CCRL-anchored results, and self-benchmarking guide. |
| [`../AGENTS.md`](../AGENTS.md) | Mandatory AI agent operational constraints, Git rules, and release/benchmarking protocol. |
| [`../GEMINI.md`](../GEMINI.md) | Quick-reference summary of `AGENTS.md`. |

---

## Release History

| Document | Description |
|---|---|
| [`releases/RELEASE_NOTES.md`](releases/RELEASE_NOTES.md) | Consolidated release history and validation results for all Anak releases. |
| [`releases/RELEASE_v1.2.2.md`](releases/RELEASE_v1.2.2.md) | `v1.2.2` — Zero-search-impact NNUE, Core, QS & Search NPS optimizations (+11.85% NPS). |
| [`releases/RELEASE_v1.2.1.md`](releases/RELEASE_v1.2.1.md) | `v1.2.1` — Multi-threaded `NnuePath` reload fix. |
| [`releases/RELEASE_v1.2.0.md`](releases/RELEASE_v1.2.0.md) | `v1.2.0` — `ArchV2` Pairwise-1024 INT16 NNUE, Finny tables, and `v1.1.x` consolidation. |
| [`releases/RELEASE_v1.1.0.md`](releases/RELEASE_v1.1.0.md) | `v1.1.0` — Milestone consolidation (`v1.0.0` → `v1.0.33`). |
| [`releases/ZANAK_RELEASE_v1.2.0.md`](releases/ZANAK_RELEASE_v1.2.0.md) | Zanak `v1.2.0` release notes (see `docs/releases/` for earlier `ZANAK_RELEASE_v*.md` notes). |

---

## Engineering Trackers & Roadmaps

| Document | Description |
|---|---|
| [`CPW_TECHNIQUES_TRACKER.md`](CPW_TECHNIQUES_TRACKER.md) | Chess Programming Wiki search, pruning, and move-ordering optimization tracker. |
| [`FAILED_IDEAS.md`](FAILED_IDEAS.md) | Archive of tested & rejected experiments with match data and root-cause analyses. |
| [`FUTURE_IDEAS.md`](FUTURE_IDEAS.md) | Living backlog of NNUE, search, and tooling improvement ideas. |
| [`BUGFIX_CANDIDATES.md`](BUGFIX_CANDIDATES.md) | Identified search/eval bugfix candidates and resolution status. |
| [`MOVEGEN_OPTIMIZATIONS.md`](MOVEGEN_OPTIMIZATIONS.md) | Bitboard legal move generation optimization notes and benchmarks. |
| [`IMPROVEMENT_PLAN_1.1.x.md`](IMPROVEMENT_PLAN_1.1.x.md) | 50-item improvement and bugfix plan from the `v1.1.x` cycle. |
| [`NNUE_TRAINING_ROADMAP.md`](NNUE_TRAINING_ROADMAP.md) | Pre-`ArchV2` NNUE training audit and experiment runner roadmap (historical). |
| [`implementation-plan.md`](implementation-plan.md) | Original `.NET 11` architectural implementation plan (historical). |
