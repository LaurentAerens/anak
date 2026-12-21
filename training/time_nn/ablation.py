"""Permutation feature importance and greedy backward elimination for Anak Time Management NN."""

from __future__ import annotations

import argparse
import json
from pathlib import Path

import numpy as np
import torch

from dataset import FEATURE_GROUPS, FEATURE_NAMES, load_dataset_splits
from models import TimeManagementMLP
from train_sweep import train_single_model, weighted_huber_loss


def compute_val_loss(
    model: TimeManagementMLP,
    x_val: np.ndarray,
    y_val: np.ndarray,
    w_val: np.ndarray,
    device: torch.device,
) -> float:
    model.eval()
    with torch.no_grad():
        pred = model(torch.from_numpy(x_val).to(device))
        return float(
            weighted_huber_loss(
                pred,
                torch.from_numpy(y_val).to(device),
                torch.from_numpy(w_val).to(device),
            ).item()
        )


def main() -> None:
    parser = argparse.ArgumentParser(description="Feature importance & greedy backward elimination.")
    parser.add_argument("--data", type=str, default="training/data/time_telemetry")
    parser.add_argument("--checkpoint", type=str, default="", help="Defaults to best model from sweep_results.json")
    parser.add_argument("--artifacts", type=str, default="training/time_nn/artifacts")
    parser.add_argument("--tolerance-pct", type=float, default=0.5, help="Allowed val-loss degradation %% from baseline.")
    parser.add_argument("--retrain-epochs", type=int, default=20)
    parser.add_argument("--seed", type=int, default=42)
    args = parser.parse_args()

    artifacts = Path(args.artifacts)
    ckpt_path = Path(args.checkpoint) if args.checkpoint else None
    if ckpt_path is None:
        sweep = json.loads((artifacts / "sweep_results.json").read_text(encoding="utf-8"))
        best_name = sweep["best_model"]
        ckpt_path = artifacts / "checkpoints" / f"{best_name}.pt"

    ckpt = torch.load(ckpt_path, map_location="cpu", weights_only=False)
    hidden_sizes: list[int] = list(ckpt["hidden_sizes"])
    feature_indices: list[int] = list(ckpt["feature_indices"])

    device = torch.device("cuda" if torch.cuda.is_available() else "cpu")
    splits = load_dataset_splits(args.data, seed=args.seed)

    model = TimeManagementMLP(len(feature_indices), hidden_sizes, ckpt["out_features"]).to(device)
    model.load_state_dict(ckpt["state_dict"])

    base_x_val = splits.x_val[:, feature_indices]
    base_loss = compute_val_loss(model, base_x_val, splits.y_val, splits.w_val, device)
    print(f"[+] Baseline ({ckpt_path.stem}): val_loss={base_loss:.6f} with {len(feature_indices)} features")

    # 1. Permutation Feature Importance
    rng = np.random.default_rng(args.seed)
    importances: list[dict[str, object]] = []
    for pos, feat_idx in enumerate(feature_indices):
        perm_x = base_x_val.copy()
        perm_x[:, pos] = rng.permutation(perm_x[:, pos])
        perm_loss = compute_val_loss(model, perm_x, splits.y_val, splits.w_val, device)
        delta = perm_loss - base_loss
        name = FEATURE_NAMES[feat_idx]
        importances.append(
            {
                "index": feat_idx,
                "name": name,
                "group": FEATURE_GROUPS[name],
                "delta_val_loss": round(delta, 6),
                "pct_change": round(100.0 * delta / max(base_loss, 1e-8), 3),
            }
        )

    importances.sort(key=lambda r: float(r["delta_val_loss"]), reverse=True)
    print("\nTop Permutation Feature Importances (Delta Val Loss):")
    for row in importances[:12]:
        print(f"  [{row['index']:>2}] {row['name']:<28} ({row['group']:<7}) +{row['delta_val_loss']:.6f} ({row['pct_change']:+.2f}%)")

    # 2. Greedy Backward Feature Elimination (fast: drops in ascending permutation-importance order, re-trains)
    max_allowed_loss = base_loss * (1.0 + args.tolerance_pct / 100.0)
    active = list(feature_indices)
    drop_order = [int(r["index"]) for r in reversed(importances)]

    elimination_curve: list[dict[str, object]] = [
        {
            "num_features": len(active),
            "dropped_index": None,
            "dropped_name": None,
            "val_loss": round(base_loss, 6),
            "kept": True,
        }
    ]
    best_pruned_model = model.cpu()
    best_pruned_indices = list(active)
    best_pruned_metrics = dict(ckpt["metrics"])

    print(f"\n[+] Running backward elimination (tolerance=+{args.tolerance_pct:.2f}%, ceiling={max_allowed_loss:.6f})...")
    for cand_drop in drop_order:
        if len(active) <= 4:
            break
        trial = [i for i in active if i != cand_drop]
        t_model, t_metrics, _ = train_single_model(
            splits,
            hidden_sizes=hidden_sizes,
            feature_indices=trial,
            epochs=args.retrain_epochs,
            seed=args.seed,
            device=device,
        )
        t_loss = float(t_metrics["val_loss"])
        within_tol = t_loss <= max_allowed_loss
        elimination_curve.append(
            {
                "num_features": len(trial),
                "dropped_index": cand_drop,
                "dropped_name": FEATURE_NAMES[cand_drop],
                "val_loss": round(t_loss, 6),
                "kept": within_tol,
            }
        )
        status = "DROP" if within_tol else "STOP"
        print(f"  {status} drop [{cand_drop:>2}] {FEATURE_NAMES[cand_drop]:<28} -> {len(trial):>2} feats, val_loss={t_loss:.6f}")
        if within_tol:
            active = trial
            best_pruned_model = t_model
            best_pruned_indices = list(active)
            best_pruned_metrics = t_metrics
        else:
            break

    pruned_ckpt = artifacts / "checkpoints" / "pruned_best.pt"
    torch.save(
        {
            "state_dict": best_pruned_model.state_dict(),
            "in_features": best_pruned_model.in_features,
            "hidden_sizes": best_pruned_model.hidden_sizes,
            "out_features": best_pruned_model.out_features,
            "feature_indices": best_pruned_indices,
            "feature_names": [FEATURE_NAMES[i] for i in best_pruned_indices],
            "metrics": best_pruned_metrics,
        },
        pruned_ckpt,
    )

    out_json = artifacts / "ablation_results.json"
    out_json.write_text(
        json.dumps(
            {
                "source_checkpoint": str(ckpt_path),
                "baseline_val_loss": round(base_loss, 6),
                "tolerance_pct": args.tolerance_pct,
                "active_feature_indices": best_pruned_indices,
                "active_feature_names": [FEATURE_NAMES[i] for i in best_pruned_indices],
                "pruned_checkpoint": str(pruned_ckpt),
                "pruned_val_loss": round(float(best_pruned_metrics["val_loss"]), 6),
                "permutation_importances": importances,
                "elimination_curve": elimination_curve,
            },
            indent=2,
        ),
        encoding="utf-8",
    )
    print(f"[+] Pruned from {len(feature_indices)} -> {len(best_pruned_indices)} features. Saved {out_json}")


if __name__ == "__main__":
    main()
