"""Train PruneNet v2 using Stockfish-Teacher tactical-trap veto labels.

Compares PruneNet v1 (Anak self-labeled) vs PruneNet v2 (SF-teacher vetoed) on:
  1. Stockfish-verified tactical-trap avoidance on Val boundary nodes (d>=6, eval>=beta+120)
  2. Untouched natural Held-Out Test split (% nodes saved at 99.0% / 99.5% / 99.9% precision)
Exports networks/prunenet.bin and prunenet_parity.json.
"""

from __future__ import annotations

import json
from pathlib import Path

import numpy as np
import torch

from dataset import load_split_records
from export_and_eval_test import export_aprn
from train_sweep import PruneMLP, evaluate_model, train_one


def eval_sf_trap_rate(
    model: PruneMLP,
    val_rec: np.ndarray,
    keep_idx: list[int],
    sf_idx: np.ndarray,
    sf_cp: np.ndarray,
    device: torch.device,
    logit_thresh: float = 2.944,
) -> dict:
    """Measure how often the model fires Guarded Extended RFP on SF-vetoed tactical traps."""
    X_sel = torch.from_numpy(np.array(val_rec["features"][sf_idx][:, keep_idx], dtype=np.float32, copy=True)).to(device)
    model.eval()
    with torch.no_grad():
        logits = model(X_sel)[:, 0].cpu().numpy()

    fired = logits >= logit_thresh
    n_fired = int(np.sum(fired))
    anak_ok = val_rec["outcome"][sf_idx] == 1
    # Sound SF tactical-trap veto:
    # A position is a true SF trap iff Stockfish scores it >=250 cp lower than +|eval|
    # AND does NOT simply agree with -|eval| (i.e. |sf_cp + |eval|| >= 200).
    abse_va = val_rec["features"][sf_idx, 3] * 1000.0
    sf_trap = (sf_cp < abse_va - 250.0) & (np.abs(sf_cp + abse_va) >= 200.0)
    fired_traps = int(np.sum(fired & sf_trap))
    fired_anak_fp = int(np.sum(fired & (~anak_ok)))
    sub = val_rec["subtree_nodes"][sf_idx].astype(np.float64)
    nodes_saved_pct = float(100.0 * np.sum(sub[fired]) / max(np.sum(sub), 1.0))

    return {
        "n_boundary": int(len(sf_idx)),
        "n_fired": n_fired,
        "fire_rate_pct": float(100.0 * n_fired / max(len(sf_idx), 1)),
        "nodes_saved_pct": nodes_saved_pct,
        "sf_traps_hit": fired_traps,
        "sf_trap_rate_pct": float(100.0 * fired_traps / max(n_fired, 1)),
        "anak_fp_hit": fired_anak_fp,
        "anak_prec_pct": float(100.0 * (n_fired - fired_anak_fp) / max(n_fired, 1)),
    }


