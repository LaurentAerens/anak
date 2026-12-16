# Anak Tooling

Overview of utilities under `tools/`, organized into **Performance & Dev Tools** (benchmarking, tuning, diagnostics, and infrastructure) and **Fun & Showcase Tools** (visualizations, cross-version tournaments, and online play).

---

## Performance, Benchmarking & Dev Tools

| Directory | Purpose | Documentation |
|---|---|---|
| `fastchess/` | Automated `fastchess` Elo & SPRT benchmark runner (`run_elo_bench.py`) and opening suites. | [`fastchess/README.md`](fastchess/README.md) |
| `tuning/` | Pure-Python SPSA search & time-management parameter tuning harness (`spsa.py`). | [`tuning/README.md`](tuning/README.md) |
| `anak_weakness_finder/` | DuckDB-backed match failure analytics and Stockfish oracle auditor. | [`anak_weakness_finder/README.md`](anak_weakness_finder/README.md) |
| `Anak.UI/` | Interactive desktop board visualizer with live search telemetry and self-play inspection. | [`Anak.UI/README.md`](Anak.UI/README.md) |
| `zanak_policy/` | Offline Anak teacher annotation and spine telemetry tools for Zanak policy calibration. | [`zanak_policy/README.md`](zanak_policy/README.md) |
| `pipe_shim/` | Lightweight stdin/stdout process-forwarding shim (`PipeShim`) for UCI engine wrappers. | [`pipe_shim/README.md`](pipe_shim/README.md) |
| `reference_engines/` | Local, gitignored directory for Stockfish and other reference UCI binaries. | *(local only, gitignored)* |

---

## Fun, Visualization & Showcase Tools

| Directory | Purpose | Documentation |
|---|---|---|
| `search_movie/` | Side-by-side Anak vs. Zanak MP4/GIF search visualizer. | [`search_movie/README.md`](search_movie/README.md) |
| `version_bench/` | Cross-version single-position FEN bench (`version_bench.py`) & bullet round-robin tournament (`version_tournament.py`) across Anak/Zanak git release tags. | [`version_bench/README.md`](version_bench/README.md) |
| `lichess-bot/` | Containerized `lichess-bot` runner and Azure ACI deployment scripts for [`@zanak-bot`](https://lichess.org/@/zanak-bot). | [`lichess-bot/README.md`](lichess-bot/README.md) |
