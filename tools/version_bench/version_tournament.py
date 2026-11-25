#!/usr/bin/env python3
"""
Anak & Zanak Version Round-Robin Tournament

Builds every released version of Anak (v*) and Zanak (zanak-v*) from git tags
(reusing the `artifacts/version_bench/bin/` cache), then runs a fastchess
bullet round-robin tournament (default: 2 rounds, no set openings) and
generates leaderboard JSON/CSV/HTML reports.
"""

from __future__ import annotations

import argparse
import csv
import dataclasses
from datetime import datetime
import html
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import time
from typing import Dict, List, Optional, Tuple

SCRIPT_DIR = Path(__file__).resolve().parent
if str(SCRIPT_DIR) not in sys.path:
    sys.path.insert(0, str(SCRIPT_DIR))

import version_bench as vb

REPO_ROOT = vb.REPO_ROOT
DEFAULT_CACHE_DIR = vb.DEFAULT_CACHE_DIR
FASTCHESS_EXE = (
    REPO_ROOT
    / "tools"
    / "fastchess"
    / "bin"
    / ("fastchess.exe" if os.name == "nt" else "fastchess")
)

PGN_HEADER_RE = re.compile(r'^\[(\w+)\s+"(.*)"\]$')
FASTCHESS_RANK_RE = re.compile(
    r"^\s*(\d+)\s+(\S+)\s+([+-]?\d+(?:\.\d+)?|-?nan)\s+([+-]?\d+(?:\.\d+)?|-?nan)\s+"
    r"([+-]?\d+(?:\.\d+)?|-?nan)\s+([+-]?\d+(?:\.\d+)?|-?nan)\s+(\d+)\s+(\d+(?:\.\d+)?)%\s+(\d+(?:\.\d+)?)%"
)


@dataclasses.dataclass
class BuiltEngine:
    version: vb.ReleaseVersion
    cmd: List[str]
    bin_dir: Path
    build_seconds: float = 0.0


@dataclasses.dataclass
class EngineStanding:
    rank: int
    tag: str
    family: str
    games: int = 0
    wins: int = 0
    draws: int = 0
    losses: int = 0
    points: float = 0.0
    score_pct: float = 0.0
    draw_pct: float = 0.0
    elo: Optional[float] = None
    elo_err: Optional[float] = None
    nelo: Optional[float] = None
    nelo_err: Optional[float] = None


def _parse_float_or_none(token: str) -> Optional[float]:
    if token.lower() in ("nan", "-nan", "inf", "-inf"):
        return None
    try:
        return float(token)
    except ValueError:
        return None


def parse_fastchess_standings(output: str) -> Dict[str, Tuple[Optional[float], Optional[float], Optional[float], Optional[float]]]:
    """Extracts the final Rank table (Elo, +/-, nElo, +/-) from fastchess stdout."""
    blocks: List[Dict[str, Tuple[Optional[float], Optional[float], Optional[float], Optional[float]]]] = []
    current: Dict[str, Tuple[Optional[float], Optional[float], Optional[float], Optional[float]]] = {}
    in_table = False

    for line in output.splitlines():
        if line.strip().startswith("Rank Name"):
            current = {}
            in_table = True
            continue
        if in_table:
            if line.strip().startswith("---"):
                if current:
                    blocks.append(current)
                in_table = False
                continue
            m = FASTCHESS_RANK_RE.match(line)
            if m:
                name = m.group(2)
                elo = _parse_float_or_none(m.group(3))
                elo_err = _parse_float_or_none(m.group(4))
                nelo = _parse_float_or_none(m.group(5))
                nelo_err = _parse_float_or_none(m.group(6))
                current[name] = (elo, elo_err, nelo, nelo_err)

    if current:
        blocks.append(current)
    return blocks[-1] if blocks else {}


