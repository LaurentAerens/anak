"""Plots Accuracy vs Real C# SIMD Compute Time Pareto charts for TimeNet v2 sweep."""

from __future__ import annotations

import argparse
import json
from pathlib import Path

import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt
import numpy as np


def pareto_front_max(xs: list[float], ys: list[float]) -> list[int]:
    order = sorted(range(len(xs)), key=lambda i: (xs[i], -ys[i]))
    front: list[int] = []
    best_y = -1e18
    for i in order:
        if ys[i] > best_y:
            best_y = ys[i]
            front.append(i)
    return front


def pareto_front_min(xs: list[float], ys: list[float]) -> list[int]:
    order = sorted(range(len(xs)), key=lambda i: (xs[i], ys[i]))
    front: list[int] = []
    best_y = 1e18
    for i in order:
        if ys[i] < best_y:
            best_y = ys[i]
            front.append(i)
    return front


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--results", default="training/time_nn/artifacts/timenet_v2_full_sweep.json")
    ap.add_argument("--latencies", default="training/time_nn/artifacts/timenet_v2_latencies.json")
    ap.add_argument("--out", required=True, help="Output PNG path")
    args = ap.parse_args()

    rows = json.loads(Path(args.results).read_text(encoding="utf-8"))
    lat_path = Path(args.latencies)
    lat_map = json.loads(lat_path.read_text(encoding="utf-8")) if lat_path.exists() else {}

    xs = [float(lat_map.get(r["name"], r["params"] * 0.08)) for r in rows]
    x_label = "Real C# SIMD Latency (ns / eval)" if lat_map else "Estimated Compute Proxy (params × 0.08 ns)"
    r2s = [float(r["soft_r2"]) for r in rows]
    dmaes = [float(r["depth_mae_p"]) for r in rows]
    sizes = [max(45.0, float(r["size_kb"]) * 2.2) for r in rows]
    colors = [
        "#d97706" if r.get("skip") else ("#2563eb" if r.get("act") == "screlu" else "#64748b")
        for r in rows
    ]

    fig, (ax1, ax2) = plt.subplots(1, 2, figsize=(15, 6.2), dpi=150)
    fig.patch.set_facecolor("#0f172a")
    for ax in (ax1, ax2):
        ax.set_facecolor("#1e293b")
        ax.grid(True, linestyle="--", alpha=0.25, color="#cbd5e1")
        ax.tick_params(colors="#e2e8f0")
        for spine in ax.spines.values():
            spine.set_color("#475569")

    # Left: soft_R2 (higher is better)
    ax1.scatter(xs, r2s, s=sizes, c=colors, alpha=0.9, edgecolors="#f8fafc", linewidth=0.8, zorder=3)
    f1 = pareto_front_max(xs, r2s)
    ax1.plot([xs[i] for i in f1], [r2s[i] for i in f1], "--", color="#22c55e", linewidth=1.8, label="Pareto Frontier", zorder=2)
    for i, r in enumerate(rows):
        ax1.annotate(
            f"{r['name']}\n({r['size_kb']:.0f}KB)",
            (xs[i], r2s[i]),
            textcoords="offset points",
            xytext=(6, 4 if i % 2 == 0 else -12),
            fontsize=6.8,
            color="#f1f5f9",
        )
    ax1.set_xscale("log")
    ax1.set_xlabel(x_label, color="#e2e8f0", fontsize=10)
    ax1.set_ylabel("Soft-Limit Ratio R²  (higher is better)", color="#e2e8f0", fontsize=10)
    ax1.set_title("TimeNet v2: Soft-Ratio R² vs Compute Time", color="#f8fafc", fontsize=12, fontweight="bold")

    # Right: depth_MAE (lower is better)
    ax2.scatter(xs, dmaes, s=sizes, c=colors, alpha=0.9, edgecolors="#f8fafc", linewidth=0.8, zorder=3)
    f2 = pareto_front_min(xs, dmaes)
    ax2.plot([xs[i] for i in f2], [dmaes[i] for i in f2], "--", color="#22c55e", linewidth=1.8, label="Pareto Frontier", zorder=2)
    for i, r in enumerate(rows):
        ax2.annotate(
            f"{r['name']}",
            (xs[i], dmaes[i]),
            textcoords="offset points",
            xytext=(6, 4 if i % 2 == 0 else -10),
            fontsize=6.8,
            color="#f1f5f9",
        )
    ax2.set_xscale("log")
    ax2.set_xlabel(x_label, color="#e2e8f0", fontsize=10)
    ax2.set_ylabel("Target Depth MAE in plies  (lower is better)", color="#e2e8f0", fontsize=10)
    ax2.set_title("TimeNet v2: Depth MAE vs Compute Time", color="#f8fafc", fontsize=12, fontweight="bold")

    # Legend
    from matplotlib.lines import Line2D
    legend_items = [
        Line2D([0], [0], marker="o", color="w", label="CReLU MLP", markerfacecolor="#64748b", markersize=8),
        Line2D([0], [0], marker="o", color="w", label="SCReLU MLP", markerfacecolor="#2563eb", markersize=8),
        Line2D([0], [0], marker="o", color="w", label="SCReLU + LinearSkip", markerfacecolor="#d97706", markersize=8),
        Line2D([0], [0], linestyle="--", color="#22c55e", linewidth=1.8, label="Pareto Frontier"),
    ]
    ax1.legend(handles=legend_items, loc="lower right", facecolor="#0f172a", edgecolor="#475569", labelcolor="#f1f5f9", fontsize=8)
    ax2.legend(handles=legend_items, loc="upper right", facecolor="#0f172a", edgecolor="#475569", labelcolor="#f1f5f9", fontsize=8)

    fig.suptitle(
        "Anak TimeNet v2 Architecture Sweep — 732k+ Combined Records (Jensen-Fixed + SF Audit Stretch)",
        color="#f8fafc",
        fontsize=13,
        fontweight="bold",
        y=0.98,
    )
    plt.tight_layout(rect=[0, 0, 1, 0.94])
    out_p = Path(args.out)
    out_p.parent.mkdir(parents=True, exist_ok=True)
    fig.savefig(out_p, facecolor=fig.get_facecolor())
    print(f"[+] Saved Pareto chart: {out_p}")


if __name__ == "__main__":
    main()
