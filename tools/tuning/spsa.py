#!/usr/bin/env python3
"""
Anak Chess Engine — Simultaneous Perturbation Stochastic Approximation (SPSA) Tuning Harness.
Tunes search heuristics (LMR, NMP, RFP, Aspiration Windows) by executing fast-chess self-play matches.

Standard SPSA implementation based on Spall (1998) as used in Stockfish/Berserk/Ethereal.
Generates ready-to-copy C# code snippets for SearchHeuristics.cs and tracks progress in JSON.
"""

import argparse
from dataclasses import dataclass, asdict
from datetime import datetime
import json
import math
import os
from pathlib import Path
import random
import re
import subprocess
import sys
import time
from typing import Dict, List, Optional, Tuple


@dataclass
class SpsaParam:
    name: str
    default: float
    min_val: float
    max_val: float
    c: float        # Base perturbation magnitude
    a: float        # Base learning rate / step size
    current: float = 0.0
    best: float = 0.0

    def __post_init__(self):
        if self.current == 0.0:
            self.current = float(self.default)
        if self.best == 0.0:
            self.best = float(self.default)

    def clamp(self, val: float) -> float:
        return max(self.min_val, min(self.max_val, val))

    def current_int(self) -> int:
        return int(round(self.current))


# Target Tunable Parameters for Anak Search Heuristics (Synced to active v1.3.35 defaults)
DEFAULT_PARAMETERS: List[SpsaParam] = [
    SpsaParam(name="LmrBase", default=81.0, min_val=40.0, max_val=150.0, c=4.0, a=80.0),
    SpsaParam(name="LmrDivision", default=226.0, min_val=140.0, max_val=360.0, c=8.0, a=160.0),
    SpsaParam(name="RfpMargin", default=75.0, min_val=35.0, max_val=140.0, c=4.0, a=80.0),
    SpsaParam(name="RfpImprovingMultiplier", default=109.0, min_val=100.0, max_val=180.0, c=5.0, a=100.0),
    SpsaParam(name="RazorMargin", default=301.0, min_val=120.0, max_val=550.0, c=18.0, a=400.0),
    SpsaParam(name="NmpBase", default=4.0, min_val=1.0, max_val=6.0, c=0.5, a=5.0),
    SpsaParam(name="AspirationDelta", default=8.0, min_val=2.0, max_val=40.0, c=2.0, a=25.0),
    SpsaParam(name="SingularMargin", default=6.0, min_val=1.0, max_val=8.0, c=0.5, a=5.0),
    SpsaParam(name="QsDeltaMargin", default=190.0, min_val=80.0, max_val=380.0, c=12.0, a=220.0),
    SpsaParam(name="ScoreDropThreshold", default=45.0, min_val=15.0, max_val=120.0, c=4.0, a=100.0),
]

# High-impact Core Search Heuristics (all live at 1 thread, synced to v2.0.33)
CORE_PARAMETERS: List[SpsaParam] = [
    SpsaParam(name="LmrBase", default=83.0, min_val=40.0, max_val=150.0, c=3.0, a=60.0),
    SpsaParam(name="LmrDivision", default=220.0, min_val=140.0, max_val=350.0, c=6.0, a=120.0),
    SpsaParam(name="RfpMargin", default=76.0, min_val=40.0, max_val=140.0, c=3.0, a=60.0),
    SpsaParam(name="RfpImprovingMultiplier", default=108.0, min_val=100.0, max_val=180.0, c=4.0, a=80.0),
    SpsaParam(name="NmpBase", default=5.0, min_val=1.0, max_val=6.0, c=0.5, a=5.0),
    SpsaParam(name="AspirationDelta", default=11.0, min_val=2.0, max_val=40.0, c=2.0, a=25.0),
]

# Fractional 1024-Scaled LMR Parameters (synced to v2.0.33)
LMR_PARAMETERS: List[SpsaParam] = [
    SpsaParam(name="LmrBase", default=83.0, min_val=40.0, max_val=150.0, c=3.0, a=60.0),
    SpsaParam(name="LmrDivision", default=220.0, min_val=140.0, max_val=350.0, c=6.0, a=120.0),
    SpsaParam(name="LmrPv", default=1000.0, min_val=0.0, max_val=2048.0, c=96.0, a=15000.0),
    SpsaParam(name="LmrImproving", default=1039.0, min_val=0.0, max_val=2048.0, c=96.0, a=15000.0),
    SpsaParam(name="LmrCutNode", default=1014.0, min_val=0.0, max_val=2048.0, c=96.0, a=15000.0),
    SpsaParam(name="LmrTtCapture", default=1050.0, min_val=0.0, max_val=2048.0, c=96.0, a=15000.0),
    SpsaParam(name="LmrCounterMove", default=1026.0, min_val=0.0, max_val=2048.0, c=96.0, a=15000.0),
    SpsaParam(name="LmrKingRing", default=536.0, min_val=0.0, max_val=1536.0, c=64.0, a=8000.0),
    SpsaParam(name="LmrOpponentWorsening", default=248.0, min_val=0.0, max_val=1024.0, c=48.0, a=4500.0),
    SpsaParam(name="LmrStatDiv", default=9.0, min_val=2.0, max_val=24.0, c=1.0, a=10.0),
]

# Extensions, IIR & Singular Search Parameters (synced to v2.0.35)
EXTENSIONS_PARAMETERS: List[SpsaParam] = [
    SpsaParam(name="IirMinDepth", default=3.0, min_val=2.0, max_val=8.0, c=0.5, a=5.0),
    SpsaParam(name="IirDepthDiff", default=4.0, min_val=1.0, max_val=8.0, c=0.5, a=5.0),
    SpsaParam(name="SingularMargin", default=4.0, min_val=1.0, max_val=8.0, c=0.5, a=5.0),
    SpsaParam(name="NmpBase", default=5.0, min_val=1.0, max_val=6.0, c=0.5, a=5.0),
]

# Weakness Remediation Parameters (Syzygy Probing)
WEAKNESS_PARAMETERS: List[SpsaParam] = [
    SpsaParam(
        name="SyzygyProbeDepth",
        default=1.0,
        min_val=1.0,
        max_val=15.0,
        c=1.0,
        a=15.0,
    ),
]

# Batch B: History Dynamics & Correction History (synced to v2.0.36)
BATCH_B_PARAMETERS: List[SpsaParam] = [
    SpsaParam(name="HistoryBonusSlope", default=298.0, min_val=100.0, max_val=600.0, c=25.0, a=1000.0),
    SpsaParam(name="HistoryBonusOffset", default=251.0, min_val=0.0, max_val=600.0, c=25.0, a=1000.0),
    SpsaParam(name="HistoryMaxBonus", default=1995.0, min_val=500.0, max_val=4000.0, c=150.0, a=25000.0),
    SpsaParam(name="HistoryMaxMalus", default=2011.0, min_val=400.0, max_val=3000.0, c=150.0, a=25000.0),
    SpsaParam(name="HighMarginHistoryThreshold", default=140.0, min_val=40.0, max_val=350.0, c=15.0, a=350.0),
    SpsaParam(name="FailLowParentBonusPct", default=25.0, min_val=0.0, max_val=100.0, c=5.0, a=80.0),
    SpsaParam(name="CorrHistDivisor", default=2015.0, min_val=512.0, max_val=8192.0, c=128.0, a=15000.0),
    SpsaParam(name="CorrHistMax", default=131.0, min_val=16.0, max_val=256.0, c=8.0, a=1000.0),
    SpsaParam(name="HistoryThreshold", default=2125.0, min_val=1000.0, max_val=3500.0, c=120.0, a=15000.0),
]

