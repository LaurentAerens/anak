"""Stage 2 (Option A): Tapped NNUE Accumulator Ablation for PruneNet.

Loads Anak's active networks/anak.nnue INT16 feature transformer (16x768 -> 1024x2) on GPU,
reconstructs exact (ourAcc, theirAcc) from the logged bitboards, projects via a learned
linear bottleneck (2048 -> K, K in {4, 8, 16}), and concatenates with the pruned scalar
features to measure exact incremental % nodes saved at 99.5% / 99.9% precision.
"""

from __future__ import annotations

import argparse
import json
import struct
import time
from pathlib import Path

import numpy as np
import torch
import torch.nn as nn
import torch.nn.functional as F

from dataset import FEATURE_NAMES, load_split_records
from train_sweep import SCReLU, compute_node_savings_at_precision


def load_anak_nnue_ft(nnue_path: Path) -> tuple[np.ndarray, np.ndarray, int, int]:
    """Load frozen INT16 FeatureWeights [buckets*768, hidden_dim] and FeatureBiases [hidden_dim]."""
    raw = nnue_path.read_bytes()
    magic, version, arch_id, hdim, out_buckets, packed = struct.unpack_from("<IIHHHH", raw, 0)
    assert magic == 0x4B414E41, f"Unexpected NNUE magic: 0x{magic:08X}"
    hidden_dim = hdim if hdim > 0 else 1024
    buckets = (packed & 0xFF) if (packed & 0xFF) > 0 else 16
    num_features = buckets * 768
    ft_w_bytes = num_features * hidden_dim * 2
    ft_b_bytes = hidden_dim * 2
    ft_w = np.frombuffer(raw, dtype=np.int16, count=num_features * hidden_dim, offset=16).reshape(
        num_features, hidden_dim
    )
    ft_b = np.frombuffer(raw, dtype=np.int16, count=hidden_dim, offset=16 + ft_w_bytes)
    return ft_w.copy(), ft_b.copy(), buckets, hidden_dim


def _king_bucket_vec(sq: np.ndarray) -> np.ndarray:
    f = sq & 7
    mirrored = np.where(f >= 4, 7 - f, f)
    return ((sq >> 2) & 12) | mirrored


def _ctz64_vec(bb: np.ndarray) -> np.ndarray:
    """Vectorized trailing zero count for non-zero uint64 bitboards."""
    # Isolate lowest set bit: lsb = bb & -bb; use float64 exponent or lookup
    lsb = bb & (~bb + np.uint64(1))
    # Map power-of-two uint64 to 0..63 via float64 exponent (exact for 2^0..2^63!)
    # Note: np.log2 on float64 is exact for powers of two up to 2^63.
    idx = np.rint(np.log2(lsb.astype(np.float64))).astype(np.int32)
    return np.where(bb == 0, 4, idx)


def extract_halfkp_indices(records: np.ndarray, buckets: int = 16, max_pieces: int = 32) -> tuple[np.ndarray, np.ndarray]:
    """Vectorized extraction of exact Anak HalfKP feature indices (our_idx, their_idx) of shape [N, 32].

    Padding index is buckets * 768 (12288).
    """
    n = len(records)
    pad_idx = buckets * 768

    white = records["white"]
    black = records["black"]
    pawns = records["pawns"]
    knights = records["knights"]
    bishops = records["bishops"]
    rooks = records["rooks"]
    queens = records["queens"]
    kings = records["kings"]
    stm = records["side_to_move"].astype(np.int32)

    wk_sq = _ctz64_vec(white & kings)
    bk_sq = _ctz64_vec(black & kings)
    if buckets == 1:
        w_bucket = np.zeros(n, dtype=np.int32)
        b_bucket = np.zeros(n, dtype=np.int32)
        w_flip = np.zeros(n, dtype=np.int32)
        b_flip = np.zeros(n, dtype=np.int32)
    else:
        w_bucket = _king_bucket_vec(wk_sq)
        b_bucket = _king_bucket_vec(bk_sq ^ 56)
        w_flip = np.where((wk_sq & 4) != 0, 7, 0)
        b_flip = np.where((bk_sq & 4) != 0, 7, 0)

    w_base = w_bucket * 768
    b_base = b_bucket * 768

    w_idx = np.full((n, max_pieces), pad_idx, dtype=np.uint16)
    b_idx = np.full((n, max_pieces), pad_idx, dtype=np.uint16)
    counts = np.zeros(n, dtype=np.int32)

    piece_bbs = [pawns, knights, bishops, rooks, queens, kings]
    row_arange = np.arange(n, dtype=np.int32)

    # Iterate 12 piece-color bitboards (fast vectorized inner loop over set bits)
    for color_id, color_bb in enumerate((white, black)):
        for pt_zero, pt_bb in enumerate(piece_bbs):
            bb = (color_bb & pt_bb).copy()
            w_plane = ((color_id * 6) + pt_zero) << 6
            b_plane = (((1 ^ color_id) * 6) + pt_zero) << 6
            while True:
                active = np.nonzero(bb)[0]
                if len(active) == 0:
                    break
                abb = bb[active]
                sq = _ctz64_vec(abb)
                slot = counts[active]
                valid = slot < max_pieces
                if np.any(valid):
                    act_v = active[valid]
                    sq_v = sq[valid]
                    slot_v = slot[valid]
                    w_idx[act_v, slot_v] = (w_base[act_v] + w_plane + (sq_v ^ w_flip[act_v])).astype(np.uint16)
                    b_idx[act_v, slot_v] = (b_base[act_v] + b_plane + ((sq_v ^ 56) ^ b_flip[act_v])).astype(np.uint16)
                    counts[act_v] += 1
                bb[active] = abb & (abb - np.uint64(1))

    # Order by perspective: our_idx = white if stm==0 else black
    is_black = (stm == 1)[:, None]
    our_idx = np.where(is_black, b_idx, w_idx)
    their_idx = np.where(is_black, w_idx, b_idx)
    return our_idx, their_idx


