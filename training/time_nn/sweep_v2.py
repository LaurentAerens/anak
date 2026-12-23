"""Architecture & size Pareto sweep for TimeNet v2 and StopNet v2.

Sweeps:
  - Width/depth grids (Linear -> 128x64x32 for TimeNet, Linear -> 64x32x16 for StopNet)
  - Activations: ClippedReLU(0,1), SCReLU(clamp(0,1)^2), HardSwish
  - Topologies: Plain MLP, Linear-Skip MLP (W_skip*x + MLP(x)), Split-Head Trunk

Evaluates on strict block/search-grouped splits and outputs a JSON Pareto table ranking
offline accuracy vs parameter count and estimated binary size (KB).
"""

from __future__ import annotations

import argparse
import json
import math
import time
from pathlib import Path

import numpy as np
import torch
import torch.nn as nn
import torch.nn.functional as F

from train_stopnet import build_search_groups, extract_node_log_ratio, load_shards, roc_auc_numpy
from train_v2 import V2_FEATURE_INDICES, build_v2_targets, load_v2_records


class ClippedReLU(nn.Module):
    def forward(self, x: torch.Tensor) -> torch.Tensor:
        return torch.clamp(x, 0.0, 1.0)


class SCReLU(nn.Module):
    def forward(self, x: torch.Tensor) -> torch.Tensor:
        c = torch.clamp(x, 0.0, 1.0)
        return c * c


def make_activation(name: str) -> nn.Module:
    if name == "crelu":
        return ClippedReLU()
    if name == "screlu":
        return SCReLU()
    if name == "hardswish":
        return nn.Hardswish()
    raise ValueError(f"Unknown activation: {name}")


