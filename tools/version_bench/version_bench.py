#!/usr/bin/env python3
"""
Anak & Zanak Version Benchmark (FEN Evolution Tracker)

Builds every released version of Anak (v*) and Zanak (zanak-v*) from git tags
without modifying the working tree (via `git archive`), caches the compiled
binaries, runs them on a given FEN position with identical UCI settings, and
displays how depth, best move, eval, nodes, NPS, and principal variation evolve.
"""

from __future__ import annotations

import argparse
import dataclasses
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
import zipfile

REPO_ROOT = Path(__file__).resolve().parent.parent.parent
DEFAULT_CACHE_DIR = REPO_ROOT / "artifacts" / "version_bench"
DEFAULT_FEN = "rnbqkbnr/pppppppp/8/8/8/8/PPPPPPPP/RNBQKBNR w KQkq - 0 1"

ANAK_TAG_RE = re.compile(r"^v(\d+)\.(\d+)\.(\d+)$")
ZANAK_TAG_RE = re.compile(r"^zanak-v(\d+)\.(\d+)\.(\d+)$")


@dataclasses.dataclass(frozen=True)
class ReleaseVersion:
    tag: str
    family: str  # "anak" or "zanak"
    semver: Tuple[int, int, int]
    is_current: bool = False
    ref: Optional[str] = None

    @property
    def git_ref(self) -> str:
        return self.ref or self.tag

    @property
    def sort_key(self) -> Tuple[int, Tuple[int, int, int]]:
        family_order = 0 if self.family == "anak" else 1
        return (family_order, self.semver)


@dataclasses.dataclass
class UciInfo:
    depth: Optional[int] = None
    seldepth: Optional[int] = None
    score_type: Optional[str] = None  # "cp" or "mate"
    score_val: Optional[int] = None
    nodes: Optional[int] = None
    nps: Optional[int] = None
    time_ms: Optional[int] = None
    multipv: int = 1
    pv: List[str] = dataclasses.field(default_factory=list)


@dataclasses.dataclass
class RunResult:
    tag: str
    family: str
    status: str  # "ok", "build_error", "run_error"
    id_name: str = ""
    depth: Optional[int] = None
    seldepth: Optional[int] = None
    bestmove: str = ""
    ponder: str = ""
    score_type: Optional[str] = None
    score_val: Optional[int] = None
    nodes: Optional[int] = None
    nps: Optional[int] = None
    time_ms: Optional[int] = None
    pv: List[str] = dataclasses.field(default_factory=list)
    build_seconds: float = 0.0
    error: str = ""


def parse_release_tag(tag: str) -> Optional[ReleaseVersion]:
    tag = tag.strip()
    m = ANAK_TAG_RE.match(tag)
    if m:
        return ReleaseVersion(
            tag=tag,
            family="anak",
            semver=(int(m.group(1)), int(m.group(2)), int(m.group(3))),
        )
    m = ZANAK_TAG_RE.match(tag)
    if m:
        return ReleaseVersion(
            tag=tag,
            family="zanak",
            semver=(int(m.group(1)), int(m.group(2)), int(m.group(3))),
        )
    return None


def discover_versions(
    repo_root: Path,
    engine_filter: str = "all",
    version_patterns: Optional[List[str]] = None,
    include_current: bool = False,
) -> List[ReleaseVersion]:
    proc = subprocess.run(
        ["git", "-C", str(repo_root), "tag", "-l"],
        capture_output=True,
        text=True,
        check=True,
    )
    versions: List[ReleaseVersion] = []
    for line in proc.stdout.splitlines():
        rv = parse_release_tag(line)
        if rv is None:
            continue
        if engine_filter != "all" and rv.family != engine_filter:
            continue
        versions.append(rv)

    versions.sort(key=lambda v: v.sort_key)

    if version_patterns:
        compiled = [
            re.compile("^" + re.escape(p.strip()).replace(r"\*", ".*") + "$")
            for p in version_patterns
            if p.strip()
        ]
        versions = [
            v for v in versions if any(rx.match(v.tag) for rx in compiled)
        ]

    if include_current:
        if engine_filter in ("all", "anak"):
            versions.append(
                ReleaseVersion(
                    tag="current-anak",
                    family="anak",
                    semver=(999, 999, 999),
                    is_current=True,
                )
            )
        if engine_filter in ("all", "zanak"):
            versions.append(
                ReleaseVersion(
                    tag="current-zanak",
                    family="zanak",
                    semver=(999, 999, 999),
                    is_current=True,
                )
            )

    return versions