# Batch Corr: Pawn Correction History Dynamics
BATCH_CORR_PARAMETERS: List[SpsaParam] = [
    SpsaParam(name="CorrHistDivisor", default=2031.0, min_val=512.0, max_val=8192.0, c=128.0, a=15000.0),
    SpsaParam(name="CorrHistMax", default=126.0, min_val=16.0, max_val=256.0, c=8.0, a=1000.0),
]

# Batch C: Dynamic Time Management Parameters (synced to TimeManager.cs)
TIME_PARAMETERS: List[SpsaParam] = [
    SpsaParam(name="TimeMovesToGo", default=30.0, min_val=15.0, max_val=65.0, c=3.0, a=75.0),
    SpsaParam(name="TimeIncFactor", default=81.0, min_val=25.0, max_val=100.0, c=5.0, a=120.0),
    SpsaParam(name="TimeHardMultiplier", default=180.0, min_val=120.0, max_val=260.0, c=8.0, a=200.0),
    SpsaParam(name="TimeSoftHardRatio", default=57.0, min_val=40.0, max_val=80.0, c=4.0, a=100.0),
    SpsaParam(name="TimeFlipScale", default=154.0, min_val=105.0, max_val=240.0, c=8.0, a=200.0),
    SpsaParam(name="TimeStableScale", default=72.0, min_val=45.0, max_val=100.0, c=5.0, a=120.0),
    SpsaParam(name="TimeScoreDropScale", default=139.0, min_val=105.0, max_val=210.0, c=7.0, a=170.0),
    SpsaParam(name="TimeFailLowScale", default=138.0, min_val=105.0, max_val=220.0, c=7.0, a=170.0),
    SpsaParam(name="ScoreDropThreshold", default=41.0, min_val=15.0, max_val=120.0, c=4.0, a=100.0),
]

# TimeNet Neural Time Management Parameters (synced to v2.0.32)
TIMENET_PARAMETERS: List[SpsaParam] = [
    SpsaParam(name="SoftScaleClampMin", default=65.0, min_val=35.0, max_val=95.0, c=5.0, a=100.0),
    SpsaParam(name="SoftScaleClampMax", default=161.0, min_val=110.0, max_val=230.0, c=8.0, a=180.0),
    SpsaParam(name="HardHeadroomMin", default=121.0, min_val=105.0, max_val=190.0, c=6.0, a=140.0),
    SpsaParam(name="HardHeadroomMax", default=259.0, min_val=160.0, max_val=420.0, c=14.0, a=320.0),
    SpsaParam(name="TimeNetStabilityScale", default=88.0, min_val=55.0, max_val=105.0, c=5.0, a=100.0),
    SpsaParam(name="TimeNetFlipScale", default=123.0, min_val=102.0, max_val=180.0, c=6.0, a=140.0),
    SpsaParam(name="TimeNetScoreDropScale", default=115.0, min_val=102.0, max_val=180.0, c=6.0, a=140.0),
    SpsaParam(name="TimeNetNodeFracWeight", default=50.0, min_val=0.0, max_val=120.0, c=8.0, a=180.0),
    SpsaParam(name="ScoreDropThreshold", default=41.0, min_val=15.0, max_val=120.0, c=4.0, a=100.0),
]

# Stage-2 StopNet Threshold Parameters (synced to v2.0.32)
STOPNET_PARAMETERS: List[SpsaParam] = [
    SpsaParam(name="StopNetChangeTenths", default=0.0, min_val=0.0, max_val=200.0, c=8.0, a=180.0),
    SpsaParam(name="StopNetSoftGatePct", default=45.0, min_val=10.0, max_val=95.0, c=6.0, a=140.0),
    SpsaParam(name="StopNetDoomedPct", default=85.0, min_val=50.0, max_val=160.0, c=8.0, a=180.0),
]

# PruneNet v3 Guarded Extended RFP Parameters
PRUNENET_PARAMETERS: List[SpsaParam] = [
    SpsaParam(name="PruneNetRfpMargin", default=250.0, min_val=120.0, max_val=420.0, c=25.0, a=1200.0),
    SpsaParam(name="PruneNetRfpReturnSub", default=250.0, min_val=100.0, max_val=420.0, c=25.0, a=1200.0),
    SpsaParam(name="PruneNetRfpLogitHundredths", default=147.0, min_val=60.0, max_val=300.0, c=20.0, a=900.0),
    SpsaParam(name="PruneNetMinPly", default=3.0, min_val=1.0, max_val=6.0, c=0.5, a=4.0),
]

# Unified Search & Pruning Retune Suite (synced to v1.3.35 defaults)
V1221_SEARCH_PARAMETERS: List[SpsaParam] = [
    SpsaParam("LmrBase", default=81.0, min_val=40.0, max_val=150.0, c=4.0, a=80.0),
    SpsaParam("LmrDivision", default=226.0, min_val=140.0, max_val=360.0, c=8.0, a=160.0),
    SpsaParam("RfpMargin", default=75.0, min_val=35.0, max_val=140.0, c=4.0, a=80.0),
    SpsaParam("RfpImprovingMultiplier", default=109.0, min_val=100.0, max_val=180.0, c=5.0, a=100.0),
    SpsaParam("RazorMargin", default=301.0, min_val=120.0, max_val=550.0, c=18.0, a=400.0),
    SpsaParam("NmpBase", default=4.0, min_val=1.0, max_val=6.0, c=0.5, a=5.0),
    SpsaParam("AspirationDelta", default=8.0, min_val=2.0, max_val=40.0, c=2.0, a=25.0),
    SpsaParam("SingularMargin", default=6.0, min_val=1.0, max_val=8.0, c=0.5, a=5.0),
    SpsaParam("QsDeltaMargin", default=190.0, min_val=80.0, max_val=380.0, c=12.0, a=220.0),
    SpsaParam("FutilityMarginD1D2", default=149.0, min_val=60.0, max_val=300.0, c=10.0, a=220.0),
    SpsaParam("FutilityMarginD3", default=125.0, min_val=40.0, max_val=250.0, c=8.0, a=180.0),
    SpsaParam("LmpBase", default=4.0, min_val=1.0, max_val=10.0, c=0.5, a=5.0),
    SpsaParam("LmpMultiplier", default=3.0, min_val=1.0, max_val=6.0, c=0.5, a=5.0),
    SpsaParam("SeeCaptureMargin", default=63.0, min_val=15.0, max_val=150.0, c=5.0, a=100.0),
    SpsaParam("SeeQuietMargin", default=35.0, min_val=10.0, max_val=100.0, c=4.0, a=75.0),
]

