"""Trains StopNet v2 (ASPN v2, 64x32-screlu) Head 0 on uncensored Stockfish oracle VoI labels.

Reads JSONL shards produced by label_sf_teacher.py and predicts:
  - Head 0: logit(P(voi_cp >= threshold))  (default 15 cp: real tactical/positional gain from searching deeper)
  - Head 1: log(nextIterNodes / iterNodes) (node-based branching factor, hardware-independent)

Outputs ASPN v2 binary compatible with src/Anak.Search/Time/StopNet.cs.
"""

from __future__ import annotations

import argparse
import json
import math
import os
import struct
from pathlib import Path

import numpy as np
import torch
import torch.nn as nn
from torch.utils.data import DataLoader, TensorDataset

from train_stopnet import StopNetMLP, export_aspn, roc_auc_numpy


def build_dataset_from_oracle(paths: list[Path], voi_threshold_cp: float, max_depth: int = 14) -> tuple[np.ndarray, np.ndarray, np.ndarray, np.ndarray, np.ndarray]:
    xs: list[list[float]] = []
    y_voi: list[float] = []
    y_hn: list[float] = []
    y_rat: list[float] = []
    groups: list[int] = []

    gid = 0
    for p in paths:
        if not p.exists():
            continue
        with p.open("r", encoding="utf-8") as f:
            for line in f:
                s = line.strip()
                if not s:
                    continue
                rec = json.loads(s)
                iters = rec.get("iters", [])
                if len(iters) < 2:
                    continue
                gid += 1
                prev_ms = 1.0
                prev_nodes = 1.0
                prev_mv = ""
                stable = 0
                changes = 0
                prev_score = iters[0]["cp"]
                root_static = iters[0]["cp"]
                total_time = max(1.0, float(iters[-1]["time_ms"]))

                for i, it in enumerate(iters):
                    d = int(it["depth"])
                    cur_ms = max(1.0, float(it["time_ms"]))
                    cur_nodes = max(1.0, float(it["nodes"]))
                    mv = it["move"]
                    cp = int(it["cp"])
                    if i == 0 or mv == prev_mv:
                        stable += 1
                    else:
                        changes += 1
                        stable = 1
                    prev_mv = mv

                    # Match the 18 live StopNet features
                    s_norm = math.tanh(max(-2000, min(2000, cp)) / 400.0)
                    feat = [
                        0.0,  # stage1LogSoftRatio (neutral in fixed-depth oracle)
                        d / 30.0,
                        max(-2.0, min(2.0, (d - max_depth) / 10.0)),
                        min(3.0, math.log(1.0 + cur_ms / max(1.0, total_time * 0.5))),
                        min(1.5, cur_ms / total_time),
                        min(4.0, math.log(1.0 + cur_ms / max(1.0, total_time - cur_ms))),
                        max(-2.0, min(3.0, math.log(cur_ms / prev_ms))),
                        max(-2.0, min(3.0, math.log(cur_nodes / prev_nodes))),
                        min(2.0, stable / 10.0),
                        min(2.0, changes / 5.0),
                        0.65,  # bestMoveNodeFrac proxy
                        0.45,  # normEntropy proxy
                        s_norm,
                        abs(s_norm),
                        math.tanh(max(-2000, min(2000, cp - prev_score)) / 100.0),
                        math.tanh(max(-2000, min(2000, cp - root_static)) / 150.0),
                        1.0 if cp < prev_score - 35 else 0.0,
                        1.0 if cp > prev_score + 35 else 0.0,
                    ]
                    xs.append(feat)
                    y_voi.append(1.0 if float(it.get("voi_cp", 0.0)) >= voi_threshold_cp else 0.0)
                    if i + 1 < len(iters):
                        nxt_nodes = max(1.0, float(iters[i + 1]["nodes"]))
                        y_hn.append(1.0)
                        y_rat.append(max(-2.0, min(3.0, math.log(nxt_nodes / cur_nodes))))
                    else:
                        y_hn.append(0.0)
                        y_rat.append(0.0)
                    groups.append(gid)
                    prev_ms = cur_ms
                    prev_nodes = cur_nodes
                    prev_score = cp

    return (
        np.asarray(xs, dtype=np.float32),
        np.asarray(y_voi, dtype=np.float32),
        np.asarray(y_hn, dtype=np.float32),
        np.asarray(y_rat, dtype=np.float32),
        np.asarray(groups, dtype=np.int32),
    )


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--oracle", action="append", required=True, help="JSONL oracle file(s)")
    ap.add_argument("--voi-cp", type=float, default=15.0)
    ap.add_argument("--hidden", default="64,32")
    ap.add_argument("--act", choices=["crelu", "screlu"], default="screlu")
    ap.add_argument("--epochs", type=int, default=25)
    ap.add_argument("--batch-size", type=int, default=1024)
    ap.add_argument("--lr", type=float, default=3e-3)
    ap.add_argument("--seed", type=int, default=42)
    ap.add_argument("--out-bin", default="training/time_nn/artifacts/stopnet_voi_64x32_screlu.bin")
    ap.add_argument("--out-parity", default="training/time_nn/artifacts/stopnet_voi_parity.json")
    args = ap.parse_args()

    torch.manual_seed(args.seed)
    np.random.seed(args.seed)
    device = torch.device("cuda" if torch.cuda.is_available() else "cpu")

    X, y_voi, y_hn, y_rat, gids = build_dataset_from_oracle([Path(p) for p in args.oracle], args.voi_cp)
    uniq_g = np.unique(gids)
    rng = np.random.default_rng(args.seed)
    rng.shuffle(uniq_g)
    val_g = set(uniq_g[: max(1, int(len(uniq_g) * 0.15))].tolist())
    is_val = np.array([g in val_g for g in gids], dtype=bool)
    tr_idx = np.flatnonzero(~is_val)
    va_idx = np.flatnonzero(is_val)

    print(f"[+] Loaded {len(X):,} oracle rows across {len(uniq_g):,} searches | VoI>={args.voi_cp:.0f}cp rate={y_voi.mean():.4f}")
    print(f"    Grouped split: train={len(tr_idx):,} | val={len(va_idx):,}")

    train_ds = TensorDataset(
        torch.from_numpy(X[tr_idx]),
        torch.from_numpy(y_voi[tr_idx]),
        torch.from_numpy(y_hn[tr_idx]),
        torch.from_numpy(y_rat[tr_idx]),
    )
    loader = DataLoader(train_ds, batch_size=args.batch_size, shuffle=True)
    X_va = torch.from_numpy(X[va_idx]).to(device)
    yv_va = y_voi[va_idx]
    hn_va = y_hn[va_idx] > 0.5
    yr_va = y_rat[va_idx]

    h1, h2 = [int(x) for x in args.hidden.split(",")]
    model = StopNetMLP(h1=h1, h2=h2, act=args.act).to(device)
    opt = torch.optim.AdamW(model.parameters(), lr=args.lr, weight_decay=1e-4)
    sched = torch.optim.lr_scheduler.CosineAnnealingLR(opt, T_max=args.epochs)
    bce = nn.BCEWithLogitsLoss()
    huber = nn.SmoothL1Loss(reduction="none")

    best_auc = -1.0
    best_state = None
    for ep in range(1, args.epochs + 1):
        model.train()
        for bx, bv, bhn, br in loader:
            bx, bv, bhn, br = bx.to(device), bv.to(device), bhn.to(device), br.to(device)
            out = model(bx)
            loss_voi = bce(out[:, 0], bv)
            loss_rat = (huber(out[:, 1], br) * bhn).sum() / bhn.sum().clamp(min=1.0)
            loss = loss_voi + 0.5 * loss_rat
            opt.zero_grad(set_to_none=True)
            loss.backward()
            opt.step()
        sched.step()

        model.eval()
        with torch.no_grad():
            vo = model(X_va).cpu().numpy()
        probs = 1.0 / (1.0 + np.exp(-np.clip(vo[:, 0], -20, 20)))
        auc = roc_auc_numpy(yv_va, probs)
        r_pred, r_true = vo[hn_va, 1], yr_va[hn_va]
        r2 = float(1.0 - np.sum((r_pred - r_true) ** 2) / (np.sum((r_true - r_true.mean()) ** 2) + 1e-9))
        if auc > best_auc:
            best_auc = auc
            best_state = {k: v.detach().cpu().clone() for k, v in model.state_dict().items()}
        if ep == 1 or ep % 5 == 0 or ep == args.epochs:
            print(f"[Epoch {ep:2d}/{args.epochs}] VoI_AUC={auc:.4f} | node_R2={r2:.4f}")

    model.load_state_dict(best_state)
    model.eval()
    export_aspn(model, args.out_bin, version=2)
    os.makedirs(os.path.dirname(args.out_parity), exist_ok=True)
    with torch.no_grad():
        sx = X[va_idx[:10]]
        so = model(torch.from_numpy(sx).to(device)).cpu().numpy()
    cases = [{"features_18": [float(v) for v in sx[i]], "expected_output": [float(so[i, 0]), float(so[i, 1])]} for i in range(len(sx))]
    Path(args.out_parity).write_text(json.dumps({"cases": cases}, indent=2), encoding="utf-8")
    print(f"[+] Saved parity vectors: {args.out_parity} (best_VoI_AUC={best_auc:.4f})")


if __name__ == "__main__":
    main()
