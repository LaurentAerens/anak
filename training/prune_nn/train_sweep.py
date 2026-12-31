"""Stage 2: Multi-size scalar sweep, calibration, feature attribution & pruning for PruneNet.

Trains Tiny (16), Small (24x16), Medium (48x24), and Large (64x32) SCReLU+Skip MLPs on
Stage 1 telemetry, evaluates exact % of total subtree nodes saved at 99.0% / 99.5% / 99.9%
precision on natural Val, and runs permutation importance + dead-feature pruning.
"""

from __future__ import annotations

import argparse
import json
import time
from pathlib import Path

import numpy as np
import torch
import torch.nn as nn
import torch.nn.functional as F

from dataset import FEATURE_NAMES, NUM_FEATURES, load_split_records, summarize_split


class SCReLU(nn.Module):
    def forward(self, x: torch.Tensor) -> torch.Tensor:
        return torch.clamp(x, 0.0, 1.0).square()


class PruneMLP(nn.Module):
    """SCReLU MLP with optional linear skip connection, outputting [logit_fh, logit_fl]."""

    def __init__(self, in_dim: int, hidden_dims: list[int], use_skip: bool = True) -> None:
        super().__init__()
        self.in_dim = in_dim
        self.hidden_dims = list(hidden_dims)
        self.use_skip = use_skip

        layers: list[nn.Module] = []
        prev = in_dim
        for h in hidden_dims:
            layers.append(nn.Linear(prev, h))
            layers.append(SCReLU())
            prev = h
        layers.append(nn.Linear(prev, 2))
        self.net = nn.Sequential(*layers)
        self.skip = nn.Linear(in_dim, 2) if use_skip else None

    def forward(self, x: torch.Tensor) -> torch.Tensor:
        out = self.net(x)
        if self.skip is not None:
            out = out + self.skip(x)
        return out

    def count_macs(self) -> int:
        macs = 0
        prev = self.in_dim
        for h in self.hidden_dims:
            macs += prev * h
            prev = h
        macs += prev * 2
        if self.skip is not None:
            macs += self.in_dim * 2
        return macs


def compute_node_savings_at_precision(
    probs: np.ndarray,
    y_true: np.ndarray,
    subtree_nodes: np.ndarray,
    target_precisions: tuple[float, ...] = (0.990, 0.995, 0.999),
) -> dict[str, dict[str, float]]:
    """Exact offline Go/No-Go metric: at precision >= P, what % of total subtree nodes can we cut?"""
    order = np.argsort(-probs)
    y_sorted = y_true[order].astype(np.int64)
    p_sorted = probs[order]
    n_sorted = subtree_nodes[order].astype(np.float64)

    cum_tp = np.cumsum(y_sorted)
    cum_total = np.arange(1, len(y_sorted) + 1, dtype=np.float64)
    prec = cum_tp / cum_total
    cum_nodes = np.cumsum(n_sorted)
    total_nodes = float(np.sum(n_sorted))

    out: dict[str, dict[str, float]] = {}
    for target in target_precisions:
        # Find the largest prefix whose cumulative precision >= target (require >= 50 samples)
        valid = np.where((prec >= target) & (cum_total >= 50))[0]
        if len(valid) == 0:
            out[f"{target:.3f}"] = {"thresh": 1.0, "nodes_saved_pct": 0.0, "coverage_pct": 0.0, "fp": 0}
        else:
            idx = int(valid[-1])
            fp = int(cum_total[idx] - cum_tp[idx])
            out[f"{target:.3f}"] = {
                "thresh": float(p_sorted[idx]),
                "nodes_saved_pct": float(100.0 * cum_nodes[idx] / max(total_nodes, 1.0)),
                "coverage_pct": float(100.0 * (idx + 1) / len(y_sorted)),
                "fp": fp,
            }
    return out


