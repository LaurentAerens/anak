"""Phase 5.1 — ScaleNet: Tiny Endgame Drawishness / Eval Scaler MLP.

Trains a tiny 16 -> 24 -> 12 -> 1 SCReLU MLP directly end-to-end against true
game outcomes (WDL) on millions of real endgame positions (`piece_count <= 14`)
from `endgame_flair_100m.v2bin`:

    loss = BCE(sigmoid(scale(x) * score_cp / K), wdl / 2.0)

where `scale(x) = 0.25 + 0.95 * sigmoid(raw_out)` is bounded in [0.25, 1.20].

Exports an ultra-compact `ASCL` binary (~2 KB) plus PyTorch parity test vectors
for exact C# SIMD verification in `ScaleNet.cs`.
"""

from __future__ import annotations

import argparse
import json
import math
import struct
import time
from pathlib import Path

import numpy as np
import torch
import torch.nn as nn
import torch.nn.functional as F

HEADER_SIZE = 64
REC_SIZE = 136
REC_DTYPE = np.dtype(
    [
        ("our_idx", "<u2", (32,)),
        ("their_idx", "<u2", (32,)),
        ("score_cp", "<i2"),
        ("wdl", "u1"),
        ("output_bucket", "u1"),
        ("piece_count", "u1"),
        ("our_count", "u1"),
        ("their_count", "u1"),
        ("ply", "u1"),
    ],
    align=False,
)
assert REC_DTYPE.itemsize == REC_SIZE

NUM_FEATURES = 16
ASCL_MAGIC = 0x4C435341  # "ASCL" little-endian
ASCL_VERSION = 1


class SCReLU(nn.Module):
    def forward(self, x: torch.Tensor) -> torch.Tensor:
        return torch.clamp(x, 0.0, 1.0).square()


class ScaleNetModel(nn.Module):
    def __init__(self, in_features: int = NUM_FEATURES, h1: int = 24, h2: int = 12) -> None:
        super().__init__()
        self.h1 = h1
        self.h2 = h2
        self.fc1 = nn.Linear(in_features, h1)
        self.fc2 = nn.Linear(h1, h2)
        self.fc3 = nn.Linear(h2, 1)
        self.act = SCReLU()
        # Initialize output bias so initial scale ~= 1.0 (0.25 + 0.95 * sigmoid(1.32) ~= 1.00)
        nn.init.constant_(self.fc3.bias, 1.32)
        nn.init.zeros_(self.fc3.weight)

    def forward_raw(self, x: torch.Tensor) -> torch.Tensor:
        z = self.act(self.fc1(x))
        z = self.act(self.fc2(z))
        return self.fc3(z).squeeze(-1)

    def forward(self, x: torch.Tensor) -> torch.Tensor:
        # Maps raw output smoothly to [0.25, 1.20]
        return 0.25 + 0.95 * torch.sigmoid(self.forward_raw(x))