def discover_commits(
    repo_root: Path,
    commit_refs: List[str],
    family: str = "anak",
) -> List[ReleaseVersion]:
    """Resolves explicit git commit refs into ReleaseVersion entries."""
    result: List[ReleaseVersion] = []
    for idx, raw_ref in enumerate(commit_refs):
        ref = raw_ref.strip()
        if not ref:
            continue
        proc = subprocess.run(
            ["git", "-C", str(repo_root), "rev-parse", "--short", ref],
            capture_output=True,
            text=True,
        )
        if proc.returncode != 0:
            continue
        sha = proc.stdout.strip()
        result.append(
            ReleaseVersion(
                tag=f"commit-{sha}",
                family=family,
                semver=(0, 0, -1000 + idx),
                ref=sha,
            )
        )
    return result


def discover_pre_release_commits(
    repo_root: Path,
    first_tag: str = "v0.0.1",
    family: str = "anak",
) -> List[ReleaseVersion]:
    """Returns all commits strictly before `first_tag` in chronological order."""
    proc = subprocess.run(
        ["git", "-C", str(repo_root), "rev-list", "--reverse", f"{first_tag}^"],
        capture_output=True,
        text=True,
    )
    if proc.returncode != 0:
        return []
    shas = [line.strip()[:7] for line in proc.stdout.splitlines() if line.strip()]
    return [
        ReleaseVersion(
            tag=f"pre-{idx + 1:02d}-{sha}",
            family=family,
            semver=(0, 0, -1000 + idx),
            ref=sha,
        )
        for idx, sha in enumerate(shas)
    ]


def parse_uci_info_line(line: str) -> Optional[UciInfo]:
    stripped = line.strip()
    if not stripped.startswith("info "):
        return None

    tokens = stripped.split()
    info = UciInfo()
    i = 1
    n = len(tokens)
    while i < n:
        tok = tokens[i]
        if tok == "depth" and i + 1 < n:
            try:
                info.depth = int(tokens[i + 1])
            except ValueError:
                pass
            i += 2
        elif tok == "seldepth" and i + 1 < n:
            try:
                info.seldepth = int(tokens[i + 1])
            except ValueError:
                pass
            i += 2
        elif tok == "multipv" and i + 1 < n:
            try:
                info.multipv = int(tokens[i + 1])
            except ValueError:
                pass
            i += 2
        elif tok == "nodes" and i + 1 < n:
            try:
                info.nodes = int(tokens[i + 1])
            except ValueError:
                pass
            i += 2
        elif tok == "nps" and i + 1 < n:
            try:
                info.nps = int(tokens[i + 1])
            except ValueError:
                pass
            i += 2
        elif tok == "time" and i + 1 < n:
            try:
                info.time_ms = int(tokens[i + 1])
            except ValueError:
                pass
            i += 2
        elif tok == "score" and i + 2 < n:
            stype = tokens[i + 1]
            if stype in ("cp", "mate"):
                try:
                    info.score_type = stype
                    info.score_val = int(tokens[i + 2])
                except ValueError:
                    pass
                i += 3
            else:
                i += 2
        elif tok == "pv":
            info.pv = tokens[i + 1 :]
            break
        else:
            i += 1

    if info.score_type is None and not info.pv:
        return None
    return info


def format_score(score_type: Optional[str], score_val: Optional[int]) -> str:
    if score_type is None or score_val is None:
        return "-"
    if score_type == "cp":
        return f"{score_val / 100.0:+.2f}"
    if score_type == "mate":
        return f"#{score_val}"
    return "-"