class FlexibleNet(nn.Module):
    def __init__(
        self,
        in_features: int,
        hidden_sizes: tuple[int, ...],
        out_features: int,
        activation: str = "crelu",
        topology: str = "mlp",
    ) -> None:
        super().__init__()
        self.topology = topology
        self.out_features = out_features
        self.skip = nn.Linear(in_features, out_features) if topology == "linear_skip" else None

        if topology == "split_head" and len(hidden_sizes) >= 1:
            trunk_sizes = [in_features, *hidden_sizes]
            layers: list[nn.Module] = []
            for i in range(len(trunk_sizes) - 1):
                layers.append(nn.Linear(trunk_sizes[i], trunk_sizes[i + 1]))
                layers.append(make_activation(activation))
            self.trunk = nn.Sequential(*layers)
            half = max(1, out_features // 2)
            self.head_a = nn.Sequential(nn.Linear(hidden_sizes[-1], max(8, hidden_sizes[-1] // 2)), make_activation(activation), nn.Linear(max(8, hidden_sizes[-1] // 2), half))
            self.head_b = nn.Sequential(nn.Linear(hidden_sizes[-1], max(8, hidden_sizes[-1] // 2)), make_activation(activation), nn.Linear(max(8, hidden_sizes[-1] // 2), out_features - half))
        else:
            sizes = [in_features, *hidden_sizes, out_features]
            layers = []
            for i in range(len(sizes) - 1):
                layers.append(nn.Linear(sizes[i], sizes[i + 1]))
                if i < len(sizes) - 2:
                    layers.append(make_activation(activation))
            self.trunk = nn.Sequential(*layers)
            self.head_a = None
            self.head_b = None

    def forward(self, x: torch.Tensor) -> torch.Tensor:
        if self.topology == "split_head" and self.head_a is not None and self.head_b is not None:
            h = self.trunk(x)
            return torch.cat([self.head_a(h), self.head_b(h)], dim=1)
        out = self.trunk(x)
        if self.skip is not None:
            out = out + self.skip(x)
        return out


def count_params(model: nn.Module) -> int:
    return sum(p.numel() for p in model.parameters())


def sweep_stopnet(args: argparse.Namespace, device: torch.device) -> list[dict]:
    data = load_shards(args.stop_data)
    X = data["features"].astype(np.float32)
    y_chg = data["changed_deeper"].astype(np.float32)
    y_hn, y_ratio = extract_node_log_ratio(data)
    sids = build_search_groups(data)
    n_s = int(sids[-1]) + 1
    rng = np.random.default_rng(args.seed)
    shuf = rng.permutation(n_s)
    vmask = np.zeros(n_s, dtype=bool)
    vmask[shuf[: max(1, int(n_s * 0.1))]] = True
    is_val = vmask[sids]

    x_tr = torch.from_numpy(X[~is_val]).to(device)
    yc_tr = torch.from_numpy(y_chg[~is_val]).to(device)
    hn_tr = torch.from_numpy(y_hn[~is_val]).to(device)
    yr_tr = torch.from_numpy(y_ratio[~is_val]).to(device)

    x_va = torch.from_numpy(X[is_val]).to(device)
    yc_va = y_chg[is_val]
    hn_va = y_hn[is_val] > 0.5
    yr_va = y_ratio[is_val]
    high_ms = is_val & (data["iter_ms"] >= 20)
    hn_hi = hn_va & (data["iter_ms"][is_val] >= 20)

    configs = [
        ("Linear", (), "crelu", "mlp"),
        ("16x8-crelu", (16, 8), "crelu", "mlp"),
        ("24x16-crelu", (24, 16), "crelu", "mlp"),
        ("32x16-crelu", (32, 16), "crelu", "mlp"),
        ("32x16-screlu", (32, 16), "screlu", "mlp"),
        ("32x16-skip-screlu", (32, 16), "screlu", "linear_skip"),
        ("32x16-split-screlu", (32, 16), "screlu", "split_head"),
        ("48x24-screlu", (48, 24), "screlu", "mlp"),
        ("64x32-crelu", (64, 32), "crelu", "mlp"),
        ("64x32-screlu", (64, 32), "screlu", "mlp"),
        ("64x32x16-screlu", (64, 32, 16), "screlu", "mlp"),
    ]

    results: list[dict] = []
    bce = nn.BCEWithLogitsLoss()
    huber = nn.SmoothL1Loss(reduction="none")

    for name, hidden, act, topo in configs:
        torch.manual_seed(args.seed)
        model = FlexibleNet(18, hidden, 2, activation=act, topology=topo).to(device)
        opt = torch.optim.AdamW(model.parameters(), lr=3e-3, weight_decay=1e-4)
        sched = torch.optim.lr_scheduler.CosineAnnealingLR(opt, T_max=args.epochs)
        t0 = time.perf_counter()
        best_r2 = -1e9
        best_row: dict = {}

        for ep in range(args.epochs):
            model.train()
            perm = torch.randperm(x_tr.shape[0], device=device)
            for st in range(0, x_tr.shape[0], args.batch_size):
                idx = perm[st : st + args.batch_size]
                out = model(x_tr[idx])
                lc = bce(out[:, 0], yc_tr[idx])
                msum = hn_tr[idx].sum().clamp(min=1.0)
                lr_loss = (huber(out[:, 1], yr_tr[idx]) * hn_tr[idx]).sum() / msum
                loss = lc + 0.5 * lr_loss
                opt.zero_grad(set_to_none=True)
                loss.backward()
                opt.step()
            sched.step()

            if (ep + 1) % 5 == 0 or ep + 1 == args.epochs:
                model.eval()
                with torch.no_grad():
                    vo = model(x_va).cpu().numpy()
                probs = 1.0 / (1.0 + np.exp(-np.clip(vo[:, 0], -20, 20)))
                auc = roc_auc_numpy(yc_va, probs)
                rp, rt = vo[hn_va, 1], yr_va[hn_va]
                r2 = float(1.0 - np.sum((rp - rt) ** 2) / (np.sum((rt - rt.mean()) ** 2) + 1e-9))
                mae = float(np.abs(rp - rt).mean())
                r2_hi = 0.0
                if hn_hi.any():
                    rph, rth = vo[hn_hi, 1], yr_va[hn_hi]
                    r2_hi = float(1.0 - np.sum((rph - rth) ** 2) / (np.sum((rth - rth.mean()) ** 2) + 1e-9))
                if r2 > best_r2:
                    best_r2 = r2
                    params = count_params(model)
                    best_row = {
                        "net": "stopnet",
                        "name": name,
                        "params": params,
                        "size_kb": round(params * 4 / 1024.0, 2),
                        "chg_auc": round(auc, 4),
                        "node_r2": round(r2, 4),
                        "node_mae": round(mae, 4),
                        "node_r2_20ms": round(r2_hi, 4),
                        "train_s": round(time.perf_counter() - t0, 1),
                    }
        print(f"[StopNet] {name:20s} | {best_row['params']:6d}p ({best_row['size_kb']:5.1f}KB) | AUC={best_row['chg_auc']:.4f} | node_R2={best_row['node_r2']:.4f} | R2>=20ms={best_row['node_r2_20ms']:.4f}")
        results.append(best_row)
    return results


def sweep_timenet(args: argparse.Namespace, device: torch.device) -> list[dict]:
    raw = load_v2_records(Path(args.time_data))
    recs = raw[(raw["legacy_soft_limit_ms"] > 0) & (raw["actual_completed_depth"] > 0)]
    x_all = np.nan_to_num(recs["features"].astype(np.float32), nan=0.0, posinf=1.0, neginf=-1.0)
    x = x_all[:, V2_FEATURE_INDICES]
    y, w = build_v2_targets(recs)

    block_size = 128
    n_blocks = max(1, math.ceil(len(recs) / block_size))
    rng = np.random.default_rng(args.seed)
    bids = np.arange(n_blocks)
    rng.shuffle(bids)
    val_set = set(bids[: max(1, int(round(n_blocks * 0.15)))].tolist())
    is_val = np.array([(i // block_size) in val_set for i in range(len(recs))], dtype=bool)

    x_tr = torch.from_numpy(x[~is_val]).to(device)
    y_tr = torch.from_numpy(y[~is_val]).to(device)
    w_tr = torch.from_numpy(w[~is_val]).to(device)
    x_va = torch.from_numpy(x[is_val]).to(device)
    y_va = y[is_val]
    col_scale = torch.tensor([1.0, 0.75, 2.0, 1.0, 0.5, 0.75], device=device)

    configs = [
        ("Linear", (), "crelu", "mlp"),
        ("24x16-crelu", (24, 16), "crelu", "mlp"),
        ("32x16-screlu", (32, 16), "screlu", "mlp"),
        ("64x32-crelu", (64, 32), "crelu", "mlp"),
        ("64x32-screlu", (64, 32), "screlu", "mlp"),
        ("64x32-skip-screlu", (64, 32), "screlu", "linear_skip"),
        ("64x32-split-screlu", (64, 32), "screlu", "split_head"),
        ("64x32x16-screlu", (64, 32, 16), "screlu", "mlp"),
        ("128x64-crelu", (128, 64), "crelu", "mlp"),
        ("128x64-screlu", (128, 64), "screlu", "mlp"),
        ("128x64x32-screlu", (128, 64, 32), "screlu", "mlp"),
    ]

    results: list[dict] = []
    for name, hidden, act, topo in configs:
        torch.manual_seed(args.seed)
        model = FlexibleNet(len(V2_FEATURE_INDICES), hidden, 6, activation=act, topology=topo).to(device)
        opt = torch.optim.AdamW(model.parameters(), lr=3e-3, weight_decay=1e-4)
        sched = torch.optim.lr_scheduler.CosineAnnealingLR(opt, T_max=args.epochs)
        t0 = time.perf_counter()
        best_r2 = -1e9
        best_row: dict = {}

        for ep in range(args.epochs):
            model.train()
            perm = torch.randperm(x_tr.shape[0], device=device)
            for st in range(0, x_tr.shape[0], args.batch_size):
                idx = perm[st : st + args.batch_size]
                p = model(x_tr[idx])
                err = F.huber_loss(p, y_tr[idx], reduction="none", delta=0.25)
                loss = ((err * col_scale).sum(dim=1) * w_tr[idx]).sum() / torch.clamp(w_tr[idx].sum(), min=1e-6)
                opt.zero_grad(set_to_none=True)
                loss.backward()
                opt.step()
            sched.step()

            if (ep + 1) % 5 == 0 or ep + 1 == args.epochs:
                model.eval()
                with torch.no_grad():
                    vp = model(x_va).cpu().numpy()
                ss_res = float(np.sum((y_va[:, 0] - vp[:, 0]) ** 2))
                ss_tot = float(np.sum((y_va[:, 0] - y_va[:, 0].mean()) ** 2))
                soft_r2 = 1.0 - ss_res / max(ss_tot, 1e-12)
                depth_mae = float(np.mean(np.abs(vp[:, 2] * 30.0 - y_va[:, 2] * 30.0)))
                ebf_mae = float(np.mean(np.abs(vp[:, 5] - y_va[:, 5])))
                if soft_r2 > best_r2:
                    best_r2 = soft_r2
                    params = count_params(model)
                    best_row = {
                        "net": "timenet",
                        "name": name,
                        "params": params,
                        "size_kb": round(params * 4 / 1024.0, 2),
                        "soft_r2": round(soft_r2, 4),
                        "depth_mae_p": round(depth_mae, 3),
                        "ebf_mae": round(ebf_mae, 4),
                        "train_s": round(time.perf_counter() - t0, 1),
                    }
        print(f"[TimeNet] {name:20s} | {best_row['params']:6d}p ({best_row['size_kb']:5.1f}KB) | soft_R2={best_row['soft_r2']:.4f} | depth_MAE={best_row['depth_mae_p']:.3f}p | ebf_MAE={best_row['ebf_mae']:.4f}")
        results.append(best_row)
    return results


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--target", choices=["stopnet", "timenet", "both"], default="both")
    ap.add_argument("--stop-data", default="training/data/stop_telemetry")
    ap.add_argument("--time-data", default="training/data/time_telemetry_v2")
    ap.add_argument("--out", default="training/time_nn/artifacts/pareto_sweep_v2.json")
    ap.add_argument("--epochs", type=int, default=20)
    ap.add_argument("--batch-size", type=int, default=2048)
    ap.add_argument("--seed", type=int, default=42)
    args = ap.parse_args()

    device = torch.device("cuda" if torch.cuda.is_available() else "cpu")
    print(f"[+] Running Pareto sweep on {device}")
    all_results: list[dict] = []
    if args.target in ("stopnet", "both"):
        all_results.extend(sweep_stopnet(args, device))
    if args.target in ("timenet", "both"):
        all_results.extend(sweep_timenet(args, device))

    out_path = Path(args.out)
    out_path.parent.mkdir(parents=True, exist_ok=True)
    out_path.write_text(json.dumps(all_results, indent=2), encoding="utf-8")
    print(f"[+] Saved sweep results to {out_path}")


if __name__ == "__main__":
    main()