def extract_features_vectorized(recs: np.ndarray) -> tuple[np.ndarray, np.ndarray, np.ndarray]:
    """Vectorized extraction of the 16 color-symmetric stronger-side endgame features."""
    n = len(recs)
    idx = recs["our_idx"]  # (N, 32) uint16, 0xFFFF = empty
    valid = idx != 0xFFFF
    local = np.where(valid, idx % 768, 0)
    slot = np.where(valid, local >> 6, 15)  # 0..5 = our P..K, 6..11 = their P..K, 15 = empty
    sq = local & 63
    rank = sq >> 3
    file_ = sq & 7
    sq_color = (rank + file_) & 1  # 0 or 1

    # Piece counts for our (0..4) and their (6..10)
    our_p = (slot == 0).sum(axis=1).astype(np.float32)
    our_n = (slot == 1).sum(axis=1).astype(np.float32)
    our_b = (slot == 2).sum(axis=1).astype(np.float32)
    our_r = (slot == 3).sum(axis=1).astype(np.float32)
    our_q = (slot == 4).sum(axis=1).astype(np.float32)

    th_p = (slot == 6).sum(axis=1).astype(np.float32)
    th_n = (slot == 7).sum(axis=1).astype(np.float32)
    th_b = (slot == 8).sum(axis=1).astype(np.float32)
    th_r = (slot == 9).sum(axis=1).astype(np.float32)
    th_q = (slot == 10).sum(axis=1).astype(np.float32)

    # Opposite-colored bishops: our_b == 1 and th_b == 1 and bishop colors differ
    our_b_col = np.where(slot == 2, sq_color, 0).sum(axis=1)
    th_b_col = np.where(slot == 8, sq_color, 0).sum(axis=1)
    is_ocb = ((our_b == 1) & (th_b == 1) & (our_b_col != th_b_col)).astype(np.float32)

    # Max pawn rank from each side's own perspective (our pawns advance toward rank 7; their pawns toward rank 0)
    our_p_mask = slot == 0
    th_p_mask = slot == 6
    our_max_rank = np.where(our_p_mask, rank, 0).max(axis=1).astype(np.float32)
    th_max_rank = np.where(th_p_mask, 7 - rank, 0).max(axis=1).astype(np.float32)

    # Pawn file span (max_file - min_file) for each side (0 if <= 1 pawn)
    our_f_max = np.where(our_p_mask, file_, 0).max(axis=1)
    our_f_min = np.where(our_p_mask, file_, 7).min(axis=1)
    our_f_span = np.where(our_p > 1, our_f_max - our_f_min, 0).astype(np.float32)

    th_f_max = np.where(th_p_mask, file_, 0).max(axis=1)
    th_f_min = np.where(th_p_mask, file_, 7).min(axis=1)
    th_f_span = np.where(th_p > 1, th_f_max - th_f_min, 0).astype(np.float32)

    score = recs["score_cp"].astype(np.float32)
    wdl = recs["wdl"].astype(np.float32) * 0.5  # 0.0, 0.5, 1.0
    us_stronger = score >= 0.0

    # Flip perspective to stronger side (S) vs weaker side (W)
    sP = np.where(us_stronger, our_p, th_p)
    wP = np.where(us_stronger, th_p, our_p)
    sN = np.where(us_stronger, our_n, th_n)
    wN = np.where(us_stronger, th_n, our_n)
    sB = np.where(us_stronger, our_b, th_b)
    wB = np.where(us_stronger, th_b, our_b)
    sR = np.where(us_stronger, our_r, th_r)
    wR = np.where(us_stronger, th_r, our_r)
    sQ = np.where(us_stronger, our_q, th_q)
    wQ = np.where(us_stronger, th_q, our_q)
    s_max_rank = np.where(us_stronger, our_max_rank, th_max_rank)
    s_f_span = np.where(us_stronger, our_f_span, th_f_span)

    non_pawn = np.maximum(0.0, recs["piece_count"].astype(np.float32) - sP - wP - 2.0)
    abs_score = np.abs(score)

    X = np.stack(
        [
            np.minimum(sP, 8.0) / 8.0,
            np.minimum(wP, 8.0) / 8.0,
            np.minimum(sN, 2.0) / 2.0,
            np.minimum(wN, 2.0) / 2.0,
            np.minimum(sB, 2.0) / 2.0,
            np.minimum(wB, 2.0) / 2.0,
            np.minimum(sR, 2.0) / 2.0,
            np.minimum(wR, 2.0) / 2.0,
            np.minimum(sQ, 2.0),
            np.minimum(wQ, 2.0),
            is_ocb,
            (sP == 0).astype(np.float32),
            np.clip(s_max_rank, 0.0, 6.0) / 6.0,
            np.clip(s_f_span, 0.0, 7.0) / 7.0,
            np.clip(non_pawn, 0.0, 12.0) / 12.0,
            np.minimum(abs_score, 800.0) / 800.0,
        ],
        axis=1,
    ).astype(np.float32)

    return X, score, wdl