def format_int(val: Optional[int]) -> str:
    if val is None:
        return "-"
    return f"{val:,}"


def _find_executable(bin_dir: Path, family: str) -> Optional[List[str]]:
    exe_names = ["zanak.exe", "zanak"] if family == "zanak" else ["anak.exe", "anak"]
    for name in exe_names:
        candidate = bin_dir / name
        if candidate.exists():
            return [str(candidate)]
    dll_names = ["zanak.dll", "Zanak.dll"] if family == "zanak" else ["anak.dll", "Anak.Protocol.dll"]
    for name in dll_names:
        candidate = bin_dir / name
        if candidate.exists():
            return ["dotnet", str(candidate)]
    return None


def build_version(
    repo_root: Path,
    cache_dir: Path,
    rv: ReleaseVersion,
    rebuild: bool = False,
    keep_src: bool = False,
) -> Tuple[Optional[List[str]], Path, float, str]:
    """
    Exports `rv.tag` via `git archive` (unless `rv.is_current`), builds it in
    Release mode into `cache_dir/bin/<tag>`, and returns `(cmd, bin_dir, build_s, err)`.
    """
    bin_dir = cache_dir / "bin" / rv.tag
    marker = bin_dir / ".build_ok"

    if not rebuild and not rv.is_current and marker.exists():
        cmd = _find_executable(bin_dir, rv.family)
        if cmd is not None:
            return cmd, bin_dir, 0.0, ""

    t0 = time.perf_counter()
    if bin_dir.exists():
        shutil.rmtree(bin_dir, ignore_errors=True)
    bin_dir.mkdir(parents=True, exist_ok=True)

    src_dir: Optional[Path] = None
    zip_path: Optional[Path] = None
    try:
        if rv.is_current:
            work_root = repo_root
        else:
            src_dir = cache_dir / "src" / rv.tag
            zip_path = cache_dir / "src" / f"{rv.tag}.zip"
            src_dir.parent.mkdir(parents=True, exist_ok=True)
            if src_dir.exists():
                shutil.rmtree(src_dir, ignore_errors=True)

            arch = subprocess.run(
                ["git", "-C", str(repo_root), "archive", "--format=zip", rv.git_ref, "-o", str(zip_path)],
                capture_output=True,
                text=True,
            )
            if arch.returncode != 0:
                return None, bin_dir, time.perf_counter() - t0, f"git archive failed: {arch.stderr.strip()}"

            with zipfile.ZipFile(zip_path, "r") as zf:
                zf.extractall(src_dir)
            work_root = src_dir

        rel_csproj = (
            Path("src") / "Zanak" / "Zanak.csproj"
            if rv.family == "zanak"
            else Path("src") / "Anak.Protocol" / "Anak.Protocol.csproj"
        )
        csproj = work_root / rel_csproj
        if not csproj.exists():
            return None, bin_dir, time.perf_counter() - t0, f"Missing project file: {rel_csproj}"

        build_proc = subprocess.run(
            [
                "dotnet",
                "build",
                str(csproj),
                "-c",
                "Release",
                "-o",
                str(bin_dir),
                "--nologo",
                "-v",
                "q",
            ],
            cwd=str(work_root),
            capture_output=True,
            text=True,
        )
        if build_proc.returncode != 0:
            err_msg = (build_proc.stderr or build_proc.stdout).strip().splitlines()
            tail = " | ".join(err_msg[-3:]) if err_msg else "dotnet build failed"
            return None, bin_dir, time.perf_counter() - t0, tail

        cmd = _find_executable(bin_dir, rv.family)
        if cmd is None:
            return None, bin_dir, time.perf_counter() - t0, "Built binary not found in output directory"

        if not rv.is_current:
            marker.write_text(f"{rv.tag}\n", encoding="utf-8")

        return cmd, bin_dir, time.perf_counter() - t0, ""
    finally:
        if zip_path is not None and zip_path.exists():
            try:
                zip_path.unlink()
            except OSError:
                pass
        if src_dir is not None and not keep_src and src_dir.exists():
            shutil.rmtree(src_dir, ignore_errors=True)


