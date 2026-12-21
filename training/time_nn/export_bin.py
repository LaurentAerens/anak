"""Self-describing binary exporter for Anak Time Management NN (.bin format).

Header layout (little-endian):
  - magic:           4 bytes  ("ATMN")
  - version:         uint32   (1)
  - num_features:    uint32   (K)
  - feature_indices: uint32[K]
  - num_layers:      uint32   (L = number of linear layers)
  - layer_sizes:     uint32[L + 1]
Payload (per linear layer i in 0..L-1):
  - weights:         float32[out_i * in_i] (row-major)
  - bias:            float32[out_i]
"""

from __future__ import annotations

import argparse
import json
import struct
from pathlib import Path

import numpy as np
import torch

from models import TimeManagementMLP

MAGIC = b"ATMN"
FORMAT_VERSION = 1


def export_checkpoint_to_bin(ckpt_path: str | Path, out_path: str | Path) -> dict[str, object]:
    ckpt = torch.load(ckpt_path, map_location="cpu", weights_only=False)
    hidden_sizes: list[int] = list(ckpt["hidden_sizes"])
    feature_indices: list[int] = [int(i) for i in ckpt["feature_indices"]]
    in_features = int(ckpt["in_features"])
    out_features = int(ckpt["out_features"])

    model = TimeManagementMLP(in_features=in_features, hidden_sizes=hidden_sizes, out_features=out_features)
    model.load_state_dict(ckpt["state_dict"])
    model.eval()

    linears = model.linear_layers()
    num_layers = len(linears)
    layer_sizes = [in_features, *hidden_sizes, out_features]

    out_file = Path(out_path)
    out_file.parent.mkdir(parents=True, exist_ok=True)
    with out_file.open("wb") as f:
        f.write(MAGIC)
        f.write(struct.pack("<II", FORMAT_VERSION, len(feature_indices)))
        f.write(struct.pack(f"<{len(feature_indices)}I", *feature_indices))
        f.write(struct.pack("<I", num_layers))
        f.write(struct.pack(f"<{len(layer_sizes)}I", *layer_sizes))
        for lin in linears:
            w = lin.weight.detach().cpu().numpy().astype("<f4", copy=False)
            b = lin.bias.detach().cpu().numpy().astype("<f4", copy=False)
            f.write(w.tobytes(order="C"))
            f.write(b.tobytes(order="C"))

    max_diff = verify_round_trip(model, out_file)
    return {
        "output": str(out_file),
        "bytes": out_file.stat().st_size,
        "layer_sizes": layer_sizes,
        "num_features": len(feature_indices),
        "max_abs_diff": max_diff,
    }


def load_bin_model(bin_path: str | Path) -> tuple[list[int], list[int], list[tuple[np.ndarray, np.ndarray]]]:
    raw = Path(bin_path).read_bytes()
    offset = 0
    magic = raw[offset : offset + 4]
    offset += 4
    if magic != MAGIC:
        raise ValueError(f"Invalid magic {magic!r}, expected {MAGIC!r}")

    version, num_features = struct.unpack_from("<II", raw, offset)
    offset += 8
    if version != FORMAT_VERSION:
        raise ValueError(f"Unsupported format version {version}")

    feature_indices = list(struct.unpack_from(f"<{num_features}I", raw, offset))
    offset += 4 * num_features

    (num_layers,) = struct.unpack_from("<I", raw, offset)
    offset += 4

    layer_sizes = list(struct.unpack_from(f"<{num_layers + 1}I", raw, offset))
    offset += 4 * (num_layers + 1)

    layers: list[tuple[np.ndarray, np.ndarray]] = []
    for i in range(num_layers):
        n_in, n_out = layer_sizes[i], layer_sizes[i + 1]
        w_count = n_in * n_out
        w = np.frombuffer(raw, dtype="<f4", count=w_count, offset=offset).reshape((n_out, n_in)).copy()
        offset += 4 * w_count
        b = np.frombuffer(raw, dtype="<f4", count=n_out, offset=offset).copy()
        offset += 4 * n_out
        layers.append((w, b))

    if offset != len(raw):
        raise ValueError(f"Trailing bytes in .bin file: read {offset} of {len(raw)}")
    return feature_indices, layer_sizes, layers


def numpy_forward(x: np.ndarray, layers: list[tuple[np.ndarray, np.ndarray]]) -> np.ndarray:
    h = x.astype(np.float32, copy=False)
    for idx, (w, b) in enumerate(layers):
        h = h @ w.T + b
        if idx < len(layers) - 1:
            h = np.clip(h, 0.0, 1.0)
    return h


def verify_round_trip(model: TimeManagementMLP, bin_path: Path) -> float:
    _feat_idx, layer_sizes, layers = load_bin_model(bin_path)
    assert layer_sizes == model.layer_sizes
    rng = np.random.default_rng(12345)
    x = rng.uniform(0.0, 1.0, size=(256, model.in_features)).astype(np.float32)
    with torch.no_grad():
        pt_out = model(torch.from_numpy(x)).numpy()
    np_out = numpy_forward(x, layers)
    max_diff = float(np.max(np.abs(pt_out - np_out)))
    if max_diff > 1e-5:
        raise AssertionError(f"Round-trip mismatch: max_abs_diff={max_diff}")
    return max_diff


def main() -> None:
    parser = argparse.ArgumentParser(description="Export trained Time Management NN checkpoint to .bin.")
    parser.add_argument("--checkpoint", type=str, default="", help="Defaults to pruned_best.pt or best sweep model.")
    parser.add_argument("--artifacts", type=str, default="training/time_nn/artifacts")
    parser.add_argument("--out", type=str, default="training/time_nn/artifacts/time_nn.bin")
    args = parser.parse_args()

    artifacts = Path(args.artifacts)
    if args.checkpoint:
        ckpt_path = Path(args.checkpoint)
    elif (artifacts / "checkpoints" / "pruned_best.pt").exists():
        ckpt_path = artifacts / "checkpoints" / "pruned_best.pt"
    else:
        sweep = json.loads((artifacts / "sweep_results.json").read_text(encoding="utf-8"))
        ckpt_path = artifacts / "checkpoints" / f"{sweep['best_model']}.pt"

    info = export_checkpoint_to_bin(ckpt_path, args.out)
    print(
        f"[+] Exported {ckpt_path} -> {info['output']} "
        f"({info['bytes']:,} bytes, layers={info['layer_sizes']}, "
        f"features={info['num_features']}, round-trip max_abs_diff={info['max_abs_diff']:.2e})"
    )


if __name__ == "__main__":
    main()