# Tier A Pruning Suite (Shallow & Extended Futility, LMP, SEE, Razor, ProbCut, QS, synced to v2.0.34)
PRUNING_PARAMETERS: List[SpsaParam] = [
    SpsaParam(name="FutilityMarginD1D2", default=144.0, min_val=60.0, max_val=300.0, c=10.0, a=250.0),
    SpsaParam(name="FutilityMarginD3", default=127.0, min_val=40.0, max_val=250.0, c=8.0, a=200.0),
    SpsaParam(name="ExtFutilityBase", default=121.0, min_val=20.0, max_val=300.0, c=10.0, a=220.0),
    SpsaParam(name="ExtFutilityMargin", default=90.0, min_val=20.0, max_val=200.0, c=8.0, a=180.0),
    SpsaParam(name="LmpBase", default=3.0, min_val=1.0, max_val=10.0, c=0.5, a=5.0),
    SpsaParam(name="LmpMultiplier", default=4.0, min_val=1.0, max_val=6.0, c=0.5, a=5.0),
    SpsaParam(name="SeeCaptureMargin", default=66.0, min_val=15.0, max_val=150.0, c=5.0, a=120.0),
    SpsaParam(name="SeeQuietMargin", default=32.0, min_val=10.0, max_val=100.0, c=4.0, a=80.0),
    SpsaParam(name="RazorMargin", default=300.0, min_val=120.0, max_val=550.0, c=18.0, a=400.0),
    SpsaParam(name="ProbCutMargin", default=181.0, min_val=80.0, max_val=350.0, c=12.0, a=250.0),
    SpsaParam(name="QsDeltaMargin", default=192.0, min_val=80.0, max_val=380.0, c=12.0, a=220.0),
    SpsaParam(name="QsSeeHistDiv", default=58.0, min_val=16.0, max_val=256.0, c=8.0, a=250.0),
]

# Batch B, C, D Hidden Parameters Suite
BATCH_BCD_PARAMETERS: List[SpsaParam] = BATCH_B_PARAMETERS + [p for p in TIME_PARAMETERS if p.name != "ScoreDropThreshold"] + [
    SpsaParam(name="FutilityMarginD1D2", default=149.0, min_val=50.0, max_val=300.0, c=12.0, a=300.0),
    SpsaParam(name="FutilityMarginD3", default=125.0, min_val=30.0, max_val=250.0, c=8.0, a=200.0),
    SpsaParam(name="LmpBase", default=4.0, min_val=1.0, max_val=10.0, c=0.5, a=5.0),
    SpsaParam(name="LmpMultiplier", default=3.0, min_val=1.0, max_val=6.0, c=0.5, a=5.0),
    SpsaParam(name="IirMinDepth", default=4.0, min_val=2.0, max_val=8.0, c=0.5, a=5.0),
    SpsaParam(name="IirDepthDiff", default=4.0, min_val=1.0, max_val=8.0, c=0.5, a=5.0),
]

# History-Directed Late Move Pruning Parameter (root LMR threshold)
HISTORY_PRUNING_PARAMETERS: List[SpsaParam] = [
    SpsaParam(name="HistoryThreshold", default=2139.0, min_val=1000.0, max_val=3500.0, c=120.0, a=15000.0),
]

# Zanak Time Management Parameters (Live TimeParams: clock division, dominance, panic, and ply-1 survivor scaling)
ZANAK_TIME_PARAMETERS: List[SpsaParam] = [
    SpsaParam("SuddenDeathDivisor", default=24.0, min_val=10.0, max_val=55.0, c=3.0, a=40.0),
    SpsaParam("SuddenDeathIncFactor", default=73.0, min_val=25.0, max_val=95.0, c=5.0, a=60.0),
    SpsaParam("HardLimitMultiplier", default=25.0, min_val=12.0, max_val=50.0, c=3.0, a=40.0),
    SpsaParam("StableDominanceMinDepth", default=5.0, min_val=3.0, max_val=12.0, c=1.0, a=15.0),
    SpsaParam("StableDominanceLeadCp", default=149.0, min_val=50.0, max_val=350.0, c=20.0, a=200.0),
    SpsaParam("StableDominanceIters", default=4.0, min_val=1.0, max_val=6.0, c=1.0, a=10.0),
    SpsaParam("StableDominanceMinSoftPct", default=34.0, min_val=8.0, max_val=60.0, c=4.0, a=50.0),
    SpsaParam("PanicExtensionGapCp", default=10.0, min_val=0.0, max_val=45.0, c=3.0, a=30.0),
    SpsaParam("PanicExtensionFactorPct", default=151.0, min_val=105.0, max_val=220.0, c=10.0, a=100.0),
    SpsaParam("SurvivorSoftScale2Pct", default=35.0, min_val=12.0, max_val=85.0, c=5.0, a=60.0),
    SpsaParam("SurvivorSoftScale3Pct", default=50.0, min_val=20.0, max_val=90.0, c=5.0, a=60.0),
    SpsaParam("SurvivorSoftScale4Pct", default=73.0, min_val=30.0, max_val=95.0, c=5.0, a=60.0),
    SpsaParam("SmallSurvivorMinSoftPct", default=22.0, min_val=3.0, max_val=40.0, c=3.0, a=35.0),
    SpsaParam("DominantLeaderLeadCp", default=153.0, min_val=50.0, max_val=350.0, c=20.0, a=200.0),
    SpsaParam("SmallSurvivorVerifyCrosspoints", default=10.0, min_val=2.0, max_val=16.0, c=1.5, a=20.0),
    SpsaParam("LeaderVerifyCrosspoints", default=13.0, min_val=5.0, max_val=30.0, c=2.0, a=30.0),
    SpsaParam("ContenderQuickCheckPerRoot", default=4.0, min_val=1.0, max_val=8.0, c=1.0, a=12.0),
    SpsaParam("ClassicalMaxBaseDepth", default=18.0, min_val=8.0, max_val=22.0, c=1.5, a=18.0),
    SpsaParam("ClassicalHorizonOffset", default=8.0, min_val=2.0, max_val=14.0, c=1.5, a=18.0),
    SpsaParam("LogBaseDepthOffsetPct", default=100.0, min_val=0.0, max_val=300.0, c=20.0, a=200.0),
    SpsaParam("LogBaseDepthScalePct", default=320.0, min_val=120.0, max_val=550.0, c=25.0, a=250.0),
    SpsaParam("LogHorizonDeltaOffsetPct", default=150.0, min_val=0.0, max_val=350.0, c=20.0, a=200.0),
    SpsaParam("LogHorizonDeltaScalePct", default=150.0, min_val=0.0, max_val=350.0, c=20.0, a=200.0),
    SpsaParam("ExtendedHorizonMaxPlies", default=32.0, min_val=10.0, max_val=38.0, c=2.5, a=30.0),
]

# Focused Zanak depth-curve & low-time modifier parameters (ideal for multi-TC tuning)
ZANAK_CURVE_PARAMETERS: List[SpsaParam] = [
    SpsaParam("ClassicalMaxBaseDepth", default=18.0, min_val=8.0, max_val=22.0, c=1.5, a=18.0),
    SpsaParam("ClassicalHorizonOffset", default=8.0, min_val=2.0, max_val=14.0, c=1.5, a=18.0),
    SpsaParam("LogBaseDepthOffsetPct", default=100.0, min_val=0.0, max_val=300.0, c=20.0, a=200.0),
    SpsaParam("LogBaseDepthScalePct", default=320.0, min_val=120.0, max_val=550.0, c=25.0, a=250.0),
    SpsaParam("LogHorizonDeltaOffsetPct", default=150.0, min_val=0.0, max_val=350.0, c=20.0, a=200.0),
    SpsaParam("LogHorizonDeltaScalePct", default=150.0, min_val=0.0, max_val=350.0, c=20.0, a=200.0),
    SpsaParam("LowTimeDepthBoostPct", default=0.0, min_val=-200.0, max_val=300.0, c=30.0, a=300.0),
    SpsaParam("LowTimePivotMs", default=120.0, min_val=20.0, max_val=400.0, c=20.0, a=200.0),
    SpsaParam("ExtendedHorizonMaxPlies", default=32.0, min_val=10.0, max_val=38.0, c=2.5, a=30.0),
]

