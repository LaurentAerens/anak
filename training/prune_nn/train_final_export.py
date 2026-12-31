"""Train final Pareto-optimal PruneNet (small_24x16_pruned), evaluate held-out Test gate, and export APRN."""

from __future__ import annotations

import json
from pathlib import Path

import numpy as np
import torch

from dataset import load_split_records
from export_and_eval_test import export_aprn
from train_sweep import evaluate_model, train_one


def main() -> None:
    device = torch.device("cuda" if torch.cuda.is_available() else "cpu")
    data_dir = Path("training/data/prune_telemetry_v1")
    art_dir = Path("training/prune_nn/artifacts")
    keep_idx: list[int] = json.loads((art_dir / "stage2_scalar_sweep.json").read_text(encoding="utf-8"))["keep_idx"]

    tr = load_split_records(data_dir / "train")
    va = load_split_records(data_dir / "val")
    te = load_split_records(data_dir / "test")

    X_tr = torch.from_numpy(np.array(tr["features"][:, keep_idx], dtype=np.float32, copy=True))
    y_tr = torch.from_numpy(
        np.stack([(tr["outcome"] == 1).astype(np.float32), (tr["outcome"] == 0).astype(np.float32)], axis=1)
    )
    inv_p = 1.0 / np.clip(tr["sample_prob"].astype(np.float32), 0.05, 1.0)
    w_raw = inv_p * np.log1p(np.maximum(tr["subtree_nodes"].astype(np.float32), 0.0))
    w_tr = torch.from_numpy(w_raw / np.mean(w_raw))

    X_va = torch.from_numpy(np.array(va["features"][:, keep_idx], dtype=np.float32, copy=True))
    X_te = torch.from_numpy(np.array(te["features"][:, keep_idx], dtype=np.float32, copy=True))

    model, _ = train_one(
        "small_24x16_pruned",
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
    torch.save(
        {"state_dict": model.state_dict(), "keep_idx": keep_idx, "hidden_dims": [24, 16], "tap_k": 0},
        art_dir / "small_24x16_pruned.pt",
    )

    print("=== HELD-OUT TEST GATE (small_24x16_pruned, 26 features, 1092 MACs) ===")
    test_summary = {}
    for md in (5, 6, 7, 8):
        mt = evaluate_model(
            model,
            X_te,
            (te["outcome"] == 1).astype(np.int32),
            (te["outcome"] == 0).astype(np.int32),
            te["subtree_nodes"].astype(np.int64),
            te["depth"].astype(np.int32),
            device,
            min_depth=md,
        )
        c = mt["combined"]
        fh990, fl990 = mt["fh"]["0.990"], mt["fl"]["0.990"]
        fh995, fl995 = mt["fh"]["0.995"], mt["fl"]["0.995"]
        fh999, fl999 = mt["fh"]["0.999"], mt["fl"]["0.999"]
        print(
            f"  d>={md}: wBCE={mt['wbce']:.4f} | "
            f"@99.0%={c['0.990']['nodes_saved_pct']:.2f}% (FH_t={fh990['thresh']:.4f}, FL_t={fl990['thresh']:.4f}) | "
            f"@99.5%={c['0.995']['nodes_saved_pct']:.2f}% (FH_t={fh995['thresh']:.4f} [{fh995['nodes_saved_pct']:.2f}%], FL_t={fl995['thresh']:.4f} [{fl995['nodes_saved_pct']:.2f}%]) | "
            f"@99.9%={c['0.999']['nodes_saved_pct']:.2f}% (FH_t={fh999['thresh']:.4f}, FL_t={fl999['thresh']:.4f})"
        )
        test_summary[f"d>={md}"] = {
            "wbce": mt["wbce"],
            "combined": c,
            "fh": mt["fh"],
            "fl": mt["fl"],
        }

    (art_dir / "stage2_test_gate.json").write_text(json.dumps(test_summary, indent=2), encoding="utf-8")
    export_aprn(Path("networks/prunenet.bin"), model.state_dict(), keep_idx, [24, 16], tap_k=0, acc_dim=0)

    # 32-sample parity fixture
    model_cpu = model.cpu().eval()
    samples = []
    for i in range(32):
        full_f = te["features"][i * 100].astype(np.float32)
        inp = torch.from_numpy(full_f[keep_idx]).unsqueeze(0)
        with torch.no_grad():
            out = model_cpu(inp).squeeze(0).numpy().tolist()
        samples.append({"features_28": full_f.tolist(), "logits": out})
    (art_dir / "prunenet_parity.json").write_text(
        json.dumps({"tap_k": 0, "keep_idx": keep_idx, "samples": samples}), encoding="utf-8"
    )
    print("Wrote networks/prunenet.bin and prunenet_parity.json")


if __name__ == "__main__":
    main()
