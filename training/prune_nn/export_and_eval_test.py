"""Stage 2 Final Evaluation (Held-Out Test Split) & APRN Binary Exporter.

Compares the best scalars-only model vs. Option A (NNUE accumulator tap) on the untouched
natural Test split across depths d>=5..8, exports the chosen model to Anak's self-describing
APRN binary format, and writes a 32-sample parity JSON for C# unit-test verification.
"""

from __future__ import annotations

import argparse
import json
import struct
from pathlib import Path

import numpy as np
import torch

from dataset import FEATURE_NAMES, load_split_records, summarize_split
from train_option_a import PruneNetWithNnueTap, eval_tap_model, extract_halfkp_indices, load_anak_nnue_ft
from train_sweep import PruneMLP, evaluate_model

APRN_MAGIC = 0x4E525041  # "APRN" little-endian
APRN_VERSION = 1
FLAG_SCRELU = 1 << 0
FLAG_LINEAR_SKIP = 1 << 1
FLAG_NNUE_TAP = 1 << 2


def export_aprn(
    out_path: Path,
    state_dict: dict[str, torch.Tensor],
    keep_idx: list[int],
    hidden_dims: list[int],
    tap_k: int = 0,
    acc_dim: int = 0,
) -> None:
    """Export PruneMLP (or PruneNetWithNnueTap) weights to APRN v1 binary format."""
    flags = FLAG_SCRELU | FLAG_LINEAR_SKIP | (FLAG_NNUE_TAP if tap_k > 0 else 0)
    in_dim = len(keep_idx) + tap_k
    layer_sizes = [in_dim, *hidden_dims, 2]
    num_layers = len(layer_sizes) - 1

    buf = bytearray()
    buf += struct.pack(
        "<IIIIIII",
        APRN_MAGIC,
        APRN_VERSION,
        flags,
        len(keep_idx),
        tap_k,
        acc_dim,
        num_layers,
    )
    for sz in layer_sizes:
        buf += struct.pack("<I", sz)
    # Feature index map (which indices from the 28-feature extractor are used)
    for idx in keep_idx:
        buf += struct.pack("<B", idx)

    if tap_k > 0:
        w_proj = state_dict["acc_proj.weight"].detach().cpu().numpy().astype("<f4")  # [tap_k, acc_dim]
        b_proj = state_dict["acc_proj.bias"].detach().cpu().numpy().astype("<f4")    # [tap_k]
        assert w_proj.shape == (tap_k, acc_dim), f"Bad acc_proj shape: {w_proj.shape}"
        buf += w_proj.tobytes()
        buf += b_proj.tobytes()

    # Sequential layers: Linear at indices 0, 2, 4, ...
    for l_idx in range(num_layers):
        seq_idx = l_idx * 2
        w = state_dict[f"net.{seq_idx}.weight"].detach().cpu().numpy().astype("<f4")  # [n_out, n_in]
        b = state_dict[f"net.{seq_idx}.bias"].detach().cpu().numpy().astype("<f4")    # [n_out]
        assert w.shape == (layer_sizes[l_idx + 1], layer_sizes[l_idx])
        buf += w.tobytes()
        buf += b.tobytes()

    w_skip = state_dict["skip.weight"].detach().cpu().numpy().astype("<f4")  # [2, in_dim]
    b_skip = state_dict["skip.bias"].detach().cpu().numpy().astype("<f4")    # [2]
    assert w_skip.shape == (2, in_dim)
    buf += w_skip.tobytes()
    buf += b_skip.tobytes()

    out_path.parent.mkdir(parents=True, exist_ok=True)
    out_path.write_bytes(buf)
    print(f"Exported APRN binary: {out_path} ({len(buf):,} bytes)")


