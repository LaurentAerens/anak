# Anak NNUE Training Pipeline

Training tooling for Anak's single production network, `networks/anak.nnue`.

> [!IMPORTANT]
> The multi-expert MoE (open/closed/endgame/queenless/imbalance/attack) and the micro/volatility watchdog nets were **removed in `v1.2.0`**. The engine only loads a single net, and the current production training path is the native CUDA trainer `cuda_v2/train_v3.cu` (see below). The older Python/PyTorch scripts are kept for reference; see [Legacy scripts](#legacy-scripts).

---

## Current Architecture: Shared-FT Dual-Head NNUE (`ArchDualHead = 0x0005`)

Defined in `src/Anak.Data/Nnue/NnueConstants.cs` and trained by `cuda_v2/train_v3.cu`:

```
(16 king buckets x 768 features [true horizontal mirroring] -> HL = 1024) x 2 perspectives
    -> pairwise clipped-ReLU multiply (1024)
    -> 8 material-phase output buckets, ((pieceCount - 2) / 4), each with two heads:
         Skip head: 1024 -> 1
         MLP head : 1024 -> 16 -> 32 -> 1
```

- Feature transformer: INT16, `QA = 255`; output layer `QB = 64`; output scale `200` (the trainer exports from a factorized FT, `ft_bucket + ft_base`, folded at export time, so there is no runtime cost).
- The ~24 MB net (`networks/anak.nnue`) stays L3-resident.
- At runtime (`MultiTierNnueEvaluator`, `NnueInference.EvaluateDualHead`) the skip head is always computed; if `|skip cp| >= MlpThreshold` (default `350`) its score is returned immediately, otherwise the MLP head is evaluated (`MlpThreshold = 0` always runs the MLP).
- `ArchV2` (`0x0004`, single-layer pairwise/SCReLU, output buckets only) is still a loadable format in `NnueConstants`/`NnueWeights`; `train_v2.cu` / `train_v2.py` produce it.

---

## Pipeline Overview (`v1.3.x`)

1. **Source data:** Stockfish `.binpack` self-play/eval data (depth 9/10/11 archives).
2. **Convert to `.v2bin`** with `cpp_binpack/sf_binpack_to_v2.cpp` (multi-threaded C++20). It writes a 64-byte header followed by 136-byte records with pre-computed horizontal mirroring, 16-king-bucket feature indices, raw Stockfish score, raw game WDL, and the pre-computed output bucket. Filters: `ply >= 16`, not in check, not a capture/en-passant/promotion, `|score| <= 3000`.
3. **Train** with `cuda_v2/train_v3.cu` (RTX 4090 / sm_89 target).
4. **Mine hard examples** with `cuda_v2/mine_hard_examples.cu` and **fine-tune** on them (optional).
5. **Deploy:** the trainer writes a `.nnue` file directly; copy it to `networks/anak.nnue`. Then follow the SPRT/benchmark policy in `AGENTS.md`.

The 1B-position dataset used for `v1.3.4`/`v1.3.5` was unpacked from `d11`/`d10`/`d9` binpacks (see `docs/releases/RELEASE_v1.3.4.md` and `RELEASE_v1.3.5.md`).

### 1. Training (`cuda_v2/train_v3.cu`)

Features: factorized FT, GPU-side EMA (decay `0.999`) used for validation and export, power-scaled WDL sigmoid loss (default power `2.5`), WDL annealing, an auxiliary skip-head loss, warm start from an existing `.nnue`, and extra-data mixing.

Options (from the source, defaults in parentheses):

| Flag | Meaning |
| :--- | :--- |
| `--data` | Training `.v2bin` (`training/data/v2_train_300m.v2bin`) |
| `--extra-data`, `--extra-repeat` | Extra `.v2bin` (e.g. mined hard examples) and how many times to repeat it per epoch (`1`) |
| `--init-nnue` | Warm-start from an existing `.nnue` |
| `--output` | Output `.nnue` (`networks/dual_head/anak.nnue`) |
| `--epochs`, `--batch-size` | (`12`, `16384`) |
| `--lr`, `--lr-min` | (`1e-3`, `1e-5`) |
| `--wdl`, `--wdl-start`, `--wdl-end` | WDL blend (`0.15` -> `0.35`) |
| `--scale` | Eval scale (`400`) |
| `--loss-power` | (`2.5`) |
| `--skip-aux` | Skip-head auxiliary loss weight (`0.20`) |

Example (as used for the `v1.3.4` recipe, see its release notes for the exact dataset):

```bash
cuda_v2/train_v3.exe --data training/data/v2_train_1b.v2bin --epochs 10 --skip-aux 0.20 --wdl-start 0.15 --wdl-end 0.35 --output networks/dual_head_1b/anak.nnue
```

Build with `nvcc` (the committed `.exe` files are Windows builds).

### 2. GPU Hard-Example Mining (`cuda_v2/mine_hard_examples.cu`)

Scores a `.v2bin` with a given net on the GPU and writes the positions whose predicted win-probability error is large to a new `.v2bin`:

| Flag | Meaning |
| :--- | :--- |
| `--nnue` | Net used to score the data |
| `--data` | Input `.v2bin` |
| `--output` | Output `.v2bin` of mined positions |
| `--scan` | Max records to scan |
| `--max-out` | Max records to write |
| `--min-prob-err` | Minimum `|pred_prob - eval_prob|` (`0.14`) |
| `--max-abs-cp` | Skip positions with `|score| >` this (`1200`) |

Mined sets are mixed back into training via `--extra-data` / `--extra-repeat` (e.g. `v1.3.5` used 30M mined examples repeated 3x on top of the 1B anchor set, warm-started from `v1.3.4`).

### 3. Older CUDA trainer (`cuda_v2/train_v2.cu`)

ArchV2 (`0x0004`) trainer, SCReLU or pairwise; used for the `v1.2.x` nets, including `--init-nnue` warm-start fine-tuning.

---

## Legacy Scripts

These predate `v1.2.0` and are **not** the production path. Several (`model.py`'s `StandardNNUE`/`SharedMoENNUE`, `train.py --model` choices, `train_all.py`, `preprocess.py`'s open/closed/micro pre-splitting, `export.py`) target the removed MoE/micro architecture, and `training/networks/` contains leftover expert `.nnue` files (`open`, `closed`, `endgame`, `queenless`, `imbalance`, `attack`, `moe`) that the engine no longer loads.

| Script | Purpose / status |
| :--- | :--- |
| `train_v2.py` | PyTorch ArchV2 (`0x0004`) trainer/exporter (reference implementation) |
| `train.py`, `train_all.py`, `preprocess.py`, `fast_loader.py`, `binpack.py`, `dataset.py`, `model.py`, `export.py`, `deploy_best.py` | Legacy multi-expert pipeline (HalfKP `144-byte` `.binpack`) |
| `download_data.py`, `download_tcec.py`, `generate_data.py`, `generate_synthetic.py`, `query.py` | Data acquisition / query-steered generation helpers (may still be useful for raw data) |
| `data_prep/` | `ingest_puzzles.py`, `build_weakness_finetune.py`, `build_exp2_duckdb_finetune.py` - weakness/puzzle fine-tune set builders (used in the `v1.2.17`/`v1.2.18` research) |
| `experiments/experiments.json`, `recipes/sample_recipe.json` | Experiment/recipe definitions for the legacy runner |

Setup for the Python tooling:

```bash
cd training
python -m venv .venv
.venv\Scripts\activate        # Windows
pip install -r requirements.txt
```
