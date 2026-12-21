"""Self-contained HTML visual report generator for Anak Time Management NN experiments.

Zero extra pip dependencies: embeds clean inline SVG charts directly into report/index.html.
"""

from __future__ import annotations

import argparse
import html
import json
from pathlib import Path
from typing import Any

import numpy as np


def _svg_scatter_pareto(results: list[dict[str, Any]], width: int = 760, height: int = 340) -> str:
    pad_l, pad_r, pad_t, pad_b = 70, 30, 30, 52
    pw, ph = width - pad_l - pad_r, height - pad_t - pad_b
    xs = [float(r["est_latency_ns"]) for r in results]
    ys = [float(r["val_loss"]) for r in results]
    x_min, x_max = min(xs) * 0.9, max(xs) * 1.08
    y_min, y_max = min(ys) * 0.95, max(ys) * 1.05
    if x_max <= x_min:
        x_max = x_min + 1.0
    if y_max <= y_min:
        y_max = y_min + 0.01

    def sx(v: float) -> float:
        return pad_l + (v - x_min) / (x_max - x_min) * pw

    def sy(v: float) -> float:
        return pad_t + ph - (v - y_min) / (y_max - y_min) * ph

    pareto_pts = sorted([r for r in results if r.get("pareto")], key=lambda r: r["est_latency_ns"])
    polyline = " ".join(f"{sx(r['est_latency_ns']):.1f},{sy(r['val_loss']):.1f}" for r in pareto_pts)

    grid = []
    for i in range(5):
        gy = pad_t + ph * i / 4
        gv = y_max - (y_max - y_min) * i / 4
        grid.append(f'<line x1="{pad_l}" y1="{gy:.1f}" x2="{width - pad_r}" y2="{gy:.1f}" stroke="#2a3140" stroke-width="1"/>')
        grid.append(f'<text x="{pad_l - 8}" y="{gy + 4:.1f}" fill="#9aa5b4" font-size="11" text-anchor="end">{gv:.4f}</text>')
        gx = pad_l + pw * i / 4
        gxv = x_min + (x_max - x_min) * i / 4
        grid.append(f'<text x="{gx:.1f}" y="{height - pad_b + 18}" fill="#9aa5b4" font-size="11" text-anchor="middle">{gxv:.0f} ns</text>')

    dots = []
    for r in results:
        cx, cy = sx(r["est_latency_ns"]), sy(r["val_loss"])
        color = "#38bdf8" if r.get("pareto") else "#64748b"
        rad = 6 if r.get("pareto") else 4.5
        dots.append(f'<circle cx="{cx:.1f}" cy="{cy:.1f}" r="{rad}" fill="{color}" stroke="#0f172a" stroke-width="1.5"/>')
        dots.append(
            f'<text x="{cx + 8:.1f}" y="{cy - 6:.1f}" fill="#e2e8f0" font-size="10.5">{html.escape(r["name"])}</text>'
        )

    return f"""<svg viewBox="0 0 {width} {height}" class="chart">
      {''.join(grid)}
      <polyline points="{polyline}" fill="none" stroke="#38bdf8" stroke-width="2" stroke-dasharray="4 3"/>
      {''.join(dots)}
      <text x="{pad_l + pw / 2:.1f}" y="{height - 10}" fill="#cbd5e1" font-size="12" text-anchor="middle">Estimated Single-Move Inference Latency (ns)</text>
      <text x="16" y="{pad_t + ph / 2:.1f}" fill="#cbd5e1" font-size="12" text-anchor="middle" transform="rotate(-90 16 {pad_t + ph / 2:.1f})">Validation Huber Loss</text>
    </svg>"""


def _svg_bar_importance(importances: list[dict[str, Any]], top_n: int = 18, width: int = 760, height: int = 440) -> str:
    rows = importances[:top_n]
    if not rows:
        return "<p>No ablation data available.</p>"
    pad_l, pad_r, pad_t, pad_b = 220, 40, 20, 34
    pw, ph = width - pad_l - pad_r, height - pad_t - pad_b
    max_v = max(max(float(r["delta_val_loss"]) for r in rows), 1e-6)
    group_colors = {"Clock": "#f59e0b", "Board": "#38bdf8", "History": "#a78bfa"}
    bar_h = ph / len(rows)

    elems = []
    for i, r in enumerate(rows):
        y = pad_t + i * bar_h + 2
        val = max(0.0, float(r["delta_val_loss"]))
        bw = val / max_v * pw
        col = group_colors.get(str(r["group"]), "#64748b")
        elems.append(f'<text x="{pad_l - 8}" y="{y + bar_h * 0.55:.1f}" fill="#e2e8f0" font-size="11" text-anchor="end">{html.escape(str(r["name"]))}</text>')
        elems.append(f'<rect x="{pad_l}" y="{y:.1f}" width="{max(1.0, bw):.1f}" height="{max(4.0, bar_h - 6):.1f}" rx="3" fill="{col}"/>')
        elems.append(f'<text x="{pad_l + bw + 6:.1f}" y="{y + bar_h * 0.55:.1f}" fill="#94a3b8" font-size="10">{float(r["pct_change"]):+.2f}%</text>')

    return f"""<svg viewBox="0 0 {width} {height}" class="chart">
      {''.join(elems)}
      <text x="{pad_l + pw / 2:.1f}" y="{height - 8}" fill="#cbd5e1" font-size="12" text-anchor="middle">Permutation Δ Validation Loss (Clock=amber, Board=blue, History=violet)</text>
    </svg>"""