def main() -> None:
    parser = argparse.ArgumentParser(description="Evaluate Stage 2 winners on held-out Test & export APRN.")
    parser.add_argument("--data-dir", type=Path, default=Path("training/data/prune_telemetry_v1"))
    parser.add_argument("--artifacts-dir", type=Path, default=Path("training/prune_nn/artifacts"))
    parser.add_argument("--nnue", type=Path, default=Path("networks/anak.nnue"))
    parser.add_argument("--export-ckpt", type=Path, default=None, help="Checkpoint .pt to export to APRN")
    parser.add_argument("--export-out", type=Path, default=Path("networks/prunenet.bin"))
    args = parser.parse_args()

    device = torch.device("cuda" if torch.cuda.is_available() else "cpu")
    test_rec = load_split_records(args.data_dir / "test")
    print(summarize_split("test", test_rec))

    y_fh = (test_rec["outcome"] == 1).astype(np.int32)
    y_fl = (test_rec["outcome"] == 0).astype(np.int32)
    sub = test_rec["subtree_nodes"].astype(np.int64)
    depth = test_rec["depth"].astype(np.int32)

    sweep_meta = json.loads((args.artifacts_dir / "stage2_scalar_sweep.json").read_text(encoding="utf-8"))
    keep_idx: list[int] = sweep_meta["keep_idx"]

    # Evaluate scalar checkpoints on Test
    print("\n=== Held-Out TEST Evaluation (Scalars-Only) ===")
    for ckpt_name in ("small_24x16.pt", "medium_48x24.pt", "large_64x32.pt"):
        ckpt_path = args.artifacts_dir / ckpt_name
        if not ckpt_path.exists():
            continue
        ckpt = torch.load(ckpt_path, map_location="cpu", weights_only=False)
        in_dim = ckpt["in_dim"]
        hdims = ckpt["hidden_dims"]
        model = PruneMLP(in_dim, hdims, use_skip=True).to(device)
        model.load_state_dict(ckpt["state_dict"])
        X_test = torch.from_numpy(np.array(test_rec["features"], dtype=np.float32, copy=True))
        for md in (5, 6, 7):
            m = evaluate_model(model, X_test, y_fh, y_fl, sub, depth, device, min_depth=md)
            c = m["combined"]
            print(
                f"  {ckpt_name:<18} d>={md}: wBCE={m['wbce']:.4f} | "
                f"@99.0%={c['0.990']['nodes_saved_pct']:.2f}% "
                f"@99.5%={c['0.995']['nodes_saved_pct']:.2f}% "
                f"@99.9%={c['0.999']['nodes_saved_pct']:.2f}%"
            )

    # Evaluate Option A checkpoints on Test if present
    tap_ckpts = sorted(args.artifacts_dir.glob("tap*.pt"))
    if tap_ckpts:
        print("\n=== Held-Out TEST Evaluation (Option A: Tapped NNUE Accumulator) ===")
        ft_w_i16, ft_b_i16, buckets, hidden_dim = load_anak_nnue_ft(args.nnue)
        ft_w = np.zeros((ft_w_i16.shape[0] + 1, hidden_dim), dtype=np.float32)
        ft_w[:-1] = ft_w_i16.astype(np.float32) / 255.0
        ft_b = ft_b_i16.astype(np.float32) / 255.0
        ft_w_t, ft_b_t = torch.from_numpy(ft_w), torch.from_numpy(ft_b)
        our_te, their_te = extract_halfkp_indices(test_rec, buckets=buckets)
        our_te_t, their_te_t = torch.from_numpy(our_te), torch.from_numpy(their_te)

        for ckpt_path in tap_ckpts:
            ckpt = torch.load(ckpt_path, map_location="cpu", weights_only=False)
            k_idx = ckpt["keep_idx"]
            tap_k = ckpt["tap_k"]
            hdims = ckpt["hidden_dims"]
            model = PruneNetWithNnueTap(ft_w_t, ft_b_t, len(k_idx), tap_k, hdims).to(device)
            model.load_state_dict(ckpt["state_dict"], strict=False)
            X_test = torch.from_numpy(np.array(test_rec["features"][:, k_idx], dtype=np.float32, copy=True))
            for md in (5, 6, 7):
                m = eval_tap_model(model, X_test, our_te_t, their_te_t, y_fh, y_fl, sub, depth, device, min_depth=md)
                c = m["combined"]
                print(
                    f"  {ckpt_path.name:<22} d>={md}: wBCE={m['wbce']:.4f} | "
                    f"@99.0%={c['0.990']['nodes_saved_pct']:.2f}% "
                    f"@99.5%={c['0.995']['nodes_saved_pct']:.2f}% "
                    f"@99.9%={c['0.999']['nodes_saved_pct']:.2f}%"
                )

    if args.export_ckpt is not None:
        ckpt = torch.load(args.export_ckpt, map_location="cpu", weights_only=False)
        tap_k = int(ckpt.get("tap_k", 0))
        k_idx = list(ckpt.get("keep_idx", list(range(len(FEATURE_NAMES)))))
        hdims = list(ckpt["hidden_dims"])
        acc_dim = 2048 if tap_k > 0 else 0
        export_aprn(args.export_out, ckpt["state_dict"], k_idx, hdims, tap_k=tap_k, acc_dim=acc_dim)

        # Generate 32-sample parity JSON (scalar-only or with dummy/real acc)
        rng = np.random.default_rng(777)
        samples = []
        if tap_k == 0:
            model = PruneMLP(len(k_idx), hdims, use_skip=True)
            model.load_state_dict(ckpt["state_dict"])
            model.eval()
            for i in range(32):
                full_f = test_rec["features"][i * 100].astype(np.float32)
                inp = torch.from_numpy(full_f[k_idx]).unsqueeze(0)
                with torch.no_grad():
                    out = model(inp).squeeze(0).numpy().tolist()
                samples.append({"features_28": full_f.tolist(), "logits": out})
        else:
            # Parity samples with explicit float32 acc vectors for unit-test verification
            model_lin = PruneMLP(len(k_idx) + tap_k, hdims, use_skip=True)
            sd_mlp = {k: v for k, v in ckpt["state_dict"].items() if k.startswith("net.") or k.startswith("skip.")}
            model_lin.load_state_dict(sd_mlp)
            model_lin.eval()
            w_p = ckpt["state_dict"]["acc_proj.weight"]
            b_p = ckpt["state_dict"]["acc_proj.bias"]
            for i in range(32):
                full_f = test_rec["features"][i * 100].astype(np.float32)
                acc_i16 = rng.integers(-64, 320, size=(2048,), dtype=np.int16)
                acc_f = np.clip(acc_i16.astype(np.float32), 0.0, 255.0) / 255.0
                tap = (torch.from_numpy(acc_f) @ w_p.T + b_p)
                inp = torch.cat([torch.from_numpy(full_f[k_idx]), tap], dim=0).unsqueeze(0)
                with torch.no_grad():
                    out = model_lin(inp).squeeze(0).numpy().tolist()
                samples.append({"features_28": full_f.tolist(), "acc_i16": acc_i16.tolist(), "logits": out})

        parity_path = args.artifacts_dir / "prunenet_parity.json"
        parity_path.write_text(json.dumps({"tap_k": tap_k, "keep_idx": k_idx, "samples": samples}), encoding="utf-8")
        print(f"Wrote parity fixture: {parity_path}")


if __name__ == "__main__":
    main()
