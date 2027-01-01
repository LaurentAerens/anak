# Anak Documentation Index

Central directory for Anak's engineering policies, benchmark archives, release history, and optimization trackers.

---

## Core Policies & Benchmarks

| Document | Description |
|---|---|
| [`BENCHMARKING_POLICY.md`](BENCHMARKING_POLICY.md) | Blitz-first 3-Tier Testing Pyramid (Sanity Gate → SPRT → LTC), feature categorization, and fixed-node testing rules. |
| [`BENCHMARKS.md`](BENCHMARKS.md) | Full Elo rating progression (`v0.0.1` → `v2.0.32`), CCRL-anchored gauntlet results (`v2.0.0`: `3515 ± 19`), and PGN archive links. |
| [`elo_progression.svg`](elo_progression.svg) | Auto-generated Elo rating progression chart (embedded in the root `README.md`). |
| [`../AGENTS.md`](../AGENTS.md) | Mandatory AI agent operational constraints, Git rules, and release/benchmarking protocol. |
| [`../GEMINI.md`](../GEMINI.md) | Quick-reference summary of `AGENTS.md`. |

---

## Release History

Consolidated release notes live in [`releases/RELEASE_NOTES.md`](releases/RELEASE_NOTES.md), with per-version notes in [`releases/`](releases/):

- **Anak**: `RELEASE_v1.1.0.md`, `RELEASE_v1.2.x.md`, `RELEASE_v1.3.x.md`, and `v2.0.x` releases (tracked in `../tools/fastchess/ratings.json` and `BENCHMARKS.md`).
- **Zanak**: `ZANAK_RELEASE_v0.0.x.md`, `ZANAK_RELEASE_v1.1.x.md`, `ZANAK_RELEASE_v1.2.x.md`, and `ZANAK_RELEASE_v1.3.x.md`.

---

## Engineering Trackers & Idea Archives

| Document | Description |
|---|---|
| [`CPW_TECHNIQUES_TRACKER.md`](CPW_TECHNIQUES_TRACKER.md) | Chess Programming Wiki search, pruning, and move-ordering optimization tracker. |
| [`FAILED_IDEAS.md`](FAILED_IDEAS.md) | Archive of tested & rejected experiments with match data and root-cause analyses. |
| [`FUTURE_IDEAS.md`](FUTURE_IDEAS.md) | Living backlog of NNUE, search, and tooling improvement ideas. |
| [`BUGFIX_CANDIDATES.md`](BUGFIX_CANDIDATES.md) | Identified search/eval bugfix candidates and resolution status. |
| [`MOVEGEN_OPTIMIZATIONS.md`](MOVEGEN_OPTIMIZATIONS.md) | Bitboard legal move generation optimization notes and benchmarks. |
| [`NNUE_TRAINING_ROADMAP.md`](NNUE_TRAINING_ROADMAP.md) | Pre-`ArchV2` NNUE training audit and experiment runner roadmap (historical). |
| [`implementation-plan.md`](implementation-plan.md) | Original `.NET 11` architectural implementation plan (historical). |