def evaluate_model(
    model: nn.Module,
    X_val: torch.Tensor,
    y_fh_val: np.ndarray,
    y_fl_val: np.ndarray,
    sub_val: np.ndarray,
    depth_val: np.ndarray,
    device: torch.device,
    min_depth: int = 6,
) -> dict:
    model.eval()
    logits_list: list[np.ndarray] = []
    bs = 65536
    with torch.no_grad():
        for i in range(0, len(X_val), bs):
            xb = X_val[i : i + bs].to(device, non_blocking=True)
            logits_list.append(model(xb).cpu().numpy())
    logits = np.concatenate(logits_list, axis=0)
    probs = 1.0 / (1.0 + np.exp(-np.clip(logits, -20.0, 20.0)))

    mask = depth_val >= min_depth
    p_fh = probs[mask, 0]
    p_fl = probs[mask, 1]
    y_fh = y_fh_val[mask]
    y_fl = y_fl_val[mask]
    sub = sub_val[mask]

    fh_res = compute_node_savings_at_precision(p_fh, y_fh, sub)
    fl_res = compute_node_savings_at_precision(p_fl, y_fl, sub)

    # Combined: cut if either FH or FL exceeds its threshold (disjoint at high confidence)
    comb: dict[str, dict[str, float]] = {}
    total_nodes = float(np.sum(sub))
    for k in ("0.990", "0.995", "0.999"):
        t_fh = fh_res[k]["thresh"]
        t_fl = fl_res[k]["thresh"]
        cut_fh = p_fh >= t_fh
        cut_fl = (p_fl >= t_fl) & (~cut_fh)
        cut_any = cut_fh | cut_fl
        correct = (cut_fh & (y_fh == 1)) | (cut_fl & (y_fl == 1))
        n_cut = int(np.sum(cut_any))
        n_ok = int(np.sum(correct))
        comb[k] = {
            "nodes_saved_pct": float(100.0 * np.sum(sub[cut_any]) / max(total_nodes, 1.0)),
            "coverage_pct": float(100.0 * n_cut / max(len(sub), 1)),
            "actual_prec": float(n_ok / max(n_cut, 1)),
            "fp": n_cut - n_ok,
        }

    # Natural weighted BCE on d>=min_depth
    eps = 1e-6
    bce_fh = -(y_fh * np.log(np.clip(p_fh, eps, 1 - eps)) + (1 - y_fh) * np.log(np.clip(1 - p_fh, eps, 1 - eps)))
    bce_fl = -(y_fl * np.log(np.clip(p_fl, eps, 1 - eps)) + (1 - y_fl) * np.log(np.clip(1 - p_fl, eps, 1 - eps)))
    w_sub = np.log1p(sub.astype(np.float64))
    wbce = float(np.sum(w_sub * (bce_fh + bce_fl)) / (2.0 * np.sum(w_sub)))

    return {
        "wbce": wbce,
        "fh": fh_res,
        "fl": fl_res,
        "combined": comb,
        "probs_all": probs,
    }