class PruneNetWithNnueTap(nn.Module):
    """PruneNet combining scalar features with a learned linear bottleneck off Anak's frozen NNUE accumulator."""

    def __init__(
        self,
        ft_weight: torch.Tensor,  # [num_feat + 1, hidden_dim] float32 / 255.0 (last row = 0 pad)
        ft_bias: torch.Tensor,    # [hidden_dim] float32 / 255.0
        scalar_dim: int,
        tap_dim: int,
        hidden_dims: list[int],
    ) -> None:
        super().__init__()
        self.hidden_dim = ft_weight.shape[1]
        self.tap_dim = tap_dim
        self.scalar_dim = scalar_dim

        # Frozen NNUE feature transformer
        self.ft = nn.EmbeddingBag.from_pretrained(ft_weight, freeze=True, mode="sum", padding_idx=ft_weight.shape[0] - 1)
        self.register_buffer("ft_bias", ft_bias)

        # Trainable linear bottleneck: (ourAcc[1024], theirAcc[1024]) -> K
        self.acc_proj = nn.Linear(self.hidden_dim * 2, tap_dim)

        in_dim = scalar_dim + tap_dim
        layers: list[nn.Module] = []
        prev = in_dim
        for h in hidden_dims:
            layers.append(nn.Linear(prev, h))
            layers.append(SCReLU())
            prev = h
        layers.append(nn.Linear(prev, 2))
        self.net = nn.Sequential(*layers)
        self.skip = nn.Linear(in_dim, 2)

    def forward(self, x_scalar: torch.Tensor, our_idx: torch.Tensor, their_idx: torch.Tensor) -> torch.Tensor:
        with torch.no_grad():
            our_acc = torch.clamp(self.ft(our_idx) + self.ft_bias, 0.0, 1.0)
            their_acc = torch.clamp(self.ft(their_idx) + self.ft_bias, 0.0, 1.0)
            acc = torch.cat([our_acc, their_acc], dim=1)
        tap = self.acc_proj(acc)
        x = torch.cat([x_scalar, tap], dim=1)
        return self.net(x) + self.skip(x)