def parse_pgn_results(
    pgn_path: Path,
    engines: List[BuiltEngine],
) -> Tuple[List[EngineStanding], Dict[str, Dict[str, Tuple[float, int]]]]:
    """
    Parses a fastchess PGN file and returns:
      - sorted list of EngineStanding
      - head-to-head matrix: h2h[a][b] = (points_by_a_vs_b, games_a_vs_b)
    """
    family_map = {e.version.tag: e.version.family for e in engines}
    stats: Dict[str, Dict[str, float]] = {
        e.version.tag: {"w": 0, "d": 0, "l": 0, "g": 0, "pts": 0.0}
        for e in engines
    }
    h2h: Dict[str, Dict[str, List[float]]] = {
        e.version.tag: {} for e in engines
    }

    if pgn_path.exists():
        white: Optional[str] = None
        black: Optional[str] = None
        result: Optional[str] = None

        def commit_game() -> None:
            nonlocal white, black, result
            if white and black and result in ("1-0", "0-1", "1/2-1/2"):
                if white in stats and black in stats:
                    stats[white]["g"] += 1
                    stats[black]["g"] += 1
                    if result == "1-0":
                        w_pts, b_pts = 1.0, 0.0
                        stats[white]["w"] += 1
                        stats[black]["l"] += 1
                    elif result == "0-1":
                        w_pts, b_pts = 0.0, 1.0
                        stats[white]["l"] += 1
                        stats[black]["w"] += 1
                    else:
                        w_pts, b_pts = 0.5, 0.5
                        stats[white]["d"] += 1
                        stats[black]["d"] += 1
                    stats[white]["pts"] += w_pts
                    stats[black]["pts"] += b_pts

                    pair_wb = h2h[white].setdefault(black, [0.0, 0])
                    pair_wb[0] += w_pts
                    pair_wb[1] += 1
                    pair_bw = h2h[black].setdefault(white, [0.0, 0])
                    pair_bw[0] += b_pts
                    pair_bw[1] += 1
            white = None
            black = None
            result = None

        with pgn_path.open("r", encoding="utf-8", errors="replace") as fh:
            for raw_line in fh:
                line = raw_line.strip()
                if not line:
                    continue
                if line.startswith("["):
                    m = PGN_HEADER_RE.match(line)
                    if m:
                        key, val = m.group(1), m.group(2)
                        if key == "Event" and white is not None:
                            commit_game()
                        if key == "White":
                            white = val
                        elif key == "Black":
                            black = val
                        elif key == "Result":
                            result = val
                elif white is not None and black is not None and result is not None:
                    # First move line after headers; commit once headers are complete.
                    commit_game()
            commit_game()

    standings: List[EngineStanding] = []
    for tag, s in stats.items():
        g = int(s["g"])
        pts = float(s["pts"])
        d = int(s["d"])
        standings.append(
            EngineStanding(
                rank=0,
                tag=tag,
                family=family_map.get(tag, "anak"),
                games=g,
                wins=int(s["w"]),
                draws=d,
                losses=int(s["l"]),
                points=pts,
                score_pct=(pts / g * 100.0) if g > 0 else 0.0,
                draw_pct=(d / g * 100.0) if g > 0 else 0.0,
            )
        )

    standings.sort(key=lambda x: (-x.score_pct, -x.points, -x.wins, x.tag))
    for idx, st in enumerate(standings, start=1):
        st.rank = idx

    h2h_frozen: Dict[str, Dict[str, Tuple[float, int]]] = {
        a: {b: (vals[0], int(vals[1])) for b, vals in row.items()}
        for a, row in h2h.items()
    }
    return standings, h2h_frozen


def preflight_engine(
    cmd: List[str],
    bin_dir: Path,
    timeout_s: float = 15.0,
) -> Tuple[bool, str]:
    """
    Verifies that an engine binary starts cleanly and completes the UCI
    `uci -> uciok` and `isready -> readyok` handshake before fastchess runs.
    """
    try:
        proc = subprocess.Popen(
            cmd,
            cwd=str(bin_dir),
            stdin=subprocess.PIPE,
            stdout=subprocess.PIPE,
            stderr=subprocess.STDOUT,
            text=True,
            encoding="utf-8",
            errors="replace",
            bufsize=1,
        )
    except OSError as exc:
        return False, f"Failed to launch: {exc}"

    assert proc.stdin is not None
    assert proc.stdout is not None
    deadline = time.monotonic() + timeout_s

    def _read_until(token: str) -> bool:
        while time.monotonic() < deadline:
            line = proc.stdout.readline()
            if not line:
                return False
            if line.strip() == token:
                return True
        return False

    try:
        proc.stdin.write("uci\n")
        proc.stdin.flush()
        if not _read_until("uciok"):
            return False, "Did not respond with 'uciok'"

        proc.stdin.write("isready\n")
        proc.stdin.flush()
        if not _read_until("readyok"):
            return False, "Did not respond with 'readyok'"

        try:
            proc.stdin.write("quit\n")
            proc.stdin.flush()
        except OSError:
            pass
        proc.wait(timeout=3.0)
        return True, ""
    except subprocess.TimeoutExpired:
        return False, "Timed out during shutdown"
    except OSError as exc:
        return False, f"I/O error during UCI handshake: {exc}"
    finally:
        if proc.poll() is None:
            proc.kill()
            proc.wait()