def build_go_command(
    movetime_ms: Optional[int] = None,
    nodes: Optional[int] = None,
    depth: Optional[int] = None,
    wtime_ms: Optional[int] = None,
    btime_ms: Optional[int] = None,
    winc_ms: int = 0,
    binc_ms: int = 0,
    movestogo: Optional[int] = None,
) -> str:
    if wtime_ms is not None or btime_ms is not None:
        wt = wtime_ms if wtime_ms is not None else btime_ms
        bt = btime_ms if btime_ms is not None else wtime_ms
        parts = ["go", f"wtime {wt}", f"btime {bt}", f"winc {winc_ms}", f"binc {binc_ms}"]
        if movestogo is not None:
            parts.append(f"movestogo {movestogo}")
        return " ".join(parts)
    if nodes is not None:
        return f"go nodes {nodes}"
    if depth is not None:
        return f"go depth {depth}"
    ms = movetime_ms if movetime_ms is not None else 1000
    return f"go movetime {ms}"


def run_uci_position(
    cmd: List[str],
    cwd: Path,
    rv: ReleaseVersion,
    fen: str,
    movetime_ms: Optional[int] = 1000,
    nodes: Optional[int] = None,
    depth: Optional[int] = None,
    wtime_ms: Optional[int] = None,
    btime_ms: Optional[int] = None,
    winc_ms: int = 0,
    binc_ms: int = 0,
    movestogo: Optional[int] = None,
    threads: int = 1,
    hash_mb: int = 64,
    timeout_s: float = 60.0,
    build_seconds: float = 0.0,
) -> RunResult:
    result = RunResult(
        tag=rv.tag,
        family=rv.family,
        status="ok",
        build_seconds=build_seconds,
    )

    try:
        proc = subprocess.Popen(
            cmd,
            cwd=str(cwd),
            stdin=subprocess.PIPE,
            stdout=subprocess.PIPE,
            stderr=subprocess.STDOUT,
            text=True,
            encoding="utf-8",
            errors="replace",
            bufsize=1,
        )
    except OSError as exc:
        result.status = "run_error"
        result.error = f"Failed to launch: {exc}"
        return result

    assert proc.stdin is not None
    assert proc.stdout is not None

    def send(line: str) -> None:
        proc.stdin.write(line + "\n")
        proc.stdin.flush()

    def read_until(prefix: str, deadline: float) -> List[str]:
        lines: List[str] = []
        while time.monotonic() < deadline:
            raw = proc.stdout.readline()
            if raw == "":
                break
            s = raw.strip()
            if s:
                lines.append(s)
            if s.startswith(prefix):
                return lines
        raise TimeoutError(f"Timed out waiting for '{prefix}'")

    try:
        deadline = time.monotonic() + timeout_s
        send("uci")
        uci_lines = read_until("uciok", deadline)

        options: set[str] = set()
        for l in uci_lines:
            if l.startswith("id name "):
                result.id_name = l[len("id name ") :].strip()
            elif l.startswith("option name "):
                rest = l[len("option name ") :]
                opt_name = rest.split(" type ", 1)[0].strip()
                options.add(opt_name.lower())

        if "threads" in options:
            send(f"setoption name Threads value {threads}")
        if "hash" in options:
            send(f"setoption name Hash value {hash_mb}")

        send("isready")
        read_until("readyok", deadline)

        send("ucinewgame")
        send("isready")
        read_until("readyok", deadline)

        send(f"position fen {fen}")
        send(
            build_go_command(
                movetime_ms=movetime_ms,
                nodes=nodes,
                depth=depth,
                wtime_ms=wtime_ms,
                btime_ms=btime_ms,
                winc_ms=winc_ms,
                binc_ms=binc_ms,
                movestogo=movestogo,
            )
        )

        search_lines = read_until("bestmove", deadline)
        best_info: Optional[UciInfo] = None
        for l in search_lines:
            if l.startswith("bestmove "):
                parts = l.split()
                if len(parts) >= 2:
                    result.bestmove = parts[1]
                if "ponder" in parts:
                    pidx = parts.index("ponder")
                    if pidx + 1 < len(parts):
                        result.ponder = parts[pidx + 1]
            elif l.startswith("info "):
                parsed = parse_uci_info_line(l)
                if parsed is not None and parsed.multipv == 1:
                    if parsed.depth is not None and (parsed.score_type is not None or parsed.pv):
                        best_info = parsed

        if best_info is not None:
            result.depth = best_info.depth
            result.seldepth = best_info.seldepth
            result.score_type = best_info.score_type
            result.score_val = best_info.score_val
            result.nodes = best_info.nodes
            result.nps = best_info.nps
            result.time_ms = best_info.time_ms
            result.pv = best_info.pv

        try:
            send("quit")
            proc.wait(timeout=2.0)
        except Exception:
            proc.kill()
    except Exception as exc:
        result.status = "run_error"
        result.error = str(exc)
        try:
            proc.kill()
        except Exception:
            pass

    return result


