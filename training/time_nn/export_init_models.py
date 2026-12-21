"""Trains and exports pure-Init 21-feature TimeNet models (excluding depth-2 score gap) + C# parity vectors."""

from __future__ import annotations

import json
import shutil
from pathlib import Path

import numpy as np
import torch

from dataset import FEATURE_NAMES, load_dataset_splits
from export_bin import export_checkpoint_to_bin
from train_sweep import train_single_model

# 21 pure-Init features (Phase 1 pruned 22 features minus index 13 root_move_1_vs_2_score_gap)
INIT_FEATURE_INDICES: list[int] = [
    0, 1, 4, 5, 6, 9, 10, 11, 12, 14, 15, 17, 18,
    20, 21, 22, 24, 25, 26, 30, 31,
]

MODELS_TO_EXPORT = [
    ("timenet_24x16", [24, 16]),
    ("timenet_64x32", [64, 32]),
    ("timenet_128x64", [128, 64]),
]


def main() -> None:
    data_dir = Path("training/data/time_telemetry")
    out_dir = Path("training/time_nn/artifacts")
    ckpt_dir = out_dir / "checkpoints"
    ckpt_dir.mkdir(parents=True, exist_ok=True)

    splits = load_dataset_splits(data_dir, seed=42)
    device = torch.device("cuda" if torch.cuda.is_available() else "cpu")
    print(f"[+] Training pure-Init 21-feature models on {device} ({splits.total_kept:,} records)...")

    parity_model = None
    for name, hidden in MODELS_TO_EXPORT:
        model, metrics, _ = train_single_model(
            splits,
            hidden_sizes=hidden,
            feature_indices=INIT_FEATURE_INDICES,
            epochs=50,
            batch_size=1024,
            lr=3e-3,
            seed=42,
            device=device,
        )
        ckpt_path = ckpt_dir / f"{name}_init21.pt"
        torch.save(
            {
                "state_dict": model.state_dict(),
                "in_features": model.in_features,
                "hidden_sizes": model.hidden_sizes,
                "out_features": model.out_features,
                "feature_indices": INIT_FEATURE_INDICES,
                "feature_names": [FEATURE_NAMES[i] for i in INIT_FEATURE_INDICES],
                "metrics": metrics,
            },
            ckpt_path,
        )
        bin_path = out_dir / f"{name}.bin"
        info = export_checkpoint_to_bin(ckpt_path, bin_path)
        print(
            f"  - {name:<15} val_loss={metrics['val_loss']:.5f} soft_r2={metrics['soft_r2']:.4f} "
            f"depth_mae={metrics['depth_mae_plies']:.3f}p bytes={info['bytes']:,} diff={info['max_abs_diff']:.2e}"
        )
        if name == "timenet_64x32":
            parity_model = model
            Path("networks").mkdir(parents=True, exist_ok=True)
            shutil.copy2(bin_path, Path("networks/timenet.bin"))
            print("[+] Copied timenet_64x32.bin -> networks/timenet.bin")

    # Export 10 real validation vectors + PyTorch outputs for C# unit-test parity verification
    assert parity_model is not None
    parity_model.eval()
    sample_x_full = splits.x_val[:10].astype(np.float32)
    sample_x_sub = sample_x_full[:, INIT_FEATURE_INDICES]
    with torch.no_grad():
        sample_y = parity_model(torch.from_numpy(sample_x_sub)).numpy()

    parity_payload = {
        "model": "timenet_64x32",
        "feature_indices": INIT_FEATURE_INDICES,
        "cases": [
            {
                "features_32": [round(float(v), 6) for v in sample_x_full[i]],
                "expected_output": [float(v) for v in sample_y[i]],
            }
            for i in range(len(sample_x_full))
        ],
    }
    parity_path = out_dir / "parity_vectors.json"
    parity_path.write_text(json.dumps(parity_payload, indent=2), encoding="utf-8")
    print(f"[+] Saved 10 C# parity test vectors to {parity_path}")


if __name__ == "__main__":
    main()