def build_fastchess_command(
    fastchess_exe: Path,
    engines: List[BuiltEngine],
    pgn_path: Path,
    tc: str = "1+0.01",
    rounds: int = 2,
    concurrency: int = 8,
    hash_mb: int = 32,
    threads: int = 1,
    timemargin_ms: int = 500,
    startup_ms: int = 30000,
    adjudicate: bool = True,
    recover: bool = True,
    rating_interval: int = 50,
) -> List[str]:
    """Constructs the fastchess CLI argument list for a round-robin tournament."""
    cmd: List[str] = [
        str(fastchess_exe),
        "-tournament",
        "roundrobin",
        "-rounds",
        str(rounds),
        "-games",
        "1",
        "-concurrency",
        str(concurrency),
        "-startup-ms",
        str(startup_ms),
        "-each",
        f"tc={tc}",
        f"timemargin={timemargin_ms}",
        f"option.Hash={hash_mb}",
        f"option.Threads={threads}",
    ]

    if adjudicate:
        cmd.extend([
            "-resign",
            "movecount=3",
            "score=600",
            "-draw",
            "movenumber=34",
            "movecount=8",
            "score=20",
        ])

    if recover:
        cmd.append("-recover")

    if rating_interval > 0:
        cmd.extend(["-ratinginterval", str(rating_interval)])

    cmd.extend([
        "-pgnout",
        "notation=san",
        f"file={pgn_path}",
    ])

    for eng in engines:
        exe_cmd = eng.cmd[0]
        if exe_cmd == "dotnet" and len(eng.cmd) >= 2:
            dll_name = Path(eng.cmd[1]).name
            cmd.extend([
                "-engine",
                "cmd=dotnet",
                f"args={dll_name}",
                f"dir={eng.bin_dir}",
                f"name={eng.version.tag}",
            ])
        else:
            exe_name = Path(exe_cmd).name
            cmd.extend([
                "-engine",
                f"cmd={exe_name}",
                f"dir={eng.bin_dir}",
                f"name={eng.version.tag}",
            ])

    return cmd


def merge_fastchess_ratings(
    standings: List[EngineStanding],
    fc_ratings: Dict[str, Tuple[Optional[float], Optional[float], Optional[float], Optional[float]]],
) -> None:
    """Attaches fastchess Elo/nElo estimates to standings and re-ranks by Elo when available."""
    for st in standings:
        if st.tag in fc_ratings:
            elo, elo_err, nelo, nelo_err = fc_ratings[st.tag]
            st.elo = elo
            st.elo_err = elo_err
            st.nelo = nelo
            st.nelo_err = nelo_err

    standings.sort(
        key=lambda x: (
            -round(x.score_pct, 4),
            -(x.elo if x.elo is not None else -99999.0),
            -x.points,
            -x.wins,
            x.tag,
        )
    )
    for idx, st in enumerate(standings, start=1):
        st.rank = idx


def write_standings_files(
    out_dir: Path,
    standings: List[EngineStanding],
    meta: Dict[str, object],
) -> Tuple[Path, Path]:
    json_path = out_dir / "standings.json"
    csv_path = out_dir / "standings.csv"

    payload = {
        "meta": meta,
        "standings": [dataclasses.asdict(s) for s in standings],
    }
    json_path.write_text(json.dumps(payload, indent=2), encoding="utf-8")

    with csv_path.open("w", newline="", encoding="utf-8") as fh:
        writer = csv.writer(fh)
        writer.writerow(["Rank", "Tag", "Family", "Games", "Wins", "Draws", "Losses", "Points", "ScorePct", "DrawPct", "Elo", "EloErr", "nElo", "nEloErr"])
        for s in standings:
            writer.writerow([
                s.rank,
                s.tag,
                s.family,
                s.games,
                s.wins,
                s.draws,
                s.losses,
                f"{s.points:.1f}",
                f"{s.score_pct:.2f}",
                f"{s.draw_pct:.2f}",
                f"{s.elo:.2f}" if s.elo is not None else "",
                f"{s.elo_err:.2f}" if s.elo_err is not None else "",
                f"{s.nelo:.2f}" if s.nelo is not None else "",
                f"{s.nelo_err:.2f}" if s.nelo_err is not None else "",
            ])

    return json_path, csv_path