def print_results_table(results: List[RunResult], fen: str, go_desc: str, pv_limit: int = 6) -> None:
    print("\n" + "=" * 116)
    print(f"FEN: {fen}")
    print(f"Settings: {go_desc}")
    print("=" * 116)

    for family in ("anak", "zanak"):
        fam_rows = [r for r in results if r.family == family]
        if not fam_rows:
            continue
        print(f"\n[{family.upper()} RELEASES ({len(fam_rows)})]")
        header = (
            f"  {'Version':<14} {'Depth':>6} {'Move':<8} {'Eval':>8} "
            f"{'Nodes':>12} {'NPS':>12} {'Time':>7}  {'Best Line (PV)'}"
        )
        print(header)
        print("  " + "-" * 112)

        prev_move: Optional[str] = None
        for r in fam_rows:
            if r.status != "ok":
                print(f"  {r.tag:<14} {'ERR':>6} {'-':<8} {'-':>8} {'-':>12} {'-':>12} {'-':>7}  [{r.status}] {r.error[:50]}")
                continue

            depth_str = (
                f"{r.depth}/{r.seldepth}" if r.depth is not None and r.seldepth is not None
                else (str(r.depth) if r.depth is not None else "-")
            )
            move_changed = prev_move is not None and r.bestmove and r.bestmove != prev_move
            move_str = f"{r.bestmove}*" if move_changed else (r.bestmove or "-")
            if r.bestmove:
                prev_move = r.bestmove

            eval_str = format_score(r.score_type, r.score_val)
            nodes_str = format_int(r.nodes)
            nps_str = format_int(r.nps)
            time_str = f"{r.time_ms}ms" if r.time_ms is not None else "-"
            pv_slice = r.pv[:pv_limit]
            pv_str = " ".join(pv_slice) + (" ..." if len(r.pv) > pv_limit else "")
            print(
                f"  {r.tag:<14} {depth_str:>6} {move_str:<8} {eval_str:>8} "
                f"{nodes_str:>12} {nps_str:>12} {time_str:>7}  {pv_str}"
            )
    print("\n  (* indicates bestmove changed from previous release)\n")