# Zanak Search Exploration & Crosspoint Parameters (Aggressive tuning steps and wider margins)
ZANAK_SEARCH_PARAMETERS: List[SpsaParam] = [
    SpsaParam("ShockThreshold", default=75.0, min_val=20.0, max_val=250.0, c=10.0, a=150.0),
    SpsaParam("DeadStemMargin", default=250.0, min_val=80.0, max_val=600.0, c=30.0, a=350.0),
    SpsaParam("HardAspirationMargin", default=101.0, min_val=25.0, max_val=350.0, c=15.0, a=180.0),
    SpsaParam("ContenderPromotionMargin", default=51.0, min_val=10.0, max_val=200.0, c=10.0, a=120.0),
    SpsaParam("WorkerPruneMargin", default=199.0, min_val=60.0, max_val=500.0, c=25.0, a=300.0),
    SpsaParam("AdaptiveShockBase", default=51.0, min_val=15.0, max_val=150.0, c=8.0, a=100.0),
    SpsaParam("AdaptiveShockSlope", default=11.0, min_val=1.0, max_val=40.0, c=3.0, a=30.0),
    SpsaParam("RecaptureBonus", default=2498.0, min_val=400.0, max_val=8000.0, c=350.0, a=4000.0),
    SpsaParam("EnPriseThreatPenalty", default=4000.0, min_val=800.0, max_val=12000.0, c=500.0, a=6000.0),
    SpsaParam("SpineAbandonThreshold", default=251.0, min_val=80.0, max_val=600.0, c=30.0, a=350.0),
    SpsaParam("CrosspointRootBiasWeight", default=26.0, min_val=5.0, max_val=80.0, c=6.0, a=70.0),
    SpsaParam("MaxSiblingExploration", default=4.0, min_val=2.0, max_val=20.0, c=1.5, a=15.0),
]

ZANAK_PICKUP_PARAMETERS: List[SpsaParam] = [
    SpsaParam("CrosspointDeltaWeight", default=100.0, min_val=20.0, max_val=250.0, c=15.0, a=180.0),
    SpsaParam("CrosspointSpineEvalWeight", default=50.0, min_val=10.0, max_val=150.0, c=10.0, a=120.0),
    SpsaParam("CrosspointDiversityPenalty", default=40.0, min_val=5.0, max_val=120.0, c=8.0, a=100.0),
    SpsaParam("CrosspointSubspineGapWeight", default=100.0, min_val=20.0, max_val=250.0, c=15.0, a=180.0),
    SpsaParam("CrosspointRootBiasWeight", default=26.0, min_val=5.0, max_val=80.0, c=5.0, a=60.0),
    SpsaParam("ImmediateRefutationBonus", default=350.0, min_val=50.0, max_val=800.0, c=45.0, a=550.0),
    SpsaParam("CrosspointAboveShockMalusWeight", default=100.0, min_val=0.0, max_val=200.0, c=15.0, a=180.0),
    SpsaParam("LeaderRefutationBoost", default=40.0, min_val=0.0, max_val=150.0, c=10.0, a=120.0),
    SpsaParam("ContenderPromotionBoost", default=25.0, min_val=0.0, max_val=120.0, c=8.0, a=100.0),
    SpsaParam("PrincipalLineBoost", default=35.0, min_val=0.0, max_val=150.0, c=10.0, a=120.0),
    SpsaParam("MultiSpineBonus", default=40.0, min_val=0.0, max_val=120.0, c=10.0, a=120.0),
    SpsaParam("MaxSiblingExploration", default=4.0, min_val=2.0, max_val=10.0, c=1.0, a=10.0),
]

ZANAK_ALL_PARAMETERS: List[SpsaParam] = ZANAK_TIME_PARAMETERS + ZANAK_SEARCH_PARAMETERS + ZANAK_PICKUP_PARAMETERS


def find_default_paths() -> Tuple[Path, Path, Path]:
    """Auto-detects repository root and default binaries."""
    script_dir = Path(__file__).resolve().parent
    repo_root = script_dir.parent.parent

    # Fastchess
    fastchess_candidates = [
        repo_root / "tools" / "fastchess" / "bin" / ("fastchess.exe" if os.name == "nt" else "fastchess"),
        repo_root / "tools" / "fastchess" / ("fastchess.exe" if os.name == "nt" else "fastchess"),
    ]
    fastchess_bin = fastchess_candidates[0]
    for c in fastchess_candidates:
        if c.is_file():
            fastchess_bin = c
            break

    # Anak engine
    anak_candidates = [
        repo_root / "tools" / "fastchess" / "bin" / "anak" / ("anak.exe" if os.name == "nt" else "anak"),
        repo_root / "src" / "Anak.Protocol" / "bin" / "Release" / "net11.0" / ("anak.exe" if os.name == "nt" else "anak"),
    ]
    anak_bin = anak_candidates[0]
    for c in anak_candidates:
        if c.is_file():
            anak_bin = c
            break

    # Openings suite
    openings_file = repo_root / "tools" / "fastchess" / "openings.epd"

    # Zanak engine
    zanak_candidates = [
        repo_root / "src" / "Zanak" / "bin" / "Release" / "net11.0" / ("zanak.exe" if os.name == "nt" else "zanak"),
        repo_root / "tools" / "fastchess" / "bin" / "zanak" / ("zanak.exe" if os.name == "nt" else "zanak"),
    ]
    zanak_bin = zanak_candidates[0]
    for c in zanak_candidates:
        if c.is_file():
            zanak_bin = c
            break

    return repo_root, fastchess_bin, anak_bin, openings_file, zanak_bin


