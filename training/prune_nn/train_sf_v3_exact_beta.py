"""Train PruneNet v3 using Exact-Beta Stockfish-Teacher tactical-trap veto on Round-2 telemetry.

Compares PruneNet v2 (v2.0.29, approximate |eval| veto on R1) vs PruneNet v3 (exact sf_cp < beta - 50
veto on R2) on:
  1. Exact-Beta Stockfish-verified tactical-trap avoidance on R2 Val boundary nodes
  2. Untouched natural R2 Held-Out Test split (% nodes saved at 99.0% / 99.5% / 99.9% precision)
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


def eval_exact_beta_traps(
    model: PruneMLP,
    val_rec: np.ndarray,
    keep_idx: list[int],
    sf_idx: np.ndarray,
    sf_cp: np.ndarray,
    device: torch.device,
    logit_thresh: float = 1.47,
    trap_margin: int = 50,
) -> dict:
    """Measure exact-beta SF-vetoed tactical traps on Guarded-RFP boundary nodes."""
    # Filter to Guarded-RFP runtime gate: d in {7, 8}, ply >= 3, eval >= beta + 250 (0.625 * 400)
    # Plus also report on all relabeled boundary nodes (d>=6, ply>=2, eval>=beta+120).
    X_sel = torch.from_numpy(np.array(val_rec["features"][sf_idx][:, keep_idx], dtype=np.float32, copy=True)).to(device)
    model.eval()
    with torch.no_grad():
        logits = model(X_sel)[:, 0].cpu().numpy()

    beta = val_rec["beta"][sf_idx].astype(np.int32)
    anak_ok = val_rec["outcome"][sf_idx] == 1
    exact_trap = sf_cp < (beta - trap_margin)
    strict_trap = sf_cp < beta

    def summarize(sub_mask: np.ndarray) -> dict:
        m_fired = (logits >= logit_thresh) & sub_mask
        n_tot = int(np.sum(sub_mask))
        n_fired = int(np.sum(m_fired))
        traps_50 = int(np.sum(m_fired & exact_trap))
        traps_0 = int(np.sum(m_fired & strict_trap))
        anak_fp = int(np.sum(m_fired & (~anak_ok)))
        sub_nodes = val_rec["subtree_nodes"][sf_idx].astype(np.float64)
        saved_pct = float(100.0 * np.sum(sub_nodes[m_fired]) / max(np.sum(sub_nodes[sub_mask]), 1.0))
        return {
            "n_total": n_tot,
            "n_fired": n_fired,
            "fire_rate_pct": float(100.0 * n_fired / max(n_tot, 1)),
            "nodes_saved_pct": saved_pct,
            "sf_traps_m50": traps_50,
            "sf_trap_rate_m50_pct": float(100.0 * traps_50 / max(n_fired, 1)),
            "sf_traps_0": traps_0,
            "anak_fp": anak_fp,
            "anak_prec_pct": float(100.0 * (n_fired - anak_fp) / max(n_fired, 1)),
        }

    all_mask = np.ones(len(sf_idx), dtype=bool)
    rfp_gate_mask = (
        ((val_rec["depth"][sf_idx] == 7) | (val_rec["depth"][sf_idx] == 8))
        & (val_rec["ply"][sf_idx] >= 3)
        & (val_rec["features"][sf_idx, 0] >= 0.625)
    )
    return {
        "all_boundary": summarize(all_mask),
        "runtime_rfp_gate": summarize(rfp_gate_mask),
        "logits": logits,
        "rfp_gate_mask": rfp_gate_mask,
    }


def main() -> None:
    device = torch.device("cuda" if torch.cuda.is_available() else "cpu")
    data_dir = Path("training/data/prune_telemetry_r2")
    sf_dir = Path("training/data/prune_sf_teacher_v3_exact_beta")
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

    # Exact-Beta Stockfish-Teacher tactical-trap veto:
    # Anak thought score >= beta (y_fh == 1), but Stockfish sees sf_cp < beta - 50.
    trap_margin = 50
    vetoed = 0
    tr_beta = tr["beta"].astype(np.int32)
    for idx, cp in zip(tr_idx, tr_sf_cp):
        if y_fh[idx] > 0.5 and int(cp) < int(tr_beta[idx]) - trap_margin:
            y_fh[idx] = 0.0
            w_raw[idx] *= 1.5
            vetoed += 1
    print(f"Exact-Beta SF Teacher on R2 Train: vetoed {vetoed:,} traps (sf_cp < beta - {trap_margin}, 1.5x weight)")

    y_tr = torch.from_numpy(np.stack([y_fh, y_fl], axis=1))
    w_tr = torch.from_numpy(w_raw / np.mean(w_raw))

    X_va = torch.from_numpy(np.array(va["features"][:, keep_idx], dtype=np.float32, copy=True))
    X_te = torch.from_numpy(np.array(te["features"][:, keep_idx], dtype=np.float32, copy=True))

    # Load v2 (v2.0.29) for direct comparison on R2 Val & R2 Test
    v2_ckpt = torch.load(art_dir / "small_24x16_sf_v2.pt", map_location="cpu", weights_only=False)
    v2_model = PruneMLP(len(keep_idx), [24, 16], use_skip=True).to(device)
    v2_model.load_state_dict(v2_ckpt["state_dict"])

    v3_model, _ = train_one(
        "small_24x16_sf_v3_exact_beta",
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

    print("\n=== Exact-Beta Val Comparison (Runtime RFP Gate: d=7..8, ply>=3, eval>=beta+250) ===")
    e2 = eval_exact_beta_traps(v2_model, va, keep_idx, va_idx, va_sf_cp, device, logit_thresh=1.47)
    e3_same = eval_exact_beta_traps(v3_model, va, keep_idx, va_idx, va_sf_cp, device, logit_thresh=1.47)

    # Match v2's exact fire rate on the runtime RFP gate
    rfp_mask = e2["rfp_gate_mask"]
    v2_fire_rate = e2["runtime_rfp_gate"]["fire_rate_pct"] / 100.0
    matched_t = float(np.quantile(e3_same["logits"][rfp_mask], 1.0 - v2_fire_rate))
    e3_match = eval_exact_beta_traps(v3_model, va, keep_idx, va_idx, va_sf_cp, device, logit_thresh=matched_t)

    for label, res in [
        ("v2 (v2.0.29, t=1.470)", e2["runtime_rfp_gate"]),
        ("v3 (Exact-Beta, t=1.470)", e3_same["runtime_rfp_gate"]),
        (f"v3 (Exact-Beta, matched t={matched_t:.3f})", e3_match["runtime_rfp_gate"]),
    ]:
        print(
            f"  {label:38s}: fired={res['n_fired']:4d}/{res['n_total']} ({res['fire_rate_pct']:5.1f}%) | "
            f"nodes_saved={res['nodes_saved_pct']:5.2f}% | SF_traps(<b-50)={res['sf_traps_m50']:3d} ({res['sf_trap_rate_m50_pct']:.3f}%) | "
            f"Anak_prec={res['anak_prec_pct']:.2f}%"
        )

    print("\n=== Exact-Beta Val Comparison (All Boundary Nodes: d>=6, ply>=2, eval>=beta+120) ===")
    for label, res in [
        ("v2 (v2.0.29, t=1.470)", e2["all_boundary"]),
        ("v3 (Exact-Beta, t=1.470)", e3_same["all_boundary"]),
        (f"v3 (Exact-Beta, matched t={matched_t:.3f})", e3_match["all_boundary"]),
    ]:
        print(
            f"  {label:38s}: fired={res['n_fired']:5d}/{res['n_total']} ({res['fire_rate_pct']:5.1f}%) | "
            f"nodes_saved={res['nodes_saved_pct']:5.2f}% | SF_traps(<b-50)={res['sf_traps_m50']:3d} ({res['sf_trap_rate_m50_pct']:.3f}%) | "
            f"Anak_prec={res['anak_prec_pct']:.2f}%"
        )

    print("\n=== Untouched R2 Held-Out TEST Gate (v2 vs v3) ===")
    for name, mdl in [("v2", v2_model), ("v3", v3_model)]:
        for md in (6, 7, 8):
            mt = evaluate_model(
                mdl,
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
                f"  [{name}] d>={md}: wBCE={mt['wbce']:.4f} | @99.0%={c['0.990']['nodes_saved_pct']:.2f}% "
                f"@99.5%={c['0.995']['nodes_saved_pct']:.2f}% @99.9%={c['0.999']['nodes_saved_pct']:.2f}%"
            )

    torch.save(
        {"state_dict": v3_model.state_dict(), "keep_idx": keep_idx, "hidden_dims": [24, 16], "tap_k": 0},
        art_dir / "small_24x16_sf_v3_exact_beta.pt",
    )
    export_aprn(Path("networks/prunenet.bin"), v3_model.state_dict(), keep_idx, [24, 16], tap_k=0, acc_dim=0)

    # Update 32-sample parity JSON
    m_cpu = v3_model.cpu().eval()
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
    (art_dir / "sf_v3_exact_beta_comparison.json").write_text(
        json.dumps(
            {
                "matched_thresh": matched_t,
                "v2_rfp": e2["runtime_rfp_gate"],
                "v3_same_rfp": e3_same["runtime_rfp_gate"],
                "v3_match_rfp": e3_match["runtime_rfp_gate"],
                "v2_all": e2["all_boundary"],
                "v3_same_all": e3_same["all_boundary"],
                "v3_match_all": e3_match["all_boundary"],
            },
            indent=2,
        ),
        encoding="utf-8",
    )
    print(f"\nExported PruneNet v3 (Exact-Beta) to networks/prunenet.bin (matched_thresh={matched_t:.3f})")


if __name__ == "__main__":
    main()