def write_html_report(results: List[RunResult], fen: str, go_desc: str, out_path: Path) -> None:
    out_path.parent.mkdir(parents=True, exist_ok=True)
    payload = [
        {
            "tag": r.tag,
            "family": r.family,
            "status": r.status,
            "id_name": r.id_name,
            "depth": r.depth,
            "seldepth": r.seldepth,
            "bestmove": r.bestmove,
            "eval_str": format_score(r.score_type, r.score_val),
            "cp": (
                r.score_val
                if r.score_type == "cp"
                else (10000 if (r.score_type == "mate" and (r.score_val or 0) > 0) else (-10000 if r.score_type == "mate" else None))
            ),
            "nodes": r.nodes,
            "nps": r.nps,
            "time_ms": r.time_ms,
            "pv": " ".join(r.pv),
            "error": r.error,
        }
        for r in results
    ]

    html_doc = f"""<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="utf-8" />
<title>Anak &amp; Zanak Version Evolution</title>
<style>
  :root {{
    --bg: #0f172a; --card: #1e293b; --border: #334155;
    --text: #e2e8f0; --muted: #94a3b8; --accent: #38bdf8; --accent2: #a78bfa; --good: #4ade80;
  }}
  body {{ font-family: system-ui, -apple-system, sans-serif; background: var(--bg); color: var(--text); margin: 0; padding: 24px; }}
  h1 {{ margin: 0 0 6px; font-size: 1.5rem; }}
  .meta {{ color: var(--muted); font-family: ui-monospace, monospace; font-size: 0.85rem; margin-bottom: 20px; }}
  .charts {{ display: grid; grid-template-columns: repeat(auto-fit, minmax(360px, 1fr)); gap: 16px; margin-bottom: 24px; }}
  .card {{ background: var(--card); border: 1px solid var(--border); border-radius: 10px; padding: 16px; }}
  .card h2 {{ margin: 0 0 10px; font-size: 1rem; color: var(--accent); }}
  svg {{ width: 100%; height: 180px; display: block; }}
  table {{ width: 100%; border-collapse: collapse; font-size: 0.88rem; }}
  th, td {{ padding: 8px 10px; border-bottom: 1px solid var(--border); text-align: left; }}
  th {{ color: var(--muted); font-weight: 600; }}
  td.num, th.num {{ text-align: right; font-variant-numeric: tabular-nums; }}
  .mono {{ font-family: ui-monospace, monospace; }}
  .badge {{ display: inline-block; padding: 2px 7px; border-radius: 999px; font-size: 0.75rem; font-weight: 600; }}
  .anak {{ background: rgba(56,189,248,.15); color: var(--accent); }}
  .zanak {{ background: rgba(167,139,250,.15); color: var(--accent2); }}
  .changed {{ color: var(--good); font-weight: 700; }}
</style>
</head>
<body>
  <h1>Anak &amp; Zanak Release Evolution</h1>
  <div class="meta">FEN: {html.escape(fen)}<br/>Settings: {html.escape(go_desc)}</div>
  <div class="charts">
    <div class="card"><h2>Search Depth</h2><svg id="chart-depth"></svg></div>
    <div class="card"><h2>Nodes Per Second (NPS)</h2><svg id="chart-nps"></svg></div>
    <div class="card"><h2>Evaluation (cp)</h2><svg id="chart-cp"></svg></div>
  </div>
  <div class="card">
    <table id="results-table">
      <thead>
        <tr>
          <th>Family</th><th>Version</th><th class="num">Depth</th><th>Move</th>
          <th class="num">Eval</th><th class="num">Nodes</th><th class="num">NPS</th><th>Best Line (PV)</th>
        </tr>
      </thead>
      <tbody></tbody>
    </table>
  </div>
<script>
const DATA = {json.dumps(payload)};
function drawChart(svgId, field) {{
  const svg = document.getElementById(svgId);
  const rows = DATA.filter(r => r.status === 'ok' && r[field] !== null);
  if (!rows.length) return;
  const W = 500, H = 180, P = 24;
  svg.setAttribute('viewBox', `0 0 ${{W}} ${{H}}`);
  const vals = rows.map(r => r[field]);
  let min = Math.min(...vals), max = Math.max(...vals);
  if (min === max) {{ min -= 1; max += 1; }}
  const x = i => P + (i / Math.max(1, rows.length - 1)) * (W - 2 * P);
  const y = v => H - P - ((v - min) / (max - min)) * (H - 2 * P);
  const pts = rows.map((r, i) => `${{x(i).toFixed(1)}},${{y(r[field]).toFixed(1)}}`).join(' ');
  let dots = rows.map((r, i) => {{
    const c = r.family === 'anak' ? '#38bdf8' : '#a78bfa';
    return `<circle cx="${{x(i).toFixed(1)}}" cy="${{y(r[field]).toFixed(1)}}" r="3.5" fill="${{c}}"><title>${{r.tag}}: ${{r[field].toLocaleString()}}</title></circle>`;
  }}).join('');
  svg.innerHTML = `<polyline fill="none" stroke="#475569" stroke-width="1.5" points="${{pts}}" />` + dots +
    `<text x="${{P}}" y="14" fill="#94a3b8" font-size="11">max: ${{max.toLocaleString()}}</text>` +
    `<text x="${{P}}" y="${{H - 6}}" fill="#94a3b8" font-size="11">min: ${{min.toLocaleString()}}</text>`;
}}
drawChart('chart-depth', 'depth');
drawChart('chart-nps', 'nps');
drawChart('chart-cp', 'cp');

const tbody = document.querySelector('#results-table tbody');
let prevByFam = {{}};
for (const r of DATA) {{
  const tr = document.createElement('tr');
  const changed = r.bestmove && prevByFam[r.family] && prevByFam[r.family] !== r.bestmove;
  if (r.bestmove) prevByFam[r.family] = r.bestmove;
  const depth = r.depth !== null ? (r.seldepth !== null ? `${{r.depth}}/${{r.seldepth}}` : r.depth) : '-';
  tr.innerHTML = `
    <td><span class="badge ${{r.family}}">${{r.family}}</span></td>
    <td class="mono">${{r.tag}}</td>
    <td class="num mono">${{depth}}</td>
    <td class="mono ${{changed ? 'changed' : ''}}">${{r.bestmove || r.status}}</td>
    <td class="num mono">${{r.eval_str}}</td>
    <td class="num mono">${{r.nodes !== null ? r.nodes.toLocaleString() : '-'}}</td>
    <td class="num mono">${{r.nps !== null ? r.nps.toLocaleString() : '-'}}</td>
    <td class="mono">${{r.pv || r.error}}</td>`;
  tbody.appendChild(tr);
}}
</script>
</body>
</html>"""
    out_path.write_text(html_doc, encoding="utf-8")