def eval_tap_model(
    model: nn.Module,
    X_val: torch.Tensor,
    our_val: torch.Tensor,
    their_val: torch.Tensor,
    y_fh_val: np.ndarray,
    y_fl_val: np.ndarray,
    sub_val: np.ndarray,
    depth_val: np.ndarray,
    device: torch.device,
    min_depth: int = 6,
) -> dict:
    model.eval()
    logits_list: list[np.ndarray] = []
    bs = 16384
    with torch.no_grad():
        for i in range(0, len(X_val), bs):
            xs = X_val[i : i + bs].to(device, non_blocking=True)
            oi = our_val[i : i + bs].to(device, dtype=torch.int64, non_blocking=True)
            ti = their_val[i : i + bs].to(device, dtype=torch.int64, non_blocking=True)
            logits_list.append(model(xs, oi, ti).cpu().numpy())
    logits = np.concatenate(logits_list, axis=0)
    probs = 1.0 / (1.0 + np.exp(-np.clip(logits, -20.0, 20.0)))

    mask = depth_val >= min_depth
    p_fh, p_fl = probs[mask, 0], probs[mask, 1]
    y_fh, y_fl = y_fh_val[mask], y_fl_val[mask]
    sub = sub_val[mask]

    fh_res = compute_node_savings_at_precision(p_fh, y_fh, sub)
    fl_res = compute_node_savings_at_precision(p_fl, y_fl, sub)

    comb: dict[str, dict[str, float]] = {}
    total_nodes = float(np.sum(sub))
    for k in ("0.990", "0.995", "0.999"):
        t_fh, t_fl = fh_res[k]["thresh"], fl_res[k]["thresh"]
        cut_fh = p_fh >= t_fh
        cut_fl = (p_fl >= t_fl) & (~cut_fh)
        cut_any = cut_fh | cut_fl
        correct = (cut_fh & (y_fh == 1)) | (cut_fl & (y_fl == 1))
        n_cut, n_ok = int(np.sum(cut_any)), int(np.sum(correct))
        comb[k] = {
            "nodes_saved_pct": float(100.0 * np.sum(sub[cut_any]) / max(total_nodes, 1.0)),
            "coverage_pct": float(100.0 * n_cut / max(len(sub), 1)),
            "actual_prec": float(n_ok / max(n_cut, 1)),
            "fp": n_cut - n_ok,
        }

    eps = 1e-6
    bce_fh = -(y_fh * np.log(np.clip(p_fh, eps, 1 - eps)) + (1 - y_fh) * np.log(np.clip(1 - p_fh, eps, 1 - eps)))
    bce_fl = -(y_fl * np.log(np.clip(p_fl, eps, 1 - eps)) + (1 - y_fl) * np.log(np.clip(1 - p_fl, eps, 1 - eps)))
    w_sub = np.log1p(sub.astype(np.float64))
    wbce = float(np.sum(w_sub * (bce_fh + bce_fl)) / (2.0 * np.sum(w_sub)))
    return {"wbce": wbce, "fh": fh_res, "fl": fl_res, "combined": comb}