def export_ascl(model: ScaleNetModel, out_path: Path) -> int:
    out_path.parent.mkdir(parents=True, exist_ok=True)
    buf = bytearray()
    buf += struct.pack("<IIIII", ASCL_MAGIC, ASCL_VERSION, NUM_FEATURES, model.h1, model.h2)
    for layer in (model.fc1, model.fc2, model.fc3):
        w = layer.weight.detach().cpu().numpy().astype("<f4").ravel()
        b = layer.bias.detach().cpu().numpy().astype("<f4").ravel()
        buf += w.tobytes()
        buf += b.tobytes()
    out_path.write_bytes(buf)
    return len(buf)


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--data", default="training/data/endgame_flair_100m.v2bin")
    ap.add_argument("--samples", type=int, default=2_500_000, help="Strided sample count from v2bin")
    ap.add_argument("--max-pieces", type=int, default=14)
    ap.add_argument("--h1", type=int, default=24)
    ap.add_argument("--h2", type=int, default=12)
    ap.add_argument("--epochs", type=int, default=12)
    ap.add_argument("--batch-size", type=int, default=8192)
    ap.add_argument("--out-bin", default="training/time_nn/artifacts/scalenet_v1.bin")
    ap.add_argument("--out-parity", default="training/time_nn/artifacts/scalenet_parity.json")
    ap.add_argument("--seed", type=int, default=42)
    args = ap.parse_args()

    t0 = time.perf_counter()
    p = Path(args.data)
    total_recs = (p.stat().st_size - HEADER_SIZE) // REC_SIZE
    stride = max(1, total_recs // args.samples)
    print(f"[+] Memory-mapping {p.name}: {total_recs:,} total records | stride={stride} (~{total_recs//stride:,} raw)")

    mm = np.memmap(p, dtype=REC_DTYPE, mode="r", offset=HEADER_SIZE, shape=(total_recs,))
    sub = np.array(mm[::stride])
    mask = (sub["piece_count"] <= args.max_pieces) & (np.abs(sub["score_cp"]) <= 1500) & (sub["wdl"] <= 2)
    recs = sub[mask]
    print(f"[+] Filtered to {len(recs):,} endgame positions (piece_count <= {args.max_pieces}) in {time.perf_counter()-t0:.1f}s")

    X, score, wdl = extract_features_vectorized(recs)
    device = torch.device("cuda" if torch.cuda.is_available() else "cpu")

    # 90/10 split (contiguous tail validation to prevent leakage)
    n_val = max(10_000, int(len(X) * 0.10))
    n_tr = len(X) - n_val

    x_tr = torch.from_numpy(X[:n_tr]).to(device)
    s_tr = torch.from_numpy(score[:n_tr]).to(device)
    w_tr = torch.from_numpy(wdl[:n_tr]).to(device)

    x_va = torch.from_numpy(X[n_tr:]).to(device)
    s_va = torch.from_numpy(score[n_tr:]).to(device)
    w_va = torch.from_numpy(wdl[n_tr:]).to(device)

    # Step 1: Fit optimal baseline logistic K for constant scale=1.0
    k_param = torch.tensor(400.0, device=device, requires_grad=True)
    opt_k = torch.optim.Adam([k_param], lr=5.0)
    for _ in range(150):
        pred = torch.sigmoid(s_tr / k_param)
        loss = F.binary_cross_entropy(pred, w_tr)
        opt_k.zero_grad()
        loss.backward()
        opt_k.step()
    K = float(k_param.detach().cpu().item())
    with torch.no_grad():
        base_bce = float(F.binary_cross_entropy(torch.sigmoid(s_va / K), w_va).item())
        base_brier = float(((torch.sigmoid(s_va / K) - w_va) ** 2).mean().item())
    print(f"[+] Baseline (scale=1.0, fitted K={K:.1f}): val BCE={base_bce:.6f} | Brier={base_brier:.6f}")

    # Step 2: Train ScaleNet end-to-end against WDL with fixed K
    torch.manual_seed(args.seed)
    model = ScaleNetModel(NUM_FEATURES, args.h1, args.h2).to(device)
    opt = torch.optim.AdamW(model.parameters(), lr=3e-3, weight_decay=1e-4)
    sched = torch.optim.lr_scheduler.CosineAnnealingLR(opt, T_max=args.epochs, eta_min=1e-4)

    best_bce = base_bce
    best_state = None
    for ep in range(1, args.epochs + 1):
        model.train()
        perm = torch.randperm(n_tr, device=device)
        for i in range(0, n_tr, args.batch_size):
            idx_b = perm[i : i + args.batch_size]
            sc = model(x_tr[idx_b])
            pred = torch.sigmoid((sc * s_tr[idx_b]) / K)
            loss = F.binary_cross_entropy(pred, w_tr[idx_b])
            opt.zero_grad(set_to_none=True)
            loss.backward()
            opt.step()
        sched.step()

        model.eval()
        with torch.no_grad():
            sc_va = model(x_va)
            p_va = torch.sigmoid((sc_va * s_va) / K)
            va_bce = float(F.binary_cross_entropy(p_va, w_va).item())
            va_brier = float(((p_va - w_va) ** 2).mean().item())
        if va_bce < best_bce:
            best_bce = va_bce
            best_state = {k: v.detach().cpu().clone() for k, v in model.state_dict().items()}
        if ep in (1, 3, 6, 9, args.epochs):
            print(
                f"  [Ep {ep:2d}/{args.epochs}] val BCE={va_bce:.6f} (delta={va_bce - base_bce:+.6f}) | "
                f"Brier={va_brier:.6f} | scale mean={sc_va.mean().item():.3f} std={sc_va.std().item():.3f}"
            )

    assert best_state is not None
    model.load_state_dict(best_state)
    model.eval()

    # Diagnostic check on textbook endgame buckets in validation set
    with torch.no_grad():
        sc_va = model(x_va).cpu().numpy()
    Xv = X[n_tr:]
    print("\n=== LEARNED SCALENET DIAGNOSTICS (VALIDATION) ===")
    for label, m in [
        ("OCB (pure, no R/Q)", (Xv[:, 10] > 0.5) & (Xv[:, 6] == 0) & (Xv[:, 7] == 0) & (Xv[:, 8] == 0) & (Xv[:, 9] == 0)),
        ("OCB + Rooks", (Xv[:, 10] > 0.5) & ((Xv[:, 6] > 0) | (Xv[:, 7] > 0))),
        ("Stronger side 0 pawns", Xv[:, 11] > 0.5),
        ("Stronger side 1 pawn", np.isclose(Xv[:, 0], 1 / 8.0)),
        ("Rook endgame (R vs R)", (Xv[:, 6] == 0.5) & (Xv[:, 7] == 0.5) & (Xv[:, 2] == 0) & (Xv[:, 3] == 0) & (Xv[:, 4] == 0) & (Xv[:, 5] == 0) & (Xv[:, 8] == 0) & (Xv[:, 9] == 0)),
        ("Queen endgame (Q vs Q)", (Xv[:, 8] == 1.0) & (Xv[:, 9] == 1.0) & (Xv[:, 6] == 0) & (Xv[:, 7] == 0)),
        ("Pawn endgame (K+P vs K+P)", Xv[:, 14] == 0.0),
    ]:
        if m.sum() >= 50:
            print(f"  {label:28s} (n={m.sum():6,}): scale mean={sc_va[m].mean():.3f} p10={np.percentile(sc_va[m],10):.3f} p90={np.percentile(sc_va[m],90):.3f}")

    sz = export_ascl(model.cpu(), Path(args.out_bin))
    print(f"\n[+] Exported {args.out_bin} ({sz:,} bytes) in {time.perf_counter()-t0:.1f}s")

    # Export parity test vectors
    sx = Xv[:12]
    with torch.no_grad():
        sy = model(torch.from_numpy(sx)).numpy()
    Path(args.out_parity).write_text(
        json.dumps(
            {
                "model": "scalenet_v1",
                "cases": [
                    {"features": [round(float(v), 6) for v in sx[i]], "expected_scale": float(sy[i])}
                    for i in range(len(sx))
                ],
            },
            indent=2,
        ),
        encoding="utf-8",
    )
    print(f"[+] Wrote parity vectors to {args.out_parity}")


if __name__ == "__main__":
    main()