def main(argv: Optional[List[str]] = None) -> int:
    parser = argparse.ArgumentParser(
        description="Build and run every Anak & Zanak release on a FEN position."
    )
    parser.add_argument(
        "--fen",
        default=DEFAULT_FEN,
        help="FEN string to analyze (default: startpos)",
    )
    parser.add_argument(
        "--engine",
        choices=["all", "anak", "zanak"],
        default="all",
        help="Which engine family to benchmark (default: all)",
    )
    parser.add_argument(
        "--versions",
        default="",
        help="Comma-separated tag patterns (e.g. 'v0.0.1,v1.0.0,v1.2.*,zanak-v*')",
    )
    parser.add_argument(
        "--include-current",
        action="store_true",
        help="Also build and run the current working tree",
    )
    limit_group = parser.add_mutually_exclusive_group()
    limit_group.add_argument("--movetime", type=int, default=None, help="Search time per version in ms (default: 1000)")
    limit_group.add_argument("--nodes", type=int, default=None, help="Fixed node limit per version")
    limit_group.add_argument("--depth", type=int, default=None, help="Fixed depth per version")
    limit_group.add_argument("--wtime", type=int, default=None, help="White clock time in ms (triggers TimeManager)")

    parser.add_argument("--btime", type=int, default=None, help="Black clock time in ms (defaults to --wtime if omitted)")
    parser.add_argument("--winc", type=int, default=0, help="White increment in ms (default: 0)")
    parser.add_argument("--binc", type=int, default=0, help="Black increment in ms (default: 0)")
    parser.add_argument("--movestogo", type=int, default=None, help="Optional moves to next time control")

    parser.add_argument("--threads", type=int, default=1, help="UCI Threads (default: 1)")
    parser.add_argument("--hash", type=int, default=64, help="UCI Hash in MB (default: 64)")
    parser.add_argument("--timeout", type=float, default=60.0, help="Per-engine UCI timeout in seconds (default: 60)")
    parser.add_argument("--pv-limit", type=int, default=6, help="Max PV moves shown in terminal table (default: 6)")
    parser.add_argument("--rebuild", action="store_true", help="Force rebuild even if cached")
    parser.add_argument("--keep-src", action="store_true", help="Keep extracted git archive sources")
    parser.add_argument("--cache-dir", type=Path, default=DEFAULT_CACHE_DIR, help="Build & report cache directory")
    parser.add_argument("--json", type=Path, default=None, help="Write JSON results to path")
    parser.add_argument("--html", type=Path, default=None, help="Write HTML report to path")
    parser.add_argument("--list", action="store_true", help="List matching release tags and exit")

    args = parser.parse_args(argv)

    patterns = [p for p in args.versions.split(",") if p.strip()] if args.versions else None
    versions = discover_versions(
        REPO_ROOT,
        engine_filter=args.engine,
        version_patterns=patterns,
        include_current=args.include_current,
    )

    if args.list:
        for v in versions:
            print(f"{v.family:<6} {v.tag}")
        print(f"Total: {len(versions)} version(s)")
        return 0

    if not versions:
        print("No matching release tags found.", file=sys.stderr)
        return 1

    fen = args.fen.strip()
    has_clock = args.wtime is not None or args.btime is not None
    movetime = (
        args.movetime
        if (args.movetime is not None or args.nodes is not None or args.depth is not None or has_clock)
        else 1000
    )

    if has_clock:
        wt = args.wtime if args.wtime is not None else args.btime
        bt = args.btime if args.btime is not None else args.wtime
        go_desc = f"wtime={wt}ms, btime={bt}ms, winc={args.winc}ms, binc={args.binc}ms, Threads={args.threads}, Hash={args.hash}MB"
    elif args.nodes is not None:
        go_desc = f"nodes={args.nodes:,}, Threads={args.threads}, Hash={args.hash}MB"
    elif args.depth is not None:
        go_desc = f"depth={args.depth}, Threads={args.threads}, Hash={args.hash}MB"
    else:
        go_desc = f"movetime={movetime}ms, Threads={args.threads}, Hash={args.hash}MB"

    results: List[RunResult] = []
    total = len(versions)
    for idx, rv in enumerate(versions, 1):
        print(f"[{idx}/{total}] {rv.tag}: building...", end=" ", flush=True)
        cmd, bin_dir, build_s, err = build_version(
            REPO_ROOT, args.cache_dir, rv, rebuild=args.rebuild, keep_src=args.keep_src
        )
        if cmd is None:
            print(f"BUILD ERROR ({err})")
            results.append(RunResult(tag=rv.tag, family=rv.family, status="build_error", build_seconds=build_s, error=err))
            continue

        cache_note = "cached" if build_s == 0.0 else f"built in {build_s:.1f}s"
        print(f"{cache_note}; running...", end=" ", flush=True)
        res = run_uci_position(
            cmd=cmd,
            cwd=bin_dir,
            rv=rv,
            fen=fen,
            movetime_ms=movetime,
            nodes=args.nodes,
            depth=args.depth,
            wtime_ms=args.wtime,
            btime_ms=args.btime,
            winc_ms=args.winc,
            binc_ms=args.binc,
            movestogo=args.movestogo,
            threads=args.threads,
            hash_mb=args.hash,
            timeout_s=args.timeout,
            build_seconds=build_s,
        )
        if res.status == "ok":
            print(f"depth={res.depth} move={res.bestmove} eval={format_score(res.score_type, res.score_val)} nodes={format_int(res.nodes)}")
        else:
            print(f"RUN ERROR ({res.error})")
        results.append(res)

    print_results_table(results, fen, go_desc, pv_limit=args.pv_limit)

    if args.json:
        args.json.parent.mkdir(parents=True, exist_ok=True)
        args.json.write_text(
            json.dumps([dataclasses.asdict(r) for r in results], indent=2),
            encoding="utf-8",
        )
        print(f"JSON written to: {args.json}")

    html_out = args.html or (args.cache_dir / "reports" / "latest.html")
    write_html_report(results, fen, go_desc, html_out)
    print(f"HTML report written to: {html_out}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
