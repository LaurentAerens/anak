"""Architecture sweep & Pareto frontier trainer for Anak Time Management NN."""

from __future__ import annotations

import argparse
import json
import math
import time
from pathlib import Path
from typing import Any

import numpy as np
import torch
import torch.nn.functional as F

from dataset import (
    FEATURE_NAMES,
    TimeDatasetSplits,
    generate_synthetic_telemetry,
    legacy_estimate_target_depth,
    load_dataset_splits,
)
from models import CANDIDATE_ARCHITECTURES, TimeManagementMLP, model_label


def weighted_huber_loss(
    pred: torch.Tensor,
    target: torch.Tensor,
    weight: torch.Tensor,
    depth_weight: float = 2.0,
) -> torch.Tensor:
    err = F.huber_loss(pred, target, reduction="none", delta=0.25)
    # Balance soft-ratio (0), hard-ratio (1), and depth (2)
    col_scale = torch.tensor([1.0, 0.75, depth_weight], device=pred.device, dtype=pred.dtype)
    per_sample = (err * col_scale).sum(dim=1)
    return (per_sample * weight).sum() / torch.clamp(weight.sum(), min=1e-6)


def r2_score(y_true: np.ndarray, y_pred: np.ndarray) -> float:
    ss_res = float(np.sum((y_true - y_pred) ** 2))
    ss_tot = float(np.sum((y_true - np.mean(y_true)) ** 2))
    if ss_tot < 1e-12:
        return 0.0
    return 1.0 - ss_res / ss_tot


def evaluate_predictions(
    pred: np.ndarray,
    splits: TimeDatasetSplits,
    w_val: np.ndarray,
    depth_weight: float = 2.0,
) -> dict[str, Any]:
    y_val = splits.y_val
    with torch.no_grad():
        val_loss = float(
            weighted_huber_loss(
                torch.from_numpy(pred),
                torch.from_numpy(y_val),
                torch.from_numpy(w_val),
                depth_weight=depth_weight,
            ).item()
        )

    soft_mae = float(np.mean(np.abs(pred[:, 0] - y_val[:, 0])))
    soft_r2 = r2_score(y_val[:, 0], pred[:, 0])
    hard_mae = float(np.mean(np.abs(pred[:, 1] - y_val[:, 1])))
    depth_pred_plies = pred[:, 2] * 30.0
    depth_true_plies = splits.val_actual_depth
    depth_mae = float(np.mean(np.abs(depth_pred_plies - depth_true_plies)))
    legacy_depth = legacy_estimate_target_depth(splits.val_legacy_soft_ms)
    legacy_depth_mae = float(np.mean(np.abs(legacy_depth - depth_true_plies)))

    # Per time-control breakdown
    per_tc: dict[str, dict[str, float]] = {}
    for tc in sorted(set(splits.val_tc_buckets.tolist())):
        mask = splits.val_tc_buckets == tc
        if not np.any(mask):
            continue
        per_tc[tc] = {
            "count": int(np.sum(mask)),
            "soft_mae": round(float(np.mean(np.abs(pred[mask, 0] - y_val[mask, 0]))), 5),
            "depth_mae_plies": round(float(np.mean(np.abs(depth_pred_plies[mask] - depth_true_plies[mask]))), 4),
            "legacy_depth_mae_plies": round(float(np.mean(np.abs(legacy_depth[mask] - depth_true_plies[mask]))), 4),
        }

    return {
        "val_loss": round(val_loss, 6),
        "soft_mae": round(soft_mae, 5),
        "soft_r2": round(soft_r2, 5),
        "hard_mae": round(hard_mae, 5),
        "depth_mae_plies": round(depth_mae, 4),
        "legacy_depth_mae_plies": round(legacy_depth_mae, 4),
        "per_tc": per_tc,
    }