def generate_csharp_snippet(params: Dict[str, float]) -> str:
    """Generates ready-to-copy C# code snippets for SearchHeuristics.cs and AlphaBetaEngine.cs."""
    lines = [
        "// =========================================================================",
        "// Ready-to-copy Tuned Parameters for Anak Engine (Generated by SPSA)",
        "// =========================================================================",
        "",
        "// In src/Anak.Search/Minimax/Pruning/SearchHeuristics.cs (Constants or UCI defaults):"
    ]
    for k in (
        "LmrBase", "LmrDivision", "LmrPv", "LmrImproving", "LmrCutNode", "LmrTtCapture",
        "LmrCounterMove", "LmrKingRing", "LmrOpponentWorsening", "LmrStatDiv",
        "RfpMargin", "RfpImprovingMultiplier", "RazorMargin", "ProbCutMargin",
        "NmpBase", "AspirationDelta", "HistoryThreshold", "SingularMargin",
        "QsDeltaMargin", "QsSeeHistDiv", "IirMinDepth", "IirDepthDiff",
        "HistoryBonusSlope", "HistoryBonusOffset", "HistoryMaxBonus", "HistoryMaxMalus",
        "HighMarginHistoryThreshold", "FailLowParentBonusPct",
        "CorrHistDivisor", "CorrHistMax",
        "FutilityMarginD1D2", "FutilityMarginD3", "ExtFutilityBase", "ExtFutilityMargin",
        "LmpBase", "LmpMultiplier", "SeeCaptureMargin", "SeeQuietMargin",
    ):
        if k in params:
            lines.append(f"public const int Tuned{k} = {int(round(params[k]))};")

    # Batch C / TimeManager
    time_keys = [
        "ScoreDropThreshold",
        "SoftScaleClampMin",
        "SoftScaleClampMax",
        "HardHeadroomMin",
        "HardHeadroomMax",
        "TimeNetStabilityScale",
        "TimeNetFlipScale",
        "TimeNetScoreDropScale",
        "TimeNetNodeFracWeight",
    ]
    if any(k in params for k in time_keys):
        lines.append("")
        lines.append("// In src/Anak.Search/Time/TimeManager.cs:")
        for k in time_keys:
            if k in params:
                lines.append(f"public int {k} {{ get; set; }} = {int(round(params[k]))};")

    # Batch D
    if "FutilityMarginD1D2" in params:
        lines.append(f"public const int TunedFutilityMarginD1D2 = {int(round(params['FutilityMarginD1D2']))};")
    if "FutilityMarginD3" in params:
        lines.append(f"public const int TunedFutilityMarginD3 = {int(round(params['FutilityMarginD3']))};")
    if "LmpBase" in params:
        lines.append(f"public const int TunedLmpBase = {int(round(params['LmpBase']))};")
    if "LmpMultiplier" in params:
        lines.append(f"public const int TunedLmpMultiplier = {int(round(params['LmpMultiplier']))};")
    if "IirMinDepth" in params:
        lines.append(f"public const int TunedIirMinDepth = {int(round(params['IirMinDepth']))};")
    if "HistoryPruningThreshold" in params:
        lines.append(f"public const int TunedHistoryPruningThreshold = {int(round(params['HistoryPruningThreshold']))};")

    # Weakness Remediation Parameters
    if "WatchdogCollapseThreshold" in params:
        lines.append(f"public const int TunedWatchdogCollapseThreshold = {int(round(params['WatchdogCollapseThreshold']))};")
    if "WatchdogFallbackDelta" in params:
        lines.append(f"public const int TunedWatchdogFallbackDelta = {int(round(params['WatchdogFallbackDelta']))};")
    if "SyzygyProbeDepth" in params:
        lines.append(f"public const int TunedSyzygyProbeDepth = {int(round(params['SyzygyProbeDepth']))};")
    if "QsCheckDepth" in params:
        lines.append(f"public const int TunedQsCheckDepth = {int(round(params['QsCheckDepth']))};")

    # Zanak Search & Time Parameters
    zanak_search_keys = ["ShockThreshold", "DeadStemMargin", "HardAspirationMargin", "ContenderPromotionMargin",
                         "WorkerPruneMargin", "AdaptiveShockBase", "AdaptiveShockSlope", "RecaptureBonus",
                         "EnPriseThreatPenalty", "SpineAbandonThreshold", "CrosspointRootBiasWeight", "MaxSiblingExploration",
                         "CrosspointDeltaWeight", "CrosspointSpineEvalWeight", "CrosspointDiversityPenalty",
                         "CrosspointSubspineGapWeight", "ImmediateRefutationBonus", "CrosspointAboveShockMalusWeight",
                         "LeaderRefutationBoost", "ContenderPromotionBoost", "PrincipalLineBoost", "MultiSpineBonus"]
    has_zanak_search = any(k in params for k in zanak_search_keys)
    if has_zanak_search:
        lines.append("")
        lines.append("// In src/Zanak/Search/ZapParams.cs:")
        for k in zanak_search_keys:
            if k in params:
                lines.append(f"public int {k} {{ get; set; }} = {int(round(params[k]))};")

    zanak_time_keys = ["HyperBulletBaseDepth", "HyperBulletMaxHorizon", "FastBulletBaseDepth", "FastBulletMaxHorizon",
                      "BulletBaseDepth", "BulletMaxHorizon", "BlitzBaseDepth", "BlitzMaxHorizon",
                      "RapidBaseDepth", "RapidMaxHorizon", "AbsoluteMinBaseDepth", "AbsoluteMinMaxHorizon",
                      "SuddenDeathDivisor", "SuddenDeathIncFactor", "HardLimitMultiplier",
                      "ClassicalMaxBaseDepth", "ClassicalHorizonOffset", "ExtendedHorizonMaxPlies",
                      "LogBaseDepthOffsetPct", "LogBaseDepthScalePct", "LogHorizonDeltaOffsetPct", "LogHorizonDeltaScalePct",
                      "LowTimeDepthBoostPct", "LowTimePivotMs"]
    has_zanak_time = any(k in params for k in zanak_time_keys)
    if has_zanak_time:
        lines.append("")
        lines.append("// In src/Zanak/Time/TimeParams.cs:")
        for k in zanak_time_keys:
            if k in params:
                if k == "SuddenDeathDivisor":
                    lines.append(f"public double {k} {{ get; set; }} = {params[k]:.1f};")
                elif k == "SuddenDeathIncFactor":
                    lines.append(f"public double {k} {{ get; set; }} = {params[k] / 100.0:.2f};")
                elif k == "HardLimitMultiplier":
                    lines.append(f"public double {k} {{ get; set; }} = {params[k] / 10.0:.1f};")
                elif k == "LowTimePivotMs":
                    lines.append(f"public double {k} {{ get; set; }} = {params[k]:.1f};")
                elif k.endswith("Pct"):
                    prop = k[:-3]
                    lines.append(f"public double {prop} {{ get; set; }} = {params[k] / 100.0:.2f};")
                else:
                    lines.append(f"public int {k} {{ get; set; }} = {int(round(params[k]))};")

    lines.append("// =========================================================================")
    return "\n".join(lines)


