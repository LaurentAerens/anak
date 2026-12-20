# Zanak `v1.3.13` — Anak 2B Dual-Head NNUE (Stockfish + Leela T76)

`zanak-v1.3.13` picks up the new shared `networks/anak.nnue` (20-epoch fresh 2B 50% Stockfish / 50% Leela `farseerT76` dual-head network shipped with Anak `v2.0.0` / `v1.3.35+`). No separate ZAP search changes were made over `zanak-v1.3.12`.

---

## Highlights

* **Shared Anak `v2.0.0` Dual-Head NNUE:**
  * Updated automatically via `networks/anak.nnue` (1B Stockfish + 1B Leela `farseerT76` positions, `K=450`, 20 epochs).
  * Strong gain across both bullet and blitz time controls against `Stockfish-1500` (`100.00%` LOS at both TCs).

---

## Verification (`Threads=1`, `Hash=64`, `openings.epd`, `concurrency=16`)

| Time Control | Games | Score | W-L-D | Logistic Elo vs SF-1500 | nElo vs SF-1500 | LOS |
|---|---:|---:|---:|---:|---:|---:|
| `1+0.01` | 200 | **66.00%** | 130-66-4 | **`+115.23 ± 51.24`** *(~1615 Elo)* | `+117.51 ± 48.15` | **100.00%** |
| `3+0.03` | 400 | **61.25%** | 237-147-16 | **`+79.53 ± 31.54`** *(~1580 Elo)* | `+89.16 ± 34.05` | **100.00%** |

Compared with `zanak-v1.3.12` against the same `Stockfish-1500` anchor:
* `1+0.01`: `57.00%` (`+48.96`) → **`66.00%` (`+115.23`)**
* `3+0.03`: `54.00%` (`+27.85`) → **`61.25%` (`+79.53`)**

PGNs saved under `tools/fastchess/results/zanak_v1313_20261220/`.