def train_single_model(
    splits: TimeDatasetSplits,
    hidden_sizes: list[int],
    feature_indices: list[int] | None = None,
    epochs: int = 40,
    batch_size: int = 512,
    lr: float = 3e-3,
    weight_decay: float = 1e-4,
    depth_weight: float = 2.0,
    seed: int = 42,
    device: torch.device | None = None,
) -> tuple[TimeManagementMLP, dict[str, Any], np.ndarray]:
    torch.manual_seed(seed)
    np.random.seed(seed)
    if device is None:
        device = torch.device("cuda" if torch.cuda.is_available() else "cpu")

    if feature_indices is None:
        feature_indices = list(range(splits.x_train.shape[1]))

    x_tr = torch.from_numpy(splits.x_train[:, feature_indices]).to(device)
    y_tr = torch.from_numpy(splits.y_train).to(device)
    w_tr = torch.from_numpy(splits.w_train).to(device)
    x_va = torch.from_numpy(splits.x_val[:, feature_indices]).to(device)
    y_va = torch.from_numpy(splits.y_val).to(device)
    w_va = torch.from_numpy(splits.w_val).to(device)

    model = TimeManagementMLP(in_features=len(feature_indices), hidden_sizes=hidden_sizes, out_features=3).to(device)
    optimizer = torch.optim.AdamW(model.parameters(), lr=lr, weight_decay=weight_decay)
    scheduler = torch.optim.lr_scheduler.CosineAnnealingLR(optimizer, T_max=max(1, epochs))

    n_train = x_tr.shape[0]
    best_val_loss = float("inf")
    best_state = {k: v.detach().cpu().clone() for k, v in model.state_dict().items()}
    t0 = time.perf_counter()

    for _epoch in range(epochs):
        model.train()
        perm = torch.randperm(n_train, device=device)
        for start in range(0, n_train, batch_size):
            idx = perm[start : start + batch_size]
            pred = model(x_tr[idx])
            loss = weighted_huber_loss(pred, y_tr[idx], w_tr[idx], depth_weight=depth_weight)
            optimizer.zero_grad(set_to_none=True)
            loss.backward()
            optimizer.step()
        scheduler.step()

        model.eval()
        with torch.no_grad():
            val_pred = model(x_va)
            vloss = float(weighted_huber_loss(val_pred, y_va, w_va, depth_weight=depth_weight).item())
            if vloss < best_val_loss:
                best_val_loss = vloss
                best_state = {k: v.detach().cpu().clone() for k, v in model.state_dict().items()}

    train_seconds = round(time.perf_counter() - t0, 2)
    model.load_state_dict(best_state)
    model.eval()
    with torch.no_grad():
        val_pred_np = model(x_va).cpu().numpy()

    metrics = evaluate_predictions(val_pred_np, splits, splits.w_val, depth_weight=depth_weight)
    metrics.update(
        {
            "name": model_label(hidden_sizes),
            "hidden_sizes": list(hidden_sizes),
            "in_features": len(feature_indices),
            "feature_indices": list(feature_indices),
            "params": model.count_parameters(),
            "flops": model.estimate_flops(),
            "est_latency_ns": model.estimate_latency_ns(),
            "train_seconds": train_seconds,
        }
    )
    return model.cpu(), metrics, val_pred_np


def mark_pareto_frontier(results: list[dict[str, Any]]) -> list[dict[str, Any]]:
    ordered = sorted(results, key=lambda r: (r["params"], r["val_loss"]))
    best_loss = math.inf
    for r in ordered:
        if r["val_loss"] < best_loss - 1e-9:
            r["pareto"] = True
            best_loss = r["val_loss"]
        else:
            r["pareto"] = False
    return ordered


def print_summary_table(results: list[dict[str, Any]]) -> None:
    header = (
        f"{'Model':<14} {'Params':>7} {'FLOPs':>7} {'Lat(ns)':>8} "
        f"{'ValLoss':>9} {'SoftMAE':>8} {'SoftR2':>7} {'HardMAE':>8} {'DepthMAE':>9} {'Pareto':>7}"
    )
    print("\n" + header)
    print("-" * len(header))
    for r in results:
        mark = "*" if r.get("pareto") else ""
        print(
            f"{r['name']:<14} {r['params']:>7d} {r['flops']:>7d} {r['est_latency_ns']:>8.1f} "
            f"{r['val_loss']:>9.5f} {r['soft_mae']:>8.4f} {r['soft_r2']:>7.4f} "
            f"{r['hard_mae']:>8.4f} {r['depth_mae_plies']:>8.3f}p {mark:>7}"
        )
    if results:
        print(f"\nLegacy EstimateTargetDepth() MAE: {results[0]['legacy_depth_mae_plies']:.3f} plies")