def write_html_report(
    report_path: Path,
    standings: List[EngineStanding],
    h2h: Dict[str, Dict[str, Tuple[float, int]]],
    meta: Dict[str, object],
) -> None:
    report_path.parent.mkdir(parents=True, exist_ok=True)
    champion = standings[0] if standings else None
    top_anak = next((s for s in standings if s.family == "anak"), None)
    top_zanak = next((s for s in standings if s.family == "zanak"), None)

    rows_html = []
    for s in standings:
        badge_cls = "badge-zanak" if s.family == "zanak" else "badge-anak"
        elo_str = f"{s.elo:+.1f}" if s.elo is not None else "-"
        nelo_str = f"{s.nelo:+.1f}" if s.nelo is not None else "-"
        rows_html.append(
            f"<tr data-family='{html.escape(s.family)}'>"
            f"<td>{s.rank}</td>"
            f"<td><code>{html.escape(s.tag)}</code></td>"
            f"<td><span class='badge {badge_cls}'>{html.escape(s.family)}</span></td>"
            f"<td>{s.games}</td>"
            f"<td>{s.wins}</td>"
            f"<td>{s.draws}</td>"
            f"<td>{s.losses}</td>"
            f"<td>{s.points:.1f}</td>"
            f"<td><div class='bar-wrap'><div class='bar' style='width:{min(100.0, max(0.0, s.score_pct)):.1f}%'></div><span>{s.score_pct:.1f}%</span></div></td>"
            f"<td>{s.draw_pct:.1f}%</td>"
            f"<td>{elo_str}</td>"
            f"<td>{nelo_str}</td>"
            f"</tr>"
        )

    # Crosstable (ordered by rank)
    tags_ordered = [s.tag for s in standings]
    cross_header = "".join(f"<th title='{html.escape(t)}'>{html.escape(t)}</th>" for t in tags_ordered)
    cross_rows = []
    for a in tags_ordered:
        cells = []
        for b in tags_ordered:
            if a == b:
                cells.append("<td class='diag'>—</td>")
            else:
                pts, cnt = h2h.get(a, {}).get(b, (0.0, 0))
                if cnt == 0:
                    cells.append("<td>·</td>")
                else:
                    pct = pts / cnt
                    cls = "win" if pct > 0.5 else ("loss" if pct < 0.5 else "draw")
                    cells.append(f"<td class='{cls}' title='{html.escape(a)} vs {html.escape(b)}: {pts:g}/{cnt}'>{pts:g}/{cnt}</td>")
        cross_rows.append(f"<tr><th>{html.escape(a)}</th>{''.join(cells)}</tr>")

    doc = f"""<!doctype html>
<html lang="en">
<head>
<meta charset="utf-8">
<title>Anak &amp; Zanak Round-Robin Tournament</title>
<style>
  :root {{ --bg:#0f1419; --card:#182028; --text:#e6edf3; --muted:#8b949e; --border:#2b3540; --accent:#58a6ff; --anak:#2ea043; --zanak:#a371f7; }}
  body {{ margin:0; padding:24px; font-family:system-ui,-apple-system,Segoe UI,Roboto,sans-serif; background:var(--bg); color:var(--text); }}
  h1,h2 {{ margin:0 0 12px; }}
  .meta {{ color:var(--muted); margin-bottom:20px; font-size:14px; }}
  .cards {{ display:grid; grid-template-columns:repeat(auto-fit,minmax(200px,1fr)); gap:12px; margin-bottom:24px; }}
  .card {{ background:var(--card); border:1px solid var(--border); border-radius:10px; padding:14px; }}
  .card .label {{ font-size:12px; color:var(--muted); text-transform:uppercase; letter-spacing:.04em; }}
  .card .val {{ font-size:20px; font-weight:700; margin-top:4px; }}
  .controls {{ margin-bottom:12px; display:flex; gap:8px; }}
  button {{ background:var(--card); color:var(--text); border:1px solid var(--border); border-radius:6px; padding:6px 12px; cursor:pointer; }}
  button.active {{ border-color:var(--accent); color:var(--accent); }}
  table {{ width:100%; border-collapse:collapse; background:var(--card); border:1px solid var(--border); border-radius:8px; overflow:hidden; font-size:13px; }}
  th,td {{ padding:8px 10px; border-bottom:1px solid var(--border); text-align:left; }}
  th {{ background:#141b22; color:var(--muted); font-weight:600; }}
  .badge {{ padding:2px 8px; border-radius:999px; font-size:11px; font-weight:600; text-transform:uppercase; }}
  .badge-anak {{ background:rgba(46,160,67,.2); color:#56d364; }}
  .badge-zanak {{ background:rgba(163,113,247,.2); color:#d2a8ff; }}
  .bar-wrap {{ position:relative; background:#0d1117; border-radius:4px; height:18px; min-width:90px; overflow:hidden; }}
  .bar {{ height:100%; background:linear-gradient(90deg,#1f6feb,#58a6ff); }}
  .bar-wrap span {{ position:absolute; inset:0; display:flex; align-items:center; justify-content:center; font-size:11px; font-weight:600; }}
  .cross-wrap {{ overflow:auto; max-height:70vh; margin-top:12px; border:1px solid var(--border); border-radius:8px; }}
  .cross th, .cross td {{ text-align:center; font-size:11px; padding:4px 6px; white-space:nowrap; }}
  .cross td.diag {{ background:#0d1117; color:var(--muted); }}
  .cross td.win {{ background:rgba(46,160,67,.2); color:#7ee787; }}
  .cross td.loss {{ background:rgba(248,81,73,.18); color:#ffa198; }}
  .cross td.draw {{ background:rgba(139,148,158,.15); color:var(--muted); }}
</style>
</head>
<body>
  <h1>Anak &amp; Zanak Bullet Round-Robin Tournament</h1>
  <div class="meta">
    Time Control: <b>{html.escape(str(meta.get("tc", "")))}</b> &middot;
    Rounds: <b>{html.escape(str(meta.get("rounds", "")))}</b> &middot;
    Openings: <b>Standard Startpos (No Set Openings)</b> &middot;
    Total Games: <b>{html.escape(str(meta.get("total_games", 0)))}</b> &middot;
    Duration: <b>{html.escape(str(meta.get("elapsed_s", 0)))}s</b>
  </div>

  <div class="cards">
    <div class="card"><div class="label">Engines</div><div class="val">{len(standings)}</div></div>
    <div class="card"><div class="label">Champion</div><div class="val">{html.escape(champion.tag) if champion else "-"}</div></div>
    <div class="card"><div class="label">Top Anak</div><div class="val">{html.escape(top_anak.tag) if top_anak else "-"}</div></div>
    <div class="card"><div class="label">Top Zanak</div><div class="val">{html.escape(top_zanak.tag) if top_zanak else "-"}</div></div>
  </div>

  <div class="controls">
    <button class="active" onclick="filterFamily('all', this)">All ({len(standings)})</button>
    <button onclick="filterFamily('anak', this)">Anak</button>
    <button onclick="filterFamily('zanak', this)">Zanak</button>
  </div>

  <table id="leaderboard">
    <thead>
      <tr><th>Rank</th><th>Version</th><th>Family</th><th>Games</th><th>W</th><th>D</th><th>L</th><th>Pts</th><th>Score %</th><th>Draw %</th><th>Elo</th><th>nElo</th></tr>
    </thead>
    <tbody>
      {"".join(rows_html)}
    </tbody>
  </table>

  <h2 style="margin-top:28px;">Head-to-Head Crosstable</h2>
  <div class="cross-wrap">
    <table class="cross">
      <thead><tr><th>Engine</th>{cross_header}</tr></thead>
      <tbody>{"".join(cross_rows)}</tbody>
    </table>
  </div>

<script>
function filterFamily(fam, btn) {{
  document.querySelectorAll('.controls button').forEach(b => b.classList.remove('active'));
  btn.classList.add('active');
  document.querySelectorAll('#leaderboard tbody tr').forEach(tr => {{
    tr.style.display = (fam === 'all' || tr.dataset.family === fam) ? '' : 'none';
  }});
}}
</script>
</body>
</html>
"""
    report_path.write_text(doc, encoding="utf-8")


