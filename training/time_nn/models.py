"""PyTorch model definitions and compute estimators for Anak Time Management NN."""

from __future__ import annotations

from typing import Sequence

import torch
import torch.nn as nn


class ClippedReLU(nn.Module):
    """Hardware-friendly activation matching NNUE ClippedReLU: clamp(x, 0, 1)."""

    def forward(self, x: torch.Tensor) -> torch.Tensor:
        return torch.clamp(x, 0.0, 1.0)


class TimeManagementMLP(nn.Module):
    """Compact MLP predicting [log_soft_ratio, log_hard_ratio, target_depth_norm]."""

    def __init__(self, in_features: int, hidden_sizes: Sequence[int] = (), out_features: int = 3) -> None:
        super().__init__()
        self.in_features = int(in_features)
        self.hidden_sizes = [int(h) for h in hidden_sizes]
        self.out_features = int(out_features)
        self.layer_sizes = [self.in_features, *self.hidden_sizes, self.out_features]

        layers: list[nn.Module] = []
        for i in range(len(self.layer_sizes) - 1):
            layers.append(nn.Linear(self.layer_sizes[i], self.layer_sizes[i + 1]))
            if i < len(self.layer_sizes) - 2:
                layers.append(ClippedReLU())
        self.net = nn.Sequential(*layers)

    def forward(self, x: torch.Tensor) -> torch.Tensor:
        return self.net(x)

    def linear_layers(self) -> list[nn.Linear]:
        return [m for m in self.net if isinstance(m, nn.Linear)]

    def count_parameters(self) -> int:
        return sum(p.numel() for p in self.parameters())

    def estimate_flops(self) -> int:
        """Estimated FLOPs for a single root-move forward pass (2*MACs + hidden activations)."""
        flops = 0
        for i in range(len(self.layer_sizes) - 1):
            n_in, n_out = self.layer_sizes[i], self.layer_sizes[i + 1]
            flops += 2 * n_in * n_out  # multiply-add per weight
            if i < len(self.layer_sizes) - 2:
                flops += 2 * n_out  # clamp(0, 1)
        return flops

    def estimate_latency_ns(self) -> float:
        """Rough single-call C# .NET scalar/SIMD latency estimate in nanoseconds."""
        flops = self.estimate_flops()
        # ~35 ns fixed call overhead + ~0.25 ns per FLOP (unrolled SIMD / L1-resident weights)
        return round(35.0 + flops * 0.25, 1)


def model_label(hidden_sizes: Sequence[int]) -> str:
    if not hidden_sizes:
        return "Linear"
    return "MLP-" + "x".join(str(h) for h in hidden_sizes)


CANDIDATE_ARCHITECTURES: list[list[int]] = [
    [],           # Linear baseline: N -> 3
    [8],          # Tiny 1-layer
    [16],
    [32],
    [16, 8],      # Compact 2-layer
    [24, 16],
    [32, 16],
    [64, 32],     # Expressive root-only (still < 2 us per move)
    [128, 64],    # High-capacity accuracy ceiling (< 10 us per move)
]