def _svg_elim_curve(curve: list[dict[str, Any]], width: int = 760, height: int = 260) -> str:
    if len(curve) < 2:
        return "<p>Not enough elimination steps to plot.</p>"
    pad_l, pad_r, pad_t, pad_b = 70, 30, 24, 48
    pw, ph = width - pad_l - pad_r, height - pad_t - pad_b
    xs = [float(c["num_features"]) for c in curve]
    ys = [float(c["val_loss"]) for c in curve]
    x_min, x_max = min(xs), max(xs)
    y_min, y_max = min(ys) * 0.98, max(ys) * 1.02
    if x_max <= x_min:
        x_max = x_min + 1.0
    if y_max <= y_min:
        y_max = y_min + 0.01

    def sx(v: float) -> float:
        # Plot decreasing feature count left-to-right
        return pad_l + (x_max - v) / (x_max - x_min) * pw

    def sy(v: float) -> float:
        return pad_t + ph - (v - y_min) / (y_max - y_min) * ph

    pts = " ".join(f"{sx(c['num_features']):.1f},{sy(c['val_loss']):.1f}" for c in curve)
    dots = [
        f'<circle cx="{sx(c["num_features"]):.1f}" cy="{sy(c["val_loss"]):.1f}" r="4.5" fill="{"#22c55e" if c["kept"] else "#ef4444"}"/>'
        for c in curve
    ]
    return f"""<svg viewBox="0 0 {width} {height}" class="chart">
      <polyline points="{pts}" fill="none" stroke="#94a3b8" stroke-width="2"/>
      {''.join(dots)}
      <text x="{pad_l - 8}" y="{sy(y_max) + 4:.1f}" fill="#9aa5b4" font-size="11" text-anchor="end">{y_max:.4f}</text>
      <text x="{pad_l - 8}" y="{sy(y_min) + 4:.1f}" fill="#9aa5b4" font-size="11" text-anchor="end">{y_min:.4f}</text>
      <text x="{pad_l + pw / 2:.1f}" y="{height - 10}" fill="#cbd5e1" font-size="12" text-anchor="middle">Active Features ({int(x_max)} → {int(x_min)}, green=kept, red=stop)</text>
    </svg>"""