def print_standings_table(standings: List[EngineStanding]) -> None:
    print()
    print("=" * 92)
    print(f"{'Rank':>4}  {'Version':<18} {'Family':<6} {'Games':>5} {'W-D-L':<13} {'Pts':>6} {'Score%':>7} {'Elo':>8} {'nElo':>8}")
    print("-" * 92)
    for s in standings:
        wdl = f"{s.wins}-{s.draws}-{s.losses}"
        elo_str = f"{s.elo:+.1f}" if s.elo is not None else "-"
        nelo_str = f"{s.nelo:+.1f}" if s.nelo is not None else "-"
        print(
            f"{s.rank:>4}  {s.tag:<18} {s.family:<6} {s.games:>5} {wdl:<13} "
            f"{s.points:>6.1f} {s.score_pct:>6.1f}% {elo_str:>8} {nelo_str:>8}"
        )
    print("=" * 92)


def main(argv: Optional[List[str]] = None) -> int:
    default_concurrency = max(1, min(8, (os.cpu_count() or 4) // 2))
    parser = argparse.ArgumentParser(
        description="Build every version of Anak & Zanak and run a bullet round-robin tournament."
    )
    parser.add_argument("--engine", choices=("all", "anak", "zanak"), default="all")
    parser.add_argument("--versions", default=None, help="Comma-separated tag names or globs (e.g. 'v1.2.*,zanak-v1.*').")
    parser.add_argument("--commits", default=None, help="Comma-separated git commit hashes/refs to include.")
    parser.add_argument("--pre-tag", default=None, help="Include all commits strictly before the given tag (e.g. 'v1.0.0').")
    parser.add_argument("--include-pre-v001", action="store_true", help="Include all Anak commits strictly before v0.0.1.")
    parser.add_argument("--include-current", action="store_true", help="Include current working tree Anak/Zanak builds.")
    parser.add_argument("--rebuild", action="store_true", help="Force rebuild cached release binaries.")
    parser.add_argument("--cache-dir", type=Path, default=DEFAULT_CACHE_DIR)
    parser.add_argument("--tc", default="1+0.01", help="Bullet time control (default: 1+0.01).")
    parser.add_argument("--rounds", type=int, default=2, help="Number of round-robin rounds (default: 2).")
    parser.add_argument("--concurrency", type=int, default=default_concurrency, help=f"Concurrent games (default: {default_concurrency}).")
    parser.add_argument("--hash", dest="hash_mb", type=int, default=32, help="Per-engine Hash MB (default: 32).")
    parser.add_argument("--threads", type=int, default=1, help="Per-engine Threads (default: 1).")
    parser.add_argument("--timemargin", type=int, default=500, help="Time margin in ms for bullet clock spikes (default: 500).")
    parser.add_argument("--startup-ms", type=int, default=30000, help="Max ms to wait for engine uciok on startup (default: 30000).")
    parser.add_argument("--skip-preflight", action="store_true", help="Skip UCI startup preflight check.")
    parser.add_argument("--no-adjudication", action="store_true", help="Disable fastchess resign/draw adjudication.")
    parser.add_argument("--no-recover", action="store_true", help="Disable fastchess -recover.")
    parser.add_argument("--out-dir", type=Path, default=None, help="Output directory for PGN, JSON, CSV, and HTML report.")
    args = parser.parse_args(argv)

    if not FASTCHESS_EXE.exists():
        print(f"Error: fastchess executable not found at {FASTCHESS_EXE}", file=sys.stderr)
        return 1

    patterns = [p.strip() for p in args.versions.split(",")] if args.versions else None
    versions = vb.discover_versions(
        REPO_ROOT,
        engine_filter=args.engine,
        version_patterns=patterns,
        include_current=args.include_current,
    )
    if args.include_pre_v001:
        versions = vb.discover_pre_release_commits(REPO_ROOT) + versions
    if args.pre_tag:
        versions = vb.discover_pre_release_commits(REPO_ROOT, first_tag=args.pre_tag) + versions
    if args.commits:
        commit_refs = [c.strip() for c in args.commits.split(",") if c.strip()]
        versions = vb.discover_commits(REPO_ROOT, commit_refs) + versions
    if not versions:
        print("No matching versions found.", file=sys.stderr)
        return 1

    print(f"[+] Discovered {len(versions)} version(s). Ensuring Release builds...")
    built: List[BuiltEngine] = []
    failed: List[Tuple[str, str]] = []
    for rv in versions:
        cmd, bin_dir, build_s, err = vb.build_version(
            REPO_ROOT, args.cache_dir, rv, rebuild=args.rebuild
        )
        if cmd is None:
            print(f"  [!] Skipping {rv.tag}: {err}")
            failed.append((rv.tag, err))
            continue

        if not args.skip_preflight:
            ok, preflight_err = preflight_engine(cmd, bin_dir, timeout_s=max(5.0, args.startup_ms / 1000.0))
            if not ok:
                print(f"  [!] Skipping {rv.tag}: UCI preflight failed ({preflight_err})")
                failed.append((rv.tag, f"UCI preflight: {preflight_err}"))
                continue

        status = "cached" if build_s == 0.0 else f"built in {build_s:.1f}s"
        print(f"  [+] {rv.tag} ({status})")
        built.append(BuiltEngine(version=rv, cmd=cmd, bin_dir=bin_dir, build_seconds=build_s))

    if len(built) < 2:
        print("Need at least 2 buildable engines to run a tournament.", file=sys.stderr)
        return 1

    n_eng = len(built)
    total_games = n_eng * (n_eng - 1) * args.rounds // 2
    timestamp = datetime.now().strftime("%Y%m%d_%H%M%S")
    out_dir = args.out_dir or (args.cache_dir / "tournaments" / timestamp)
    out_dir.mkdir(parents=True, exist_ok=True)
    pgn_path = out_dir / "tournament.pgn"

    print(
        f"\n[+] Starting round-robin tournament: {n_eng} engines, {args.rounds} rounds, "
        f"{total_games} total games, TC={args.tc}, concurrency={args.concurrency}, no set openings"
    )
    fc_cmd = build_fastchess_command(
        FASTCHESS_EXE,
        built,
        pgn_path=pgn_path,
        tc=args.tc,
        rounds=args.rounds,
        concurrency=args.concurrency,
        hash_mb=args.hash_mb,
        threads=args.threads,
        timemargin_ms=args.timemargin,
        startup_ms=args.startup_ms,
        adjudicate=not args.no_adjudication,
        recover=not args.no_recover,
    )

    t0 = time.perf_counter()
    captured_lines: List[str] = []
    proc = subprocess.Popen(
        fc_cmd,
        cwd=str(out_dir),
        stdout=subprocess.PIPE,
        stderr=subprocess.STDOUT,
        text=True,
        encoding="utf-8",
        errors="replace",
        bufsize=1,
    )
    assert proc.stdout is not None
    for line in proc.stdout:
        print(line, end="")
        captured_lines.append(line)
    rc = proc.wait()
    elapsed_s = round(time.perf_counter() - t0, 1)

    fc_output = "".join(captured_lines)
    fc_ratings = parse_fastchess_standings(fc_output)
    standings, h2h = parse_pgn_results(pgn_path, built)
    merge_fastchess_ratings(standings, fc_ratings)

    meta: Dict[str, object] = {
        "tc": args.tc,
        "rounds": args.rounds,
        "concurrency": args.concurrency,
        "hash_mb": args.hash_mb,
        "threads": args.threads,
        "openings": "startpos",
        "engines_count": len(built),
        "skipped_builds": [{"tag": t, "error": e} for t, e in failed],
        "total_games": sum(s.games for s in standings) // 2,
        "elapsed_s": elapsed_s,
        "pgn_path": str(pgn_path),
    }

    json_path, csv_path = write_standings_files(out_dir, standings, meta)
    report_path = out_dir / "report.html"
    write_html_report(report_path, standings, h2h, meta)

    latest_report = args.cache_dir / "reports" / "tournament_latest.html"
    latest_report.parent.mkdir(parents=True, exist_ok=True)
    shutil.copy2(report_path, latest_report)

    print_standings_table(standings)
    print(f"PGN:    {pgn_path}")
    print(f"JSON:   {json_path}")
    print(f"CSV:    {csv_path}")
    print(f"Report: {report_path} (also {latest_report})")
    return rc


if __name__ == "__main__":
    raise SystemExit(main())
