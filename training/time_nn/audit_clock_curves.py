"""Macro clock-curve audit: compares time allocation profiles across engines & TCs.

Parses fastchess PGNs (which include per-move clock comments like `{+0.12/14 0.15s}` or `[%clk ...]`)
and reports average move time, % of remaining clock spent, and cumulative clock burn by ply bucket
and moves-to-go regime.

Usage:
  python training/time_nn/audit_clock_curves.py --pgn path/to/anak.pgn --label Anak --pgn path/to/sf.pgn --label Stockfish
"""

from __future__ import annotations

import argparse
import math
import re
from collections import defaultdict
from pathlib import Path

MOVE_TIME_RE = re.compile(r"\{[^}]*?(\d+(?:\.\d+)?)s[^}]*\}")
CLK_RE = re.compile(r"\[%clk\s+(\d+):(\d+):(\d+(?:\.\d+)?)\]")
TC_HEADER_RE = re.compile(r'^\[TimeControl\s+"([^"]+)"\]')


def parse_tc(tc_str: str) -> tuple[float, float, int]:
    """Returns (base_sec, inc_sec, moves_per_cycle)."""
    tc_str = tc_str.strip()
    moves = 0
    if "/" in tc_str:
        m_part, rest = tc_str.split("/", 1)
        try:
            moves = int(m_part)
        except ValueError:
            moves = 0
        tc_str = rest
    if "+" in tc_str:
        b, inc = tc_str.split("+", 1)
        return float(b), float(inc), moves
    try:
        return float(tc_str), 0.0, moves
    except ValueError:
        return 0.0, 0.0, 0


def parse_pgn_spend(path: Path) -> list[dict]:
    """Extracts per-move (ply, move_num, rem_sec, spent_sec, frac_rem, mtg, tc_str) records."""
    records: list[dict] = []
    tc_str = ""
    base_sec = 0.0
    inc_sec = 0.0
    cycle_moves = 0
    in_moves = False
    move_lines: list[str] = []

    def process_game(tc: str, b_sec: float, i_sec: float, cyc: int, text: str) -> None:
        if b_sec <= 0:
            return
        # Extract fastchess comment move durations in order: {score/depth TIME_s ...}
        # Note: skip opening book moves which lack timing comments.
        times = [float(m.group(1)) for m in MOVE_TIME_RE.finditer(text)]
        if not times:
            clks = [
                int(m.group(1)) * 3600 + int(m.group(2)) * 60 + float(m.group(3))
                for m in CLK_RE.finditer(text)
            ]
            if len(clks) < 4:
                return
            rem_side = [b_sec, b_sec]
            for ply_idx, clk_after in enumerate(clks):
                side = ply_idx & 1
                move_num = ply_idx // 2 + 1
                mtg = (cyc - ((move_num - 1) % cyc)) if cyc > 0 else 0
                if cyc > 0 and move_num > 1 and (move_num - 1) % cyc == 0:
                    rem_side[side] += b_sec
                spent = max(0.0, rem_side[side] + i_sec - clk_after)
                frac = spent / max(rem_side[side], 0.05)
                if 0.0 <= frac <= 1.0:
                    records.append(
                        {
                            "tc": tc,
                            "ply": ply_idx + 1,
                            "move": move_num,
                            "rem": rem_side[side],
                            "spent": spent,
                            "frac": frac,
                            "mtg": mtg,
                        }
                    )
                rem_side[side] = clk_after
            return

        # Reconstruct approximate remaining clock for fastchess `{eval/depth Xs}` comments
        rem_side = [b_sec, b_sec]
        # Estimate book length roughly from total plies
        tokens = re.findall(r"\{[^}]*\}", text)
        for idx, spent in enumerate(times):
            side = idx & 1
            move_num = idx // 2 + 1
            mtg = (cyc - ((move_num - 1) % cyc)) if cyc > 0 else 0
            if cyc > 0 and move_num > 1 and (move_num - 1) % cyc == 0:
                rem_side[side] += b_sec
            rem_before = rem_side[side]
            frac = spent / max(rem_before, 0.05)
            if 0.0 <= frac <= 1.0:
                records.append(
                    {
                        "tc": tc,
                        "ply": idx + 1,
                        "move": move_num,
                        "rem": rem_before,
                        "spent": spent,
                        "frac": frac,
                        "mtg": mtg,
                    }
                )
            rem_side[side] = max(0.01, rem_before - spent + i_sec)

    with path.open("r", encoding="utf-8", errors="replace") as f:
        for line in f:
            s = line.strip()
            if s.startswith("["):
                if in_moves and move_lines:
                    process_game(tc_str, base_sec, inc_sec, cycle_moves, " ".join(move_lines))
                    move_lines.clear()
                    in_moves = False
                m = TC_HEADER_RE.match(s)
                if m:
                    tc_str = m.group(1)
                    base_sec, inc_sec, cycle_moves = parse_tc(tc_str)
            elif s:
                in_moves = True
                move_lines.append(s)
        if move_lines:
            process_game(tc_str, base_sec, inc_sec, cycle_moves, " ".join(move_lines))

    return records