def generate_html_report(artifacts_dir: str | Path, out_html: str | Path) -> Path:
    artifacts = Path(artifacts_dir)
    sweep = json.loads((artifacts / "sweep_results.json").read_text(encoding="utf-8"))
    ablation_path = artifacts / "ablation_results.json"
    ablation = json.loads(ablation_path.read_text(encoding="utf-8")) if ablation_path.exists() else {}

    results: list[dict[str, Any]] = sweep["results"]
    best = next((r for r in results if r["name"] == sweep["best_model"]), results[-1])

    table_rows = []
    for r in results:
        badge = '<span class="badge">Pareto</span>' if r.get("pareto") else ""
        table_rows.append(
            f"<tr><td><strong>{html.escape(r['name'])}</strong> {badge}</td>"
            f"<td>{r['params']:,}</td><td>{r['flops']:,}</td><td>{r['est_latency_ns']:.1f} ns</td>"
            f"<td>{r['val_loss']:.5f}</td><td>{r['soft_mae']:.4f}</td><td>{r['soft_r2']:.4f}</td>"
            f"<td>{r['hard_mae']:.4f}</td><td>{r['depth_mae_plies']:.3f}</td></tr>"
        )

    tc_rows = []
    for tc, stats in best.get("per_tc", {}).items():
        tc_rows.append(
            f"<tr><td>{html.escape(tc)}</td><td>{stats['count']:,}</td>"
            f"<td>{stats['soft_mae']:.4f}</td><td>{stats['depth_mae_plies']:.3f}</td>"
            f"<td>{stats['legacy_depth_mae_plies']:.3f}</td></tr>"
        )

    calib_summary = ""
    pred_npz = artifacts / "best_val_predictions.npz"
    if pred_npz.exists():
        data = np.load(pred_npz, allow_pickle=False)
        pred = data["pred"]
        target = data["target"]
        bias = float(np.mean(pred[:, 0] - target[:, 0]))
        corr = float(np.corrcoef(pred[:, 0], target[:, 0])[0, 1]) if len(pred) > 2 else 0.0
        calib_summary = f"Soft-ratio log bias: <code>{bias:+.4f}</code> | Pearson r: <code>{corr:.4f}</code>"

    doc = f"""<!doctype html>
<html lang="en">
<head>
<meta charset="utf-8"/>
<title>Anak Time Management NN — Phase 1 Report</title>
<style>
  body {{ font-family: system-ui, -apple-system, sans-serif; background: #0f172a; color: #e2e8f0; margin: 0; padding: 24px 32px; line-height: 1.5; }}
  h1, h2 {{ color: #f8fafc; margin-top: 28px; }}
  .cards {{ display: grid; grid-template-columns: repeat(auto-fit, minmax(180px, 1fr)); gap: 12px; margin: 16px 0 24px; }}
  .card {{ background: #1e293b; border: 1px solid #334155; border-radius: 10px; padding: 14px 16px; }}
  .card .label {{ font-size: 12px; color: #94a3b8; }}
  .card .val {{ font-size: 22px; font-weight: 700; color: #38bdf8; margin-top: 4px; }}
  .panel {{ background: #1e293b; border: 1px solid #334155; border-radius: 10px; padding: 16px; margin: 18px 0; }}
  svg.chart {{ width: 100%; height: auto; display: block; }}
  table {{ width: 100%; border-collapse: collapse; font-size: 13px; }}
  th, td {{ padding: 8px 10px; border-bottom: 1px solid #334155; text-align: right; }}
  th:first-child, td:first-child {{ text-align: left; }}
  th {{ color: #94a3b8; font-weight: 600; }}
  .badge {{ background: #0284c7; color: #fff; font-size: 10px; padding: 2px 6px; border-radius: 999px; margin-left: 6px; }}
  code {{ background: #0f172a; padding: 2px 6px; border-radius: 4px; color: #7dd3fc; }}
</style>
</head>
<body>
  <h1>Anak Time Management NN — Phase 1 Experiment Report</h1>
  <p>Dataset: <code>{html.escape(sweep['data_path'])}</code> — {sweep['total_kept']:,} / {sweep['total_raw']:,} usable plies
  (train={sweep['train_count']:,}, val={sweep['val_count']:,}). {calib_summary}</p>

  <div class="cards">
    <div class="card"><div class="label">Best Model</div><div class="val">{html.escape(best['name'])}</div></div>
    <div class="card"><div class="label">Params / Latency</div><div class="val">{best['params']:,} / {best['est_latency_ns']:.0f} ns</div></div>
    <div class="card"><div class="label">Soft-Ratio R²</div><div class="val">{best['soft_r2']:.3f}</div></div>
    <div class="card"><div class="label">Depth MAE vs Legacy</div><div class="val">{best['depth_mae_plies']:.2f} vs {best['legacy_depth_mae_plies']:.2f}</div></div>
    <div class="card"><div class="label">Active Features</div><div class="val">{len(ablation.get('active_feature_indices', []))} / 32</div></div>
  </div>

  <div class="panel">
    <h2>1. Pareto Frontier: Validation Loss vs. Single-Move Compute Latency</h2>
    {_svg_scatter_pareto(results)}
  </div>

  <div class="panel">
    <h2>2. Architecture Sweep Summary</h2>
    <table>
      <thead><tr><th>Model</th><th>Params</th><th>FLOPs</th><th>Est. Lat</th><th>Val Loss</th><th>Soft MAE</th><th>Soft R²</th><th>Hard MAE</th><th>Depth MAE</th></tr></thead>
      <tbody>{''.join(table_rows)}</tbody>
    </table>
  </div>

  <div class="panel">
    <h2>3. Per-Time-Control Breakdown ({html.escape(best['name'])})</h2>
    <table>
      <thead><tr><th>TC Bucket</th><th>Val Plies</th><th>Soft MAE</th><th>NN Depth MAE (plies)</th><th>Legacy Depth MAE (plies)</th></tr></thead>
      <tbody>{''.join(tc_rows)}</tbody>
    </table>
  </div>

  <div class="panel">
    <h2>4. Permutation Feature Importance (Top 18)</h2>
    {_svg_bar_importance(ablation.get('permutation_importances', []))}
  </div>

  <div class="panel">
    <h2>5. Greedy Backward Feature Elimination</h2>
    {_svg_elim_curve(ablation.get('elimination_curve', []))}
  </div>
</body>
</html>
"""
    out_file = Path(out_html)
    out_file.parent.mkdir(parents=True, exist_ok=True)
    out_file.write_text(doc, encoding="utf-8")
    return out_file


def main() -> None:
    parser = argparse.ArgumentParser(description="Generate self-contained HTML report for Time Management NN.")
    parser.add_argument("--artifacts", type=str, default="training/time_nn/artifacts")
    parser.add_argument("--out", type=str, default="training/time_nn/report/index.html")
    args = parser.parse_args()

    out_file = generate_html_report(args.artifacts, args.out)
    print(f"[+] Generated report: {out_file}")


if __name__ == "__main__":
    main()