def train_one(
    name: str,
    hidden_dims: list[int],
    X_train: torch.Tensor,
    y_train: torch.Tensor,
    w_train: torch.Tensor,
    X_val: torch.Tensor,
    y_fh_val: np.ndarray,
    y_fl_val: np.ndarray,
    sub_val: np.ndarray,
    depth_val: np.ndarray,
    device: torch.device,
    epochs: int = 12,
    batch_size: int = 8192,
    lr: float = 3e-3,
    fp_weight: float = 10.0,
    seed: int = 42,
) -> tuple[PruneMLP, dict]:
    torch.manual_seed(seed)
    model = PruneMLP(X_train.shape[1], hidden_dims, use_skip=True).to(device)
    opt = torch.optim.AdamW(model.parameters(), lr=lr, weight_decay=1e-4)
    sched = torch.optim.lr_scheduler.CosineAnnealingLR(opt, T_max=epochs)

    n = len(X_train)
    t0 = time.perf_counter()
    best_score = -1.0
    best_state = None
    best_metrics: dict = {}

    # Pre-move training tensors to GPU (1.3M * 28 * 4B = ~145 MB — fits easily in 4090 VRAM!)
    X_tr_g = X_train.to(device)
    y_tr_g = y_train.to(device)
    w_tr_g = w_train.to(device)

    for ep in range(epochs):
        model.train()
        perm = torch.randperm(n, device=device)
        for i in range(0, n, batch_size):
            idx = perm[i : i + batch_size]
            xb = X_tr_g[idx]
            yb = y_tr_g[idx]
            wb = w_tr_g[idx]

            logits = model(xb)
            bce = F.binary_cross_entropy_with_logits(logits, yb, reduction="none")
            # Asymmetric penalty: false positives (y == 0) weighted by fp_weight
            asym = torch.where(yb < 0.5, torch.full_like(bce, fp_weight), torch.ones_like(bce))
            loss = (bce * asym * wb.unsqueeze(1)).mean()

            opt.zero_grad(set_to_none=True)
            loss.backward()
            opt.step()
        sched.step()

        if ep in (epochs // 2, epochs - 1):
            m = evaluate_model(model, X_val, y_fh_val, y_fl_val, sub_val, depth_val, device, min_depth=6)
            s995 = m["combined"]["0.995"]["nodes_saved_pct"]
            if s995 > best_score:
                best_score = s995
                best_state = {k: v.detach().cpu().clone() for k, v in model.state_dict().items()}
                best_metrics = {k: v for k, v in m.items() if k != "probs_all"}

    if best_state is not None:
        model.load_state_dict(best_state)
    elapsed = time.perf_counter() - t0
    best_metrics["train_secs"] = elapsed
    best_metrics["macs"] = model.count_macs()
    best_metrics["name"] = name
    best_metrics["hidden_dims"] = hidden_dims
    return model, best_metrics


def run_feature_attribution(
    model: PruneMLP,
    X_val: torch.Tensor,
    y_fh_val: np.ndarray,
    y_fl_val: np.ndarray,
    sub_val: np.ndarray,
    depth_val: np.ndarray,
    device: torch.device,
) -> list[dict]:
    """Permutation importance + input L2 weight norm for every scalar feature."""
    base = evaluate_model(model, X_val, y_fh_val, y_fl_val, sub_val, depth_val, device, min_depth=6)
    base_wbce = base["wbce"]
    base_s995 = base["combined"]["0.995"]["nodes_saved_pct"]

    # Input L2 weight norms (first hidden layer + skip)
    w0 = model.net[0].weight.detach().cpu().numpy()  # [H, F]
    l2_norms = np.linalg.norm(w0, axis=0)
    if model.skip is not None:
        ws = model.skip.weight.detach().cpu().numpy()
        l2_norms = np.sqrt(l2_norms**2 + np.sum(ws**2, axis=0))

    rng = np.random.default_rng(123)
    perm_idx = torch.from_numpy(rng.permutation(len(X_val)))
    results: list[dict] = []

    for f_idx, fname in enumerate(FEATURE_NAMES):
        X_perm = X_val.clone()
        X_perm[:, f_idx] = X_val[perm_idx, f_idx]
        m = evaluate_model(model, X_perm, y_fh_val, y_fl_val, sub_val, depth_val, device, min_depth=6)
        delta_wbce = m["wbce"] - base_wbce
        delta_s995 = base_s995 - m["combined"]["0.995"]["nodes_saved_pct"]
        results.append(
            {
                "idx": f_idx,
                "name": fname,
                "delta_wbce": float(delta_wbce),
                "delta_s995_pct": float(delta_s995),
                "l2_norm": float(l2_norms[f_idx]),
            }
        )

    results.sort(key=lambda r: r["delta_s995_pct"], reverse=True)
    return results


def main() -> None:
    parser = argparse.ArgumentParser(description="Stage 2 PruneNet multi-size scalar sweep + feature attribution.")
    parser.add_argument("--data-dir", type=Path, default=Path("training/data/prune_telemetry_v1"))
    parser.add_argument("--out-dir", type=Path, default=Path("training/prune_nn/artifacts"))
    parser.add_argument("--epochs", type=int, default=12)
    parser.add_argument("--fp-weight", type=float, default=10.0)
    args = parser.parse_args()

    device = torch.device("cuda" if torch.cuda.is_available() else "cpu")
    print(f"Device: {device}")

    train_rec = load_split_records(args.data_dir / "train")
    val_rec = load_split_records(args.data_dir / "val")
    print(summarize_split("train", train_rec))
    print(summarize_split("val", val_rec))

    X_train = torch.from_numpy(np.array(train_rec["features"], dtype=np.float32, copy=True))
    y_train = torch.from_numpy(
        np.stack(
            [
                (train_rec["outcome"] == 1).astype(np.float32),
                (train_rec["outcome"] == 0).astype(np.float32),
            ],
            axis=1,
        )
    )
    # Importance weight * log1p(subtree_nodes), normalized to mean 1.0
    inv_p = 1.0 / np.clip(train_rec["sample_prob"].astype(np.float32), 0.05, 1.0)
    w_raw = inv_p * np.log1p(np.maximum(train_rec["subtree_nodes"].astype(np.float32), 0.0))
    w_train = torch.from_numpy(w_raw / np.mean(w_raw))

    X_val = torch.from_numpy(np.array(val_rec["features"], dtype=np.float32, copy=True))
    y_fh_val = (val_rec["outcome"] == 1).astype(np.int32)
    y_fl_val = (val_rec["outcome"] == 0).astype(np.int32)
    sub_val = val_rec["subtree_nodes"].astype(np.int64)
    depth_val = val_rec["depth"].astype(np.int32)

    # Naive heuristic baseline (eval_minus_beta alone)
    mask6 = depth_val >= 6
    emb = val_rec["features"][mask6, 0]
    base_fh = compute_node_savings_at_precision(emb, y_fh_val[mask6], sub_val[mask6])
    base_fl = compute_node_savings_at_precision(-emb, y_fl_val[mask6], sub_val[mask6])
    print(
        f"\n[Baseline: eval_minus_beta only (d>=6)] "
        f"FH@99.5%={base_fh['0.995']['nodes_saved_pct']:.2f}% | "
        f"FL@99.5%={base_fl['0.995']['nodes_saved_pct']:.2f}%"
    )

    configs: list[tuple[str, list[int]]] = [
        ("tiny_16", [16]),
        ("small_24x16", [24, 16]),
        ("medium_48x24", [48, 24]),
        ("large_64x32", [64, 32]),
    ]

    args.out_dir.mkdir(parents=True, exist_ok=True)
    all_results: list[dict] = []
    best_model: PruneMLP | None = None
    best_s995 = -1.0

    print("\n=== Multi-Size Scalar Model Sweep (Val d>=6) ===")
    print(f"{'Model':<14} {'MACs':>6} {'wBCE':>7} {'@99.0%':>8} {'@99.5%':>8} {'@99.9%':>8} {'FH@99.5':>8} {'FL@99.5':>8} {'Time':>6}")
    for name, hdims in configs:
        model, metrics = train_one(
            name,
            hdims,
            X_train,
            y_train,
            w_train,
            X_val,
            y_fh_val,
            y_fl_val,
            sub_val,
            depth_val,
            device,
            epochs=args.epochs,
            fp_weight=args.fp_weight,
        )
        all_results.append(metrics)
        c = metrics["combined"]
        print(
            f"{name:<14} {metrics['macs']:>6d} {metrics['wbce']:>7.4f} "
            f"{c['0.990']['nodes_saved_pct']:>7.2f}% {c['0.995']['nodes_saved_pct']:>7.2f}% {c['0.999']['nodes_saved_pct']:>7.2f}% "
            f"{metrics['fh']['0.995']['nodes_saved_pct']:>7.2f}% {metrics['fl']['0.995']['nodes_saved_pct']:>7.2f}% "
            f"{metrics['train_secs']:>5.1f}s"
        )
        torch.save(
            {"state_dict": model.state_dict(), "in_dim": NUM_FEATURES, "hidden_dims": hdims},
            args.out_dir / f"{name}.pt",
        )
        if c["0.995"]["nodes_saved_pct"] > best_s995:
            best_s995 = c["0.995"]["nodes_saved_pct"]
            best_model = model

    assert best_model is not None
    print("\n=== Feature Attribution (Permutation Importance on Best Scalar Model, Val d>=6) ===")
    attr = run_feature_attribution(best_model, X_val, y_fh_val, y_fl_val, sub_val, depth_val, device)
    print(f"{'Idx':>3} {'Feature':<22} {'dNodes@99.5':>12} {'dWBCE':>9} {'L2Norm':>8}")
    for row in attr:
        print(
            f"{row['idx']:>3d} {row['name']:<22} {row['delta_s995_pct']:>+11.2f}% "
            f"{row['delta_wbce']:>+9.5f} {row['l2_norm']:>8.3f}"
        )

    # Identify dead/low-impact features (< 0.10% nodes-saved delta AND < 0.0005 dWBCE)
    keep_idx = sorted(
        [r["idx"] for r in attr if (r["delta_s995_pct"] >= 0.10 or r["delta_wbce"] >= 0.0005)]
    )
    dropped = [FEATURE_NAMES[i] for i in range(NUM_FEATURES) if i not in keep_idx]
    print(f"\nKept {len(keep_idx)}/{NUM_FEATURES} features; Dropped ({len(dropped)}): {dropped}")

    # Retrain Small & Medium on pruned feature set to confirm zero loss
    pruned_results: list[dict] = []
    if 0 < len(keep_idx) < NUM_FEATURES:
        X_tr_p = X_train[:, keep_idx]
        X_va_p = X_val[:, keep_idx]
        print(f"\n=== Pruned-Feature Retrain ({len(keep_idx)} features, Val d>=6) ===")
        for name, hdims in [("small_24x16_pruned", [24, 16]), ("medium_48x24_pruned", [48, 24])]:
            pm, pmet = train_one(
                name,
                hdims,
                X_tr_p,
                y_train,
                w_train,
                X_va_p,
                y_fh_val,
                y_fl_val,
                sub_val,
                depth_val,
                device,
                epochs=args.epochs,
                fp_weight=args.fp_weight,
            )
            pmet["keep_idx"] = keep_idx
            pruned_results.append(pmet)
            c = pmet["combined"]
            print(
                f"{name:<20} {pmet['macs']:>6d} {pmet['wbce']:>7.4f} "
                f"@99.0%={c['0.990']['nodes_saved_pct']:.2f}% "
                f"@99.5%={c['0.995']['nodes_saved_pct']:.2f}% "
                f"@99.9%={c['0.999']['nodes_saved_pct']:.2f}%"
            )

    summary = {
        "scalar_sweep": all_results,
        "feature_attribution": attr,
        "keep_idx": keep_idx,
        "dropped_features": dropped,
        "pruned_sweep": pruned_results,
    }
    (args.out_dir / "stage2_scalar_sweep.json").write_text(json.dumps(summary, indent=2), encoding="utf-8")
    print(f"\nSaved results to {args.out_dir / 'stage2_scalar_sweep.json'}")


if __name__ == "__main__":
    main()