def bucket_name(move_num: int) -> str:
    if move_num <= 10:
        return "01-10"
    if move_num <= 20:
        return "11-20"
    if move_num <= 30:
        return "21-30"
    if move_num <= 40:
        return "31-40"
    if move_num <= 60:
        return "41-60"
    return "61+"


def summarize(label: str, recs: list[dict]) -> None:
    print(f"\n=== {label} ({len(recs):,} moves) ===")
    if not recs:
        return
    by_bucket: dict[str, list[dict]] = defaultdict(list)
    for r in recs:
        by_bucket[bucket_name(r["move"])].append(r)

    print(f"{'Moves':>7s} | {'Count':>7s} | {'Mean %rem':>9s} | {'Med %rem':>8s} | {'p90 %rem':>8s} | {'Mean ms':>8s}")
    print("-" * 62)
    for b in ["01-10", "11-20", "21-30", "31-40", "41-60", "61+"]:
        items = by_bucket.get(b, [])
        if not items:
            continue
        fracs = sorted(x["frac"] * 100.0 for x in items)
        n = len(fracs)
        mean_f = sum(fracs) / n
        med_f = fracs[n // 2]
        p90_f = fracs[min(n - 1, int(n * 0.9))]
        mean_ms = sum(x["spent"] for x in items) * 1000.0 / n
        print(f"{b:>7s} | {n:7,d} | {mean_f:8.2f}% | {med_f:7.2f}% | {p90_f:7.2f}% | {mean_ms:8.1f}")

    # Cyclic movestogo breakdown if present
    mtg_recs = [r for r in recs if r["mtg"] > 0]
    if mtg_recs:
        print(f"\n  [movestogo boundary breakdown: {len(mtg_recs):,} moves]")
        by_mtg: dict[str, list[dict]] = defaultdict(list)
        for r in mtg_recs:
            m = r["mtg"]
            if m == 1:
                k = "mtg=1"
            elif m <= 3:
                k = "mtg=2-3"
            elif m <= 6:
                k = "mtg=4-6"
            elif m <= 12:
                k = "mtg=7-12"
            else:
                k = "mtg=13+"
            by_mtg[k].append(r)
        for k in ["mtg=13+", "mtg=7-12", "mtg=4-6", "mtg=2-3", "mtg=1"]:
            items = by_mtg.get(k, [])
            if not items:
                continue
            fracs = sorted(x["frac"] * 100.0 for x in items)
            n = len(fracs)
            print(f"    {k:>8s}: n={n:6,d} | mean={sum(fracs)/n:6.2f}% | p90={fracs[min(n-1,int(n*0.9))]:6.2f}%")


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--pgn", action="append", required=True, help="Path to PGN file")
    ap.add_argument("--label", action="append", required=True, help="Label matching each --pgn")
    args = ap.parse_args()
    if len(args.pgn) != len(args.label):
        raise SystemExit("Each --pgn must have a matching --label")
    for p_str, lbl in zip(args.pgn, args.label):
        recs = parse_pgn_spend(Path(p_str))
        summarize(lbl, recs)


if __name__ == "__main__":
    main()