class SpsaTuner:
    """
    Simultaneous Perturbation Stochastic Approximation (SPSA) Engine.
    Executes gradient-free optimization over stochastic match outcomes.
    """
    def __init__(
        self,
        params: List[SpsaParam],
        max_steps: int = 50,
        games_per_step: int = 30,
        tc: str = "2+0.02",
        concurrency: int = 8,
        hash_mb: int = 16,
        threads: int = 1,
        fastchess_path: Optional[Path] = None,
        anak_path: Optional[Path] = None,
        openings_path: Optional[Path] = None,
        progress_file: Optional[Path] = None,
        dry_run: bool = False,
        alpha: float = 0.602,
        gamma: float = 0.101,
        extra_options: Optional[Dict[str, object]] = None,
        early_stop: bool = False,
        patience: int = 40,
        min_steps: int = 80,
    ):
        self.params: Dict[str, SpsaParam] = {p.name: p for p in params}
        self.max_steps = max_steps
        self.games_per_step = games_per_step
        self.tc = tc
        self.tcs = [t.strip() for t in tc.split(",") if t.strip()] or ["2+0.02"]
        self.concurrency = concurrency
        self.hash_mb = hash_mb
        self.threads = threads
        self.fastchess_path = fastchess_path
        self.anak_path = anak_path
        self.openings_path = openings_path
        self.progress_file = progress_file or Path("tools/tuning/spsa_progress.json")
        self.dry_run = dry_run
        # Fixed UCI options applied identically to both engines (e.g. a pinned ExpertRouteOrder)
        self.extra_options: Dict[str, object] = dict(extra_options or {})

        self.alpha = alpha
        self.gamma = gamma
        self.A = max(5.0, 0.1 * max_steps)
        self.early_stop = early_stop
        self.patience = patience
        self.min_steps = min_steps

        self.current_step = 0
        self.history: List[dict] = []
        self.best_score = float("-inf")

    def save_progress(self):
        """Saves current state and C# snippets to JSON."""
        self.progress_file.parent.mkdir(parents=True, exist_ok=True)
        param_dict = {
            name: {
                "current": round(p.current, 2),
                "current_int": p.current_int(),
                "best": round(p.best, 2),
                "default": p.default,
                "min": p.min_val,
                "max": p.max_val,
            }
            for name, p in self.params.items()
        }

        current_int_map = {name: p.current_int() for name, p in self.params.items()}
        data = {
            "step": self.current_step,
            "max_steps": self.max_steps,
            "last_updated": datetime.now().isoformat(),
            "dry_run": self.dry_run,
            "parameters": param_dict,
            "csharp_snippets": generate_csharp_snippet(current_int_map),
            "history": self.history,
        }

        with open(self.progress_file, "w", encoding="utf-8") as f:
            json.dump(data, f, indent=2)

    def load_progress(self) -> bool:
        """Loads previous state from JSON if resuming."""
        if not self.progress_file.is_file():
            return False

        try:
            with open(self.progress_file, "r", encoding="utf-8") as f:
                data = json.load(f)

            self.current_step = data.get("step", 0)
            self.history = data.get("history", [])

            saved_params = data.get("parameters", {})
            for name, p in self.params.items():
                if name in saved_params:
                    p.current = float(saved_params[name].get("current", p.default))
                    p.best = float(saved_params[name].get("best", p.default))

            print(f"[+] Successfully resumed SPSA tuning from step {self.current_step}/{self.max_steps} ({self.progress_file})")
            return True
        except Exception as e:
            print(f"[!] Warning: Failed to resume progress from {self.progress_file} ({e})")
            return False

    def play_match(
        self,
        plus_options: Dict[str, int],
        minus_options: Dict[str, int],
        step_tc: Optional[str] = None
    ) -> Tuple[int, int, int]:
        """
        Executes match between Anak(+) and Anak(-).
        Returns (wins_plus, losses_plus, draws).
        """
        if self.dry_run:
            return self._simulate_mock_match(plus_options, minus_options)

        active_tc = step_tc or self.tcs[0]

        # Ensure fastchess exists
        if not self.fastchess_path or not self.fastchess_path.is_file():
            print(f"[!] Warning: fastchess executable not found at {self.fastchess_path}. Falling back to mock match.")
            return self._simulate_mock_match(plus_options, minus_options)

        if not self.anak_path or not self.anak_path.is_file():
            print(f"[!] Warning: Anak executable not found at {self.anak_path}. Falling back to mock match.")
            return self._simulate_mock_match(plus_options, minus_options)

        rounds = max(1, self.games_per_step // 2)

        # fastchess spawns engines from the raw cmd= string and fails on paths containing spaces
        # (e.g. C:\Users\some name\...). Use a path relative to the repo root, and run from there.
        repo_root = Path(__file__).resolve().parent.parent.parent
        try:
            engine_cmd = os.path.relpath(str(self.anak_path), str(repo_root))
        except ValueError:
            engine_cmd = str(self.anak_path)

        # Construct fastchess engine options
        plus_opt_args = [
            f"option.Hash={self.hash_mb}",
            f"option.Threads={self.threads}",
        ] + [f"option.{k}={v}" for k, v in self.extra_options.items()] + [f"option.{k}={v}" for k, v in plus_options.items()]

        minus_opt_args = [
            f"option.Hash={self.hash_mb}",
            f"option.Threads={self.threads}",
        ] + [f"option.{k}={v}" for k, v in self.extra_options.items()] + [f"option.{k}={v}" for k, v in minus_options.items()]

        cmd = [
            str(self.fastchess_path),
            "-engine",
            f"cmd={engine_cmd}",
            "name=Anak-Plus",
        ] + plus_opt_args + [
            "-engine",
            f"cmd={engine_cmd}",
            "name=Anak-Minus",
        ] + minus_opt_args + [
            "-each",
            f"tc={active_tc}",
            "-openings",
            f"file={str(self.openings_path)}",
            "format=epd",
            "order=random",
            "-rounds",
            str(rounds),
            "-repeat",
            "-concurrency",
            str(self.concurrency),
            "-draw",
            "movenumber=40",
            "movecount=8",
            "score=8",
            "-resign",
            "movecount=3",
            "score=600",
        ]

        try:
            proc = subprocess.Popen(
                cmd,
                stdout=subprocess.PIPE,
                stderr=subprocess.STDOUT,
                text=True,
                bufsize=1,
                universal_newlines=True,
                cwd=str(repo_root),
            )

            wins, losses, draws = 0, 0, 0
            tail: List[str] = []
            games_pattern = re.compile(r"Games:\s*(\d+),\s*Wins:\s*(\d+),\s*Losses:\s*(\d+),\s*Draws:\s*(\d+)")

            for line in proc.stdout:
                tail.append(line.rstrip())
                del tail[:-15]
                m = games_pattern.search(line)
                if m:
                    wins = int(m.group(2))
                    losses = int(m.group(3))
                    draws = int(m.group(4))

            proc.wait()
            if wins + losses + draws > 0:
                return wins, losses, draws
            # Never silently substitute simulated results for a live run: they would corrupt the tuning.
            raise RuntimeError("fastchess produced no games. Last output:\n" + "\n".join(tail))
        except OSError as e:
            print(f"[!] Warning: fastchess match execution failed ({e}). Using mock match.")

        return self._simulate_mock_match(plus_options, minus_options)

    def _simulate_mock_match(
        self,
        plus_options: Dict[str, int],
        minus_options: Dict[str, int]
    ) -> Tuple[int, int, int]:
        """Simulates a fast stochastic match outcome for quick validation and test suites."""
        total = self.games_per_step
        # Small synthetic bias towards optimal ranges to simulate realistic SPSA convergence
        bias = 0.0
        # Optimal synthetic targets
        targets = {
            "LmrBase": 80,
            "LmrDivision": 230,
            "RfpMargin": 72,
            "NmpBase": 3,
            "AspirationDelta": 26,
            "ConthistReward": 2600,
            "ConthistPenalty": 3800,
            "HistoryThreshold": 2100,
            "ScoreDropThreshold": 45,
        }
        for k, v_plus in plus_options.items():
            if not isinstance(v_plus, (int, float)):
                continue  # non-numeric options (e.g. ExpertRouteOrder) carry no synthetic bias
            t = targets.get(k, 75)
            v_minus = minus_options.get(k, v_plus)
            dist_plus = abs(v_plus - t)
            dist_minus = abs(v_minus - t)
            if dist_plus < dist_minus:
                bias += 0.03
            elif dist_plus > dist_minus:
                bias -= 0.03

        p_win = max(0.15, min(0.60, 0.35 + bias + random.gauss(0, 0.03)))
        p_loss = max(0.15, min(0.60, 0.35 - bias + random.gauss(0, 0.03)))
        p_draw = max(0.10, 1.0 - (p_win + p_loss))
        norm = p_win + p_loss + p_draw
        p_win, p_loss, p_draw = p_win / norm, p_loss / norm, p_draw / norm

        wins = int(round(total * p_win))
        losses = int(round(total * p_loss))
        draws = max(0, total - (wins + losses))
        return wins, losses, draws

    def step(self) -> dict:
        """Executes a single SPSA iteration."""
        k = self.current_step
        gamma_decay = (k + 1.0) ** self.gamma
        alpha_decay = (k + 1.0 + self.A) ** self.alpha

        # Perturbation vector Delta in {-1, +1}
        deltas: Dict[str, float] = {}
        c_k: Dict[str, float] = {}
        a_k: Dict[str, float] = {}
        theta_plus: Dict[str, float] = {}
        theta_minus: Dict[str, float] = {}
        uci_plus: Dict[str, int] = {}
        uci_minus: Dict[str, int] = {}

        for name, p in self.params.items():
            delta = 1.0 if random.random() < 0.5 else -1.0
            deltas[name] = delta
            ck = p.c / gamma_decay
            ak = p.a / alpha_decay
            c_k[name] = ck
            a_k[name] = ak

            tp = p.clamp(p.current + (ck * delta))
            tm = p.clamp(p.current - (ck * delta))
            theta_plus[name] = tp
            theta_minus[name] = tm

            up = int(round(tp))
            um = int(round(tm))
            # Ensure at least 1 unit difference for integer UCI options
            if up == um:
                if delta > 0 and up < p.max_val:
                    up += 1
                elif delta < 0 and um < p.max_val:
                    um += 1
                elif up > p.min_val:
                    up -= 1
            uci_plus[name] = up
            uci_minus[name] = um

        # Play match between Plus and Minus configurations
        step_tc = self.tcs[k % len(self.tcs)]
        wins, losses, draws = self.play_match(uci_plus, uci_minus, step_tc=step_tc)
        total_games = wins + losses + draws
        score_plus = (wins + (0.5 * draws)) / max(1, total_games)

        # Performance gradient signal: normalized Elo (invariant to draw-rate) vs raw points
        mu = (wins - losses) / max(1, total_games)
        var = (wins + losses) / max(1, total_games) - (mu * mu)
        sigma = math.sqrt(max(1e-6, var))
        nelo_signal = mu / sigma
        nelo_val = 122.871565 * nelo_signal

        # Use normalized Elo signal as gradient driver to prevent draw-rate distortion
        delta_y = nelo_signal

        # Calculate estimated logistic Elo difference
        elo_diff = 0.0
        if 0.0 < score_plus < 1.0:
            elo_diff = -400.0 * math.log10((1.0 / score_plus) - 1.0)

        # Estimate gradient and update parameters
        gradients: Dict[str, float] = {}
        updated_thetas: Dict[str, float] = {}

        for name, p in self.params.items():
            # g_i = (y+ - y-) / (2 * c_k * delta_i)
            # Since delta_i in {-1, +1}, 1 / delta_i == delta_i
            g_i = (delta_y / (2.0 * c_k[name])) * deltas[name]
            gradients[name] = g_i

            new_val = p.clamp(p.current + (a_k[name] * g_i))
            p.current = new_val
            updated_thetas[name] = new_val

            # Track best parameter if positive score
            if score_plus >= 0.52:
                p.best = new_val

        self.current_step += 1

        step_record = {
            "step": self.current_step,
            "timestamp": datetime.now().isoformat(),
            "wins": wins,
            "losses": losses,
            "draws": draws,
            "games": total_games,
            "score_plus": round(score_plus, 4),
            "delta_y": round(delta_y, 4),
            "nelo": round(nelo_val, 2),
            "elo_diff": round(elo_diff, 1),
            "uci_plus": uci_plus,
            "uci_minus": uci_minus,
            "gradients": {k: round(v, 6) for k, v in gradients.items()},
            "updated_params": {k: round(v, 2) for k, v in updated_thetas.items()},
        }
        self.history.append(step_record)
        self.save_progress()
        return step_record

    def run(self):
        """Runs SPSA optimization across all steps."""
        print("\n" + "=" * 75)
        print("   ANAK CHESS ENGINE — SPSA HEURISTIC PARAMETER TUNER")
        print("=" * 75)
        mode_label = "DRY-RUN / MOCK (No fastchess required)" if self.dry_run else "LIVE TOURNAMENT (fastchess)"
        print(f"Mode:              {mode_label}")
        print(f"Total Steps:       {self.max_steps}")
        print(f"Games Per Step:    {self.games_per_step} ({self.games_per_step // 2} rounds/opening pairs)")
        print(f"Time Control:      {self.tc}")
        print(f"Concurrency:       {self.concurrency} threads")
        print(f"Progress File:     {self.progress_file}")
        print("Parameters to Tune:")
        for p in self.params.values():
            print(f"  - {p.name:16s} default={p.default:5.1f} | range=[{p.min_val:5.1f}..{p.max_val:5.1f}] | step c={p.c:4.1f} | a={p.a:4.1f}")
        print("=" * 75 + "\n")

        start_time = time.time()

        while self.current_step < self.max_steps:
            step_start = time.time()
            rec = self.step()
            elapsed = time.time() - step_start

            print(f"[Step {rec['step']:3d}/{self.max_steps}] Match: {rec['wins']:2d}W / {rec['losses']:2d}L / {rec['draws']:2d}D ({rec['games']}g) | Score+: {rec['score_plus'] * 100:.1f}% ({rec['elo_diff']:+5.1f} Elo) | Time: {elapsed:.2f}s")
            param_updates = " | ".join(f"{k}: {v:5.1f} ({int(round(v))})" for k, v in rec['updated_params'].items())
            print(f"       -> Values: {param_updates}")

            # Early Stopping Check (Plateau / Convergence Detection)
            if self.early_stop and self.current_step >= self.min_steps and len(self.history) >= self.patience:
                recent_history = self.history[-self.patience:]
                converged = True
                for name, p in self.params.items():
                    vals = [h["updated_params"][name] for h in recent_history if name in h["updated_params"]]
                    if not vals:
                        continue
                    val_range = max(vals) - min(vals)
                    tol = max(0.6, 0.015 * (p.max_val - p.min_val))
                    if val_range > tol:
                        converged = False
                        break

                if converged:
                    print(f"\n[+] Early stopping triggered at step {self.current_step}: all parameters have stabilized within tolerance over the last {self.patience} steps ({self.patience * self.games_per_step} games).")
                    break

        total_elapsed = time.time() - start_time
        print("\n" + "=" * 75)
        print("                 SPSA TUNING SESSION COMPLETED")
        print("=" * 75)
        print(f"Total Steps Executed:   {self.current_step}")
        print(f"Total Games Played:     {self.current_step * self.games_per_step:,}")
        print(f"Total Elapsed Time:     {total_elapsed:.1f}s ({total_elapsed / 60:.2f} minutes)")
        print(f"Progress Saved To:      {self.progress_file}")
        print("\nFinal Tuned Parameters:")
        for p in self.params.values():
            print(f"  - {p.name:16s}: {p.current_int()} (raw: {p.current:.2f}, default: {int(p.default)})")

        current_int_map = {name: p.current_int() for name, p in self.params.items()}
        print("\n" + generate_csharp_snippet(current_int_map))
        print("=" * 75 + "\n")


def parse_args():
    parser = argparse.ArgumentParser(description="Anak Chess Engine — SPSA Search Heuristics Tuner")
    parser.add_argument("--steps", type=int, default=50, help="Total SPSA optimization steps (default: 50)")
    parser.add_argument("--games-per-step", type=int, default=30, help="Number of games per step match (default: 30)")
    parser.add_argument("--tc", type=str, default="2+0.02", help="Time control in seconds base+inc (default: 2+0.02)")
    parser.add_argument("--concurrency", type=int, default=min(16, max(1, os.cpu_count() or 4)), help="Concurrency for fastchess")
    parser.add_argument("--hash", type=int, default=16, help="Transposition table Hash in MB (default: 16)")
    parser.add_argument("--threads", type=int, default=1, help="Threads per engine instance (default: 1)")
    parser.add_argument("--dry-run", "--mock", dest="dry_run", action="store_true", default=False,
                        help="Run mock simulated matches without invoking fastchess")
    parser.add_argument("--resume", action="store_true", default=False, help="Resume previous SPSA session from JSON progress file")
    parser.add_argument("--fastchess", type=str, default=None, help="Path to fastchess binary")
    parser.add_argument("--anak", type=str, default=None, help="Path to Anak binary")
    parser.add_argument("--engine", type=str, choices=["anak", "zanak"], default="anak",
                        help="Engine to tune: 'anak' (default) or 'zanak'")
    parser.add_argument("--zanak", type=str, default=None, help="Path to Zanak binary")
    parser.add_argument("--batch", type=str, choices=["core", "lmr", "extensions", "history", "pruning", "v1221_search", "b", "corr", "time", "timenet", "stopnet", "prunenet", "search", "bcd", "all", "weakness", "history_pruning", "zanak_time", "zanak_curve", "zanak_search", "zanak_pickup", "zanak_all"], default="core",
                        help="Parameter batch to tune ('core', 'lmr', 'extensions', 'history', 'pruning', 'v1221_search', 'b', 'corr', 'time', 'search', 'bcd', 'all', 'weakness', 'history_pruning', 'zanak_*')")
    parser.add_argument("--param", type=str, default=None, help="Tune a single parameter by name (e.g. --param HistoryPruningThreshold)")
    parser.add_argument("--openings", type=str, default=None, help="Path to openings.epd suite")
    parser.add_argument("--early-stop", action="store_true", default=False, help="Enable early stopping when parameters converge/plateau")
    parser.add_argument("--patience", type=int, default=40, help="Steps without parameter drift required for early stopping (default: 40)")
    parser.add_argument("--min-steps", type=int, default=80, help="Minimum steps before early stopping is eligible (default: 80)")
    parser.add_argument("--output", type=str, default=None, help="Path to spsa_progress.json output")
    return parser.parse_args()


def main():
    args = parse_args()
    repo_root, default_fastchess, default_anak, default_openings, default_zanak = find_default_paths()

    fastchess_path = Path(args.fastchess) if args.fastchess else default_fastchess
    if args.engine == "zanak":
        target_engine_path = Path(args.zanak) if args.zanak else default_zanak
        default_progress_name = "spsa_progress_zanak.json"
    else:
        target_engine_path = Path(args.anak) if args.anak else default_anak
        default_progress_name = "spsa_progress.json"

    openings_path = Path(args.openings) if args.openings else default_openings
    progress_file = Path(args.output) if args.output else (repo_root / "tools" / "tuning" / default_progress_name)

    if args.param:
        all_known = DEFAULT_PARAMETERS + LMR_PARAMETERS + EXTENSIONS_PARAMETERS + PRUNING_PARAMETERS + BATCH_BCD_PARAMETERS + WEAKNESS_PARAMETERS + HISTORY_PRUNING_PARAMETERS + ZANAK_ALL_PARAMETERS
        matched = [p for p in all_known if p.name.lower() == args.param.lower()]
        if not matched:
            print(f"[!] Error: Parameter '{args.param}' not recognized.")
            sys.exit(1)
        param_set = [matched[0]]
    elif args.batch == "zanak_time":
        param_set = ZANAK_TIME_PARAMETERS
    elif args.batch == "zanak_curve":
        param_set = ZANAK_CURVE_PARAMETERS
    elif args.batch == "zanak_search":
        param_set = ZANAK_SEARCH_PARAMETERS
    elif args.batch == "zanak_pickup":
        param_set = ZANAK_PICKUP_PARAMETERS
    elif args.batch == "zanak_all":
        param_set = ZANAK_ALL_PARAMETERS
    elif args.batch == "core":
        param_set = CORE_PARAMETERS
    elif args.batch == "lmr":
        param_set = LMR_PARAMETERS
    elif args.batch == "extensions":
        param_set = EXTENSIONS_PARAMETERS
    elif args.batch == "history" or args.batch == "b":
        param_set = BATCH_B_PARAMETERS
    elif args.batch == "pruning":
        param_set = PRUNING_PARAMETERS
    elif args.batch == "v1221_search":
        param_set = V1221_SEARCH_PARAMETERS
    elif args.batch == "corr":
        param_set = BATCH_CORR_PARAMETERS
    elif args.batch == "time":
        param_set = TIME_PARAMETERS
    elif args.batch == "timenet":
        param_set = TIMENET_PARAMETERS
    elif args.batch == "stopnet":
        param_set = STOPNET_PARAMETERS
    elif args.batch == "prunenet":
        param_set = PRUNENET_PARAMETERS
    elif args.batch == "bcd":
        param_set = BATCH_BCD_PARAMETERS
    elif args.batch == "search":
        param_set = DEFAULT_PARAMETERS
    elif args.batch == "weakness":
        param_set = WEAKNESS_PARAMETERS
    elif args.batch == "history_pruning":
        param_set = HISTORY_PRUNING_PARAMETERS
    else:
        seen = set()
        param_set = []
        for p in DEFAULT_PARAMETERS + LMR_PARAMETERS + EXTENSIONS_PARAMETERS + PRUNING_PARAMETERS + BATCH_B_PARAMETERS + TIME_PARAMETERS:
            if p.name not in seen:
                seen.add(p.name)
                param_set.append(p)

    tuner = SpsaTuner(
        params=param_set,
        max_steps=args.steps,
        games_per_step=args.games_per_step,
        tc=args.tc,
        concurrency=args.concurrency,
        hash_mb=args.hash,
        threads=args.threads,
        fastchess_path=fastchess_path,
        anak_path=target_engine_path,
        openings_path=openings_path,
        progress_file=progress_file,
        dry_run=args.dry_run,
        early_stop=args.early_stop,
        patience=args.patience,
        min_steps=args.min_steps,
    )

    if args.resume:
        tuner.load_progress()

    tuner.run()


if __name__ == "__main__":
    main()
