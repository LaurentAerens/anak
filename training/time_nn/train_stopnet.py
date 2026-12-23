import argparse
import glob
import json
import os
import struct
import numpy as np
import torch
import torch.nn as nn
from torch.utils.data import DataLoader, TensorDataset

FEATURE_COUNT = 18
RECORD_SIZE = 88
RECORD_DTYPE = np.dtype([
    ("depth", "<u2"),
    ("changed_deeper", "u1"),
    ("has_next_iter", "u1"),
    ("next_iter_log_ratio", "<f4"),
    ("iter_ms", "<i4"),
    ("next_iter_ms", "<i4"),
    ("features", "<f4", (FEATURE_COUNT,)),
])
assert RECORD_DTYPE.itemsize == RECORD_SIZE, f"Expected {RECORD_SIZE}, got {RECORD_DTYPE.itemsize}"


class ClippedReLU(nn.Module):
    def forward(self, x):
        return torch.clamp(x, 0.0, 1.0)


class SCReLU(nn.Module):
    def forward(self, x):
        c = torch.clamp(x, 0.0, 1.0)
        return c * c


class StopNetMLP(nn.Module):
    def __init__(self, in_dim=FEATURE_COUNT, h1=32, h2=16, out_dim=2, act="crelu"):
        super().__init__()
        self.layers = nn.ModuleList([
            nn.Linear(in_dim, h1),
            nn.Linear(h1, h2),
            nn.Linear(h2, out_dim),
        ])
        self.act_name = act
        self.act = SCReLU() if act == "screlu" else ClippedReLU()

    def forward(self, x):
        for i, layer in enumerate(self.layers):
            x = layer(x)
            if i < len(self.layers) - 1:
                x = self.act(x)
        return x


def roc_auc_numpy(y_true: np.ndarray, y_score: np.ndarray) -> float:
    order = np.argsort(y_score)
    y_sorted = y_true[order]
    n_pos = y_sorted.sum()
    n_neg = len(y_sorted) - n_pos
    if n_pos == 0 or n_neg == 0:
        return 0.5
    ranks = np.arange(1, len(y_sorted) + 1, dtype=np.float64)
    return float((ranks[y_sorted == 1].sum() - n_pos * (n_pos + 1) / 2.0) / (n_pos * n_neg))


def load_shards(data_dir: str):
    paths = sorted(glob.glob(os.path.join(data_dir, "*.sbin")))
    if not paths:
        raise FileNotFoundError(f"No .sbin shards found in {data_dir}")
    chunks = []
    for p in paths:
        sz = os.path.getsize(p)
        n = sz // RECORD_SIZE
        if n > 0:
            chunks.append(np.fromfile(p, dtype=RECORD_DTYPE, count=n))
    data = np.concatenate(chunks)
    # Filter NaN/Inf just in case
    finite = np.isfinite(data["features"]).all(axis=1) & np.isfinite(data["next_iter_log_ratio"])
    data = data[finite]
    print(f"Loaded {len(paths)} shards: {len(data):,} valid iteration records")
    return data


def export_aspn(model: StopNetMLP, out_path: str, version: int = 1):
    os.makedirs(os.path.dirname(out_path), exist_ok=True)
    layer_sizes = [model.layers[0].in_features] + [l.out_features for l in model.layers]
    with open(out_path, "wb") as f:
        if version == 2:
            flags = 1 if model.act_name == "screlu" else 0
            f.write(struct.pack("<IIIII", 0x4E505341, 2, flags, FEATURE_COUNT, len(model.layers)))
        else:
            # Magic "ASPN", version=1, num_features=18, num_layers=3
            f.write(struct.pack("<IIII", 0x4E505341, 1, FEATURE_COUNT, len(model.layers)))
        for sz in layer_sizes:
            f.write(struct.pack("<I", sz))
        for layer in model.layers:
            w = layer.weight.detach().cpu().numpy().astype("<f4")
            b = layer.bias.detach().cpu().numpy().astype("<f4")
            f.write(w.tobytes(order="C"))
            f.write(b.tobytes(order="C"))
    print(f"Exported ASPN v{version} binary: {out_path} ({os.path.getsize(out_path):,} bytes)")


def build_search_groups(data: np.ndarray) -> np.ndarray:
    """Assigns a monotonically increasing search ID to consecutive plies of the same search."""
    n = len(data)
    is_new_search = np.zeros(n, dtype=bool)
    is_new_search[0] = True
    is_new_search[1:] = (data["has_next_iter"][:-1] == 0) | (data["depth"][1:] != data["depth"][:-1] + 1)
    return np.cumsum(is_new_search) - 1