def main() -> None:
    parser = argparse.ArgumentParser(description="Stage 2 Option A: Tapped NNUE Accumulator ablation.")
    parser.add_argument("--data-dir", type=Path, default=Path("training/data/prune_telemetry_v1"))
    parser.add_argument("--nnue", type=Path, default=Path("networks/anak.nnue"))
    parser.add_argument("--out-dir", type=Path, default=Path("training/prune_nn/artifacts"))
    parser.add_argument("--epochs", type=int, default=12)
    parser.add_argument("--fp-weight", type=float, default=10.0)
    args = parser.parse_args()

    device = torch.device("cuda" if torch.cuda.is_available() else "cpu")
    print(f"Device: {device} | Loading NNUE FT from {args.nnue}...")
    ft_w_i16, ft_b_i16, buckets, hidden_dim = load_anak_nnue_ft(args.nnue)
    print(f"Loaded NNUE FT: buckets={buckets}, hidden_dim={hidden_dim}")

    # Pad one zero row for EmbeddingBag padding_idx
    ft_w = np.zeros((ft_w_i16.shape[0] + 1, hidden_dim), dtype=np.float32)
    ft_w[:-1] = ft_w_i16.astype(np.float32) / 255.0
    ft_b = ft_b_i16.astype(np.float32) / 255.0
    ft_w_t = torch.from_numpy(ft_w)
    ft_b_t = torch.from_numpy(ft_b)

    # Load keep_idx from scalar sweep if available
    sweep_json = args.out_dir / "stage2_scalar_sweep.json"
    if sweep_json.exists():
        keep_idx = json.loads(sweep_json.read_text(encoding="utf-8"))["keep_idx"]
    else:
        keep_idx = list(range(len(FEATURE_NAMES)))
    print(f"Using {len(keep_idx)} scalar features: {[FEATURE_NAMES[i] for i in keep_idx]}")

    train_rec = load_split_records(args.data_dir / "train")
    val_rec = load_split_records(args.data_dir / "val")

    t0 = time.perf_counter()
    our_tr, their_tr = extract_halfkp_indices(train_rec, buckets=buckets)
    our_va, their_va = extract_halfkp_indices(val_rec, buckets=buckets)
    print(f"Extracted HalfKP indices for train ({len(train_rec):,}) & val ({len(val_rec):,}) in {time.perf_counter() - t0:.1f}s")

    X_train = torch.from_numpy(np.array(train_rec["features"][:, keep_idx], dtype=np.float32, copy=True))
    y_train = torch.from_numpy(
        np.stack([(train_rec["outcome"] == 1).astype(np.float32), (train_rec["outcome"] == 0).astype(np.float32)], axis=1)
    )
    inv_p = 1.0 / np.clip(train_rec["sample_prob"].astype(np.float32), 0.05, 1.0)
    w_raw = inv_p * np.log1p(np.maximum(train_rec["subtree_nodes"].astype(np.float32), 0.0))
    w_train = torch.from_numpy(w_raw / np.mean(w_raw))

    X_val = torch.from_numpy(np.array(val_rec["features"][:, keep_idx], dtype=np.float32, copy=True))
    y_fh_val = (val_rec["outcome"] == 1).astype(np.int32)
    y_fl_val = (val_rec["outcome"] == 0).astype(np.int32)
    sub_val = val_rec["subtree_nodes"].astype(np.int64)
    depth_val = val_rec["depth"].astype(np.int32)

    our_tr_t = torch.from_numpy(our_tr)
    their_tr_t = torch.from_numpy(their_tr)
    our_va_t = torch.from_numpy(our_va)
    their_va_t = torch.from_numpy(their_va)

    results: list[dict] = []
    print("\n=== Option A: Tapped NNUE Accumulator Sweep (Val d>=6) ===")
    print(f"{'Model':<22} {'TapK':>5} {'wBCE':>7} {'@99.0%':>8} {'@99.5%':>8} {'@99.9%':>8} {'FH@99.5':>8} {'FL@99.5':>8} {'Time':>6}")

    configs = [
        ("tap4_small_24x16", 4, [24, 16]),
        ("tap8_small_24x16", 8, [24, 16]),
        ("tap16_med_48x24", 16, [48, 24]),
    ]

    for name, tap_k, hdims in configs:
        torch.manual_seed(42)
        model = PruneNetWithNnueTap(ft_w_t, ft_b_t, len(keep_idx), tap_k, hdims).to(device)
        opt = torch.optim.AdamW([p for p in model.parameters() if p.requires_grad], lr=2e-3, weight_decay=2e-4)
        sched = torch.optim.lr_scheduler.CosineAnnealingLR(opt, T_max=args.epochs)

        n = len(X_train)
        bs = 4096
        t_start = time.perf_counter()
        best_s995 = -1.0
        best_m: dict = {}
        best_state = None

        for ep in range(args.epochs):
            model.train()
            perm = torch.randperm(n)
            for i in range(0, n, bs):
                idx = perm[i : i + bs]
                xs = X_train[idx].to(device, non_blocking=True)
                oi = our_tr_t[idx].to(device, dtype=torch.int64, non_blocking=True)
                ti = their_tr_t[idx].to(device, dtype=torch.int64, non_blocking=True)
                yb = y_train[idx].to(device, non_blocking=True)
                wb = w_train[idx].to(device, non_blocking=True)

                logits = model(xs, oi, ti)
                bce = F.binary_cross_entropy_with_logits(logits, yb, reduction="none")
                asym = torch.where(yb < 0.5, torch.full_like(bce, args.fp_weight), torch.ones_like(bce))
                loss = (bce * asym * wb.unsqueeze(1)).mean()

                opt.zero_grad(set_to_none=True)
                loss.backward()
                opt.step()
            sched.step()

            if ep in (args.epochs // 2, args.epochs - 1):
                m = eval_tap_model(model, X_val, our_va_t, their_va_t, y_fh_val, y_fl_val, sub_val, depth_val, device)
                if m["combined"]["0.995"]["nodes_saved_pct"] > best_s995:
                    best_s995 = m["combined"]["0.995"]["nodes_saved_pct"]
                    best_m = m
                    best_state = {k: v.detach().cpu().clone() for k, v in model.state_dict().items() if not k.startswith("ft.")}

        elapsed = time.perf_counter() - t_start
        best_m["name"] = name
        best_m["tap_k"] = tap_k
        best_m["hidden_dims"] = hdims
        best_m["keep_idx"] = keep_idx
        best_m["train_secs"] = elapsed
        results.append(best_m)

        c = best_m["combined"]
        print(
            f"{name:<22} {tap_k:>5d} {best_m['wbce']:>7.4f} "
            f"{c['0.990']['nodes_saved_pct']:>7.2f}% {c['0.995']['nodes_saved_pct']:>7.2f}% {c['0.999']['nodes_saved_pct']:>7.2f}% "
            f"{best_m['fh']['0.995']['nodes_saved_pct']:>7.2f}% {best_m['fl']['0.995']['nodes_saved_pct']:>7.2f}% "
            f"{elapsed:>5.1f}s"
        )
        if best_state is not None:
            torch.save(
                {"state_dict": best_state, "keep_idx": keep_idx, "tap_k": tap_k, "hidden_dims": hdims},
                args.out_dir / f"{name}.pt",
            )

    (args.out_dir / "stage2_option_a_sweep.json").write_text(json.dumps(results, indent=2), encoding="utf-8")
    print(f"\nSaved Option A results to {args.out_dir / 'stage2_option_a_sweep.json'}")


if __name__ == "__main__":
    main()