def main() -> None:
    parser = argparse.ArgumentParser(description="Sweep Anak Time Management NN architectures.")
    parser.add_argument("--data", type=str, default="training/data/time_telemetry", help="Directory or .tbin path.")
    parser.add_argument("--out", type=str, default="training/time_nn/artifacts", help="Output directory.")
    parser.add_argument("--epochs", type=int, default=40)
    parser.add_argument("--batch-size", type=int, default=512)
    parser.add_argument("--lr", type=float, default=3e-3)
    parser.add_argument("--seed", type=int, default=42)
    parser.add_argument("--synthetic", action="store_true", help="Generate synthetic telemetry if testing pipeline.")
    parser.add_argument("--synthetic-count", type=int, default=10000)
    args = parser.parse_args()

    out_dir = Path(args.out)
    ckpt_dir = out_dir / "checkpoints"
    ckpt_dir.mkdir(parents=True, exist_ok=True)

    data_path = args.data
    if args.synthetic:
        print(f"[+] Generating {args.synthetic_count} synthetic telemetry records in {data_path}...")
        generate_synthetic_telemetry(data_path, num_records=args.synthetic_count, seed=args.seed)

    splits = load_dataset_splits(data_path, seed=args.seed)
    print(
        f"[+] Loaded {splits.total_kept:,} / {splits.total_raw:,} valid records "
        f"(train={len(splits.x_train):,}, val={len(splits.x_val):,}, features={splits.x_train.shape[1]})"
    )

    device = torch.device("cuda" if torch.cuda.is_available() else "cpu")
    print(f"[+] Training {len(CANDIDATE_ARCHITECTURES)} architectures on {device}...")

    results: list[dict[str, Any]] = []
    best_overall_loss = math.inf
    best_pred: np.ndarray | None = None
    best_name = ""

    for hidden in CANDIDATE_ARCHITECTURES:
        label = model_label(hidden)
        model, metrics, val_pred = train_single_model(
            splits,
            hidden_sizes=hidden,
            epochs=args.epochs,
            batch_size=args.batch_size,
            lr=args.lr,
            seed=args.seed,
            device=device,
        )
        ckpt_path = ckpt_dir / f"{label}.pt"
        torch.save(
            {
                "state_dict": model.state_dict(),
                "in_features": model.in_features,
                "hidden_sizes": model.hidden_sizes,
                "out_features": model.out_features,
                "feature_indices": metrics["feature_indices"],
                "feature_names": [FEATURE_NAMES[i] for i in metrics["feature_indices"]],
                "metrics": metrics,
            },
            ckpt_path,
        )
        metrics["checkpoint"] = str(ckpt_path)
        results.append(metrics)
        if metrics["val_loss"] < best_overall_loss:
            best_overall_loss = metrics["val_loss"]
            best_pred = val_pred
            best_name = label
        print(
            f"  - {label:<12} params={metrics['params']:>6d} val_loss={metrics['val_loss']:.5f} "
            f"soft_r2={metrics['soft_r2']:.4f} depth_mae={metrics['depth_mae_plies']:.3f}p ({metrics['train_seconds']:.1f}s)"
        )

    results = mark_pareto_frontier(results)
    print_summary_table(results)

    summary_path = out_dir / "sweep_results.json"
    summary_path.write_text(
        json.dumps(
            {
                "data_path": str(data_path),
                "total_raw": splits.total_raw,
                "total_kept": splits.total_kept,
                "train_count": int(len(splits.x_train)),
                "val_count": int(len(splits.x_val)),
                "best_model": best_name,
                "results": results,
            },
            indent=2,
        ),
        encoding="utf-8",
    )

    if best_pred is not None:
        np.savez_compressed(
            out_dir / "best_val_predictions.npz",
            pred=best_pred,
            target=splits.y_val,
            tc_buckets=splits.val_tc_buckets,
            legacy_soft_ms=splits.val_legacy_soft_ms,
            actual_depth=splits.val_actual_depth,
            actual_ms=splits.val_actual_ms,
        )

    print(f"[+] Saved sweep results to {summary_path}")


if __name__ == "__main__":
    main()