def main() -> None:
    device = torch.device("cuda" if torch.cuda.is_available() else "cpu")
    data_dir = Path("training/data/prune_telemetry_v1")
    sf_dir = Path("training/data/prune_sf_teacher_v2")
    art_dir = Path("training/prune_nn/artifacts")

    keep_idx: list[int] = json.loads((art_dir / "stage2_scalar_sweep.json").read_text(encoding="utf-8"))["keep_idx"]

    tr = load_split_records(data_dir / "train")
    va = load_split_records(data_dir / "val")
    te = load_split_records(data_dir / "test")

    sf_tr = np.load(sf_dir / "train_sf_labels.npz")
    sf_va = np.load(sf_dir / "val_sf_labels.npz")
    tr_idx, tr_sf_cp = sf_tr["indices"], sf_tr["sf_cp"]
    va_idx, va_sf_cp = sf_va["indices"], sf_va["sf_cp"]

    X_tr = torch.from_numpy(np.array(tr["features"][:, keep_idx], dtype=np.float32, copy=True))
    y_fh = (tr["outcome"] == 1).astype(np.float32)
    y_fl = (tr["outcome"] == 0).astype(np.float32)

    inv_p = 1.0 / np.clip(tr["sample_prob"].astype(np.float32), 0.05, 1.0)
    w_raw = inv_p * np.log1p(np.maximum(tr["subtree_nodes"].astype(np.float32), 0.0))

    # Apply gentle Stockfish-teacher veto on boundary nodes (keep logit calibration intact!)
    vetoed = 0
    abse_tr = tr["features"][:, 3] * 1000.0
    for idx, cp in zip(tr_idx, tr_sf_cp):
        ae = float(abse_tr[idx])
        is_sf_trap = (cp < ae - 250.0) and (abs(cp + ae) >= 200.0)
        if y_fh[idx] > 0.5 and is_sf_trap:
            y_fh[idx] = 0.0
            w_raw[idx] *= 1.5
            vetoed += 1
    print(f"SF Teacher on Train: vetoed {vetoed:,} tactical traps (1.5x weight)")

    y_tr = torch.from_numpy(np.stack([y_fh, y_fl], axis=1))
    w_tr = torch.from_numpy(w_raw / np.mean(w_raw))

    X_va = torch.from_numpy(np.array(va["features"][:, keep_idx], dtype=np.float32, copy=True))
    X_te = torch.from_numpy(np.array(te["features"][:, keep_idx], dtype=np.float32, copy=True))

    # Compare v1 vs v2 on SF-labeled Val boundary nodes
    v1_ckpt = torch.load(art_dir / "small_24x16_pruned.pt", map_location="cpu", weights_only=False)
    v1_model = PruneMLP(len(keep_idx), [24, 16], use_skip=True).to(device)
    v1_model.load_state_dict(v1_ckpt["state_dict"])

    v2_model, _ = train_one(
        "small_24x16_sf_v2",
        [24, 16],
        X_tr,
        y_tr,
        w_tr,
        X_va,
        (va["outcome"] == 1).astype(np.int32),
        (va["outcome"] == 0).astype(np.int32),
        va["subtree_nodes"].astype(np.int64),
        va["depth"].astype(np.int32),
        device,
        epochs=20,
        fp_weight=10.0,
        seed=42,
    )

    print("\n=== Val Boundary SF-Trap Comparison ===")
    r1 = eval_sf_trap_rate(v1_model, va, keep_idx, va_idx, va_sf_cp, device, logit_thresh=2.944)
    # Find v2 threshold that matches v1's exact fire rate (~58.3%) for apples-to-apples trap comparison!
    X_va_b = torch.from_numpy(np.array(va["features"][va_idx][:, keep_idx], dtype=np.float32, copy=True)).to(device)
    v2_model.eval()
    with torch.no_grad():
        v2_logits_b = v2_model(X_va_b)[:, 0].cpu().numpy()
    matched_thresh = float(np.quantile(v2_logits_b, 1.0 - (r1["fire_rate_pct"] / 100.0)))
    r2_fixed = eval_sf_trap_rate(v2_model, va, keep_idx, va_idx, va_sf_cp, device, logit_thresh=2.944)
    r2_match = eval_sf_trap_rate(v2_model, va, keep_idx, va_idx, va_sf_cp, device, logit_thresh=matched_thresh)
    print(f"  v1 (Anak-only, t=2.944):          fired={r1['n_fired']:,} ({r1['fire_rate_pct']:.1f}%) | nodes_saved={r1['nodes_saved_pct']:.2f}% | SF_traps={r1['sf_traps_hit']} ({r1['sf_trap_rate_pct']:.3f}%) | Anak_prec={r1['anak_prec_pct']:.2f}%")
    print(f"  v2 (SF-Teacher, t=2.944):         fired={r2_fixed['n_fired']:,} ({r2_fixed['fire_rate_pct']:.1f}%) | nodes_saved={r2_fixed['nodes_saved_pct']:.2f}% | SF_traps={r2_fixed['sf_traps_hit']} ({r2_fixed['sf_trap_rate_pct']:.3f}%) | Anak_prec={r2_fixed['anak_prec_pct']:.2f}%")
    print(f"  v2 (SF-Teacher, matched t={matched_thresh:.3f}): fired={r2_match['n_fired']:,} ({r2_match['fire_rate_pct']:.1f}%) | nodes_saved={r2_match['nodes_saved_pct']:.2f}% | SF_traps={r2_match['sf_traps_hit']} ({r2_match['sf_trap_rate_pct']:.3f}%) | Anak_prec={r2_match['anak_prec_pct']:.2f}%")
    r2 = r2_match

    print("\n=== Held-Out TEST Gate (v2 SF-Teacher) ===")
    for md in (6, 7, 8):
        mt = evaluate_model(
            v2_model,
            X_te,
            (te["outcome"] == 1).astype(np.int32),
            (te["outcome"] == 0).astype(np.int32),
            te["subtree_nodes"].astype(np.int64),
            te["depth"].astype(np.int32),
            device,
            min_depth=md,
        )
        c = mt["combined"]
        print(
            f"  d>={md}: wBCE={mt['wbce']:.4f} | @99.0%={c['0.990']['nodes_saved_pct']:.2f}% "
            f"@99.5%={c['0.995']['nodes_saved_pct']:.2f}% @99.9%={c['0.999']['nodes_saved_pct']:.2f}%"
        )

    torch.save(
        {"state_dict": v2_model.state_dict(), "keep_idx": keep_idx, "hidden_dims": [24, 16], "tap_k": 0},
        art_dir / "small_24x16_sf_v2.pt",
    )
    export_aprn(Path("networks/prunenet.bin"), v2_model.state_dict(), keep_idx, [24, 16], tap_k=0, acc_dim=0)

    # Update 32-sample parity JSON
    m_cpu = v2_model.cpu().eval()
    samples = []
    for i in range(32):
        full_f = te["features"][i * 100].astype(np.float32)
        inp = torch.from_numpy(full_f[keep_idx]).unsqueeze(0)
        with torch.no_grad():
            out = m_cpu(inp).squeeze(0).numpy().tolist()
        samples.append({"features_28": full_f.tolist(), "logits": out})
    (art_dir / "prunenet_parity.json").write_text(
        json.dumps({"tap_k": 0, "keep_idx": keep_idx, "samples": samples}), encoding="utf-8"
    )
    (art_dir / "sf_v2_comparison.json").write_text(json.dumps({"v1": r1, "v2": r2}, indent=2), encoding="utf-8")
    print("Exported PruneNet v2 (SF-Teacher) to networks/prunenet.bin and updated prunenet_parity.json")


if __name__ == "__main__":
    main()