def extract_node_log_ratio(data: np.ndarray) -> tuple[np.ndarray, np.ndarray]:
    """Derives exact log(nextIterNodes / iterNodes) from row i+1's feature[7] within each search."""
    n = len(data)
    has_next = np.zeros(n, dtype=bool)
    has_next[:-1] = (data["has_next_iter"][:-1] == 1) & (data["depth"][1:] == data["depth"][:-1] + 1)
    ratio = np.zeros(n, dtype=np.float32)
    ratio[:-1][has_next[:-1]] = data["features"][1:, 7][has_next[:-1]]
    return has_next.astype(np.float32), ratio


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--data-dir", default="training/data/stop_telemetry")
    ap.add_argument("--out-bin", default="networks/stopnet.bin")
    ap.add_argument("--out-parity", default="training/time_nn/artifacts/stopnet_parity.json")
    ap.add_argument("--target-mode", choices=["nodes", "ms"], default="nodes")
    ap.add_argument("--hidden", default="32,16")
    ap.add_argument("--act", choices=["crelu", "screlu"], default="crelu")
    ap.add_argument("--version", type=int, choices=[1, 2], default=1)
    ap.add_argument("--epochs", type=int, default=20)
    ap.add_argument("--batch-size", type=int, default=2048)
    ap.add_argument("--lr", type=float, default=3e-3)
    ap.add_argument("--seed", type=int, default=42)
    args = ap.parse_args()

    torch.manual_seed(args.seed)
    np.random.seed(args.seed)
    device = torch.device("cuda" if torch.cuda.is_available() else "cpu")

    data = load_shards(args.data_dir)
    X = data["features"].astype(np.float32)
    y_chg = data["changed_deeper"].astype(np.float32)

    if args.target_mode == "nodes":
        y_has_next, y_ratio = extract_node_log_ratio(data)
    else:
        y_has_next = data["has_next_iter"].astype(np.float32)
        y_ratio = data["next_iter_log_ratio"].astype(np.float32)

    search_ids = build_search_groups(data)
    n_searches = int(search_ids[-1]) + 1
    print(f"Target mode: {args.target_mode} | Searches: {n_searches:,} | Overall change rate: {y_chg.mean():.4f} | has_next rate: {y_has_next.mean():.4f}")

    # Strict search-grouped 90/10 split (prevents intra-search ply leakage)
    rng = np.random.default_rng(args.seed)
    shuffled_searches = rng.permutation(n_searches)
    val_cut = max(1, int(n_searches * 0.1))
    val_mask_by_search = np.zeros(n_searches, dtype=bool)
    val_mask_by_search[shuffled_searches[:val_cut]] = True
    is_val = val_mask_by_search[search_ids]
    tr_idx = np.flatnonzero(~is_val)
    va_idx = np.flatnonzero(is_val)
    print(f"Grouped split: train={len(tr_idx):,} rows ({n_searches - val_cut:,} searches) | val={len(va_idx):,} rows ({val_cut:,} searches)")

    train_ds = TensorDataset(
        torch.from_numpy(X[tr_idx]),
        torch.from_numpy(y_chg[tr_idx]),
        torch.from_numpy(y_has_next[tr_idx]),
        torch.from_numpy(y_ratio[tr_idx]),
    )
    train_loader = DataLoader(train_ds, batch_size=args.batch_size, shuffle=True, drop_last=False)

    X_va = torch.from_numpy(X[va_idx]).to(device)
    y_chg_va_np = y_chg[va_idx]
    y_has_va_np = y_has_next[va_idx] > 0.5
    y_rat_va_np = y_ratio[va_idx]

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
        tot_loss = 0.0
        n_batches = 0
        for bx, bc, bhn, br in train_loader:
            bx = bx.to(device)
            bc = bc.to(device)
            bhn = bhn.to(device)
            br = br.to(device)

            out = model(bx)
            loss_chg = bce(out[:, 0], bc)
            mask_sum = bhn.sum().clamp(min=1.0)
            loss_rat = (huber(out[:, 1], br) * bhn).sum() / mask_sum
            loss = loss_chg + 0.5 * loss_rat

            opt.zero_grad()
            loss.backward()
            opt.step()
            tot_loss += loss.item()
            n_batches += 1
        sched.step()

        model.eval()
        with torch.no_grad():
            vo = model(X_va).cpu().numpy()
        probs = 1.0 / (1.0 + np.exp(-np.clip(vo[:, 0], -20, 20)))
        auc = roc_auc_numpy(y_chg_va_np, probs)
        acc = float(((probs >= 0.5) == (y_chg_va_np >= 0.5)).mean())
        brier = float(((probs - y_chg_va_np) ** 2).mean())

        if y_has_va_np.any():
            r_pred = vo[y_has_va_np, 1]
            r_true = y_rat_va_np[y_has_va_np]
            mae = float(np.abs(r_pred - r_true).mean())
            ss_res = ((r_pred - r_true) ** 2).sum()
            ss_tot = ((r_true - r_true.mean()) ** 2).sum() + 1e-8
            r2 = float(1.0 - ss_res / ss_tot)
        else:
            mae, r2 = 0.0, 0.0

        if auc > best_auc:
            best_auc = auc
            best_state = {k: v.detach().cpu().clone() for k, v in model.state_dict().items()}

        if ep == 1 or ep % 5 == 0 or ep == args.epochs:
            print(f"[Epoch {ep:2d}/{args.epochs}] loss={tot_loss/n_batches:.4f} | chg_AUC={auc:.4f} acc={acc:.4f} brier={brier:.4f} | iter_MAE={mae:.4f} R2={r2:.4f}")

    model.load_state_dict(best_state)
    model.eval()
    export_aspn(model, args.out_bin, version=args.version)

    # Export 10 parity vectors
    os.makedirs(os.path.dirname(args.out_parity), exist_ok=True)
    cases = []
    with torch.no_grad():
        sample_x = X[va_idx[:10]]
        sample_o = model(torch.from_numpy(sample_x).to(device)).cpu().numpy()
    for i in range(len(sample_x)):
        cases.append({
            "features_18": [float(v) for v in sample_x[i]],
            "expected_output": [float(sample_o[i, 0]), float(sample_o[i, 1])],
        })
    with open(args.out_parity, "w") as f:
        json.dump({"cases": cases}, f, indent=2)
    print(f"Exported parity vectors: {args.out_parity} (best_AUC={best_auc:.4f})")


if __name__ == "__main__":
    main()
