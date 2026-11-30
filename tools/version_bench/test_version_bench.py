"""Unit tests for tools/version_bench/version_bench.py."""

import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import version_bench as vb


def test_parse_release_tag_and_sort():
    a1 = vb.parse_release_tag("v1.0.9")
    a2 = vb.parse_release_tag("v1.0.10")
    z1 = vb.parse_release_tag("zanak-v0.0.1")
    assert a1 is not None and a2 is not None and z1 is not None
    assert a1.family == "anak"
    assert z1.family == "zanak"
    assert a1.sort_key < a2.sort_key < z1.sort_key
    assert vb.parse_release_tag("not-a-release") is None


def test_parse_uci_info_line_cp_and_mate():
    cp_line = (
        "info depth 14 seldepth 21 multipv 1 score cp 42 "
        "nodes 123456 nps 987654 time 125 pv e2e4 e7e5 g1f3"
    )
    info = vb.parse_uci_info_line(cp_line)
    assert info is not None
    assert info.depth == 14
    assert info.seldepth == 21
    assert info.multipv == 1
    assert info.score_type == "cp"
    assert info.score_val == 42
    assert info.nodes == 123456
    assert info.nps == 987654
    assert info.time_ms == 125
    assert info.pv == ["e2e4", "e7e5", "g1f3"]
    assert vb.format_score(info.score_type, info.score_val) == "+0.42"

    mate_line = "info depth 10 score mate -3 nodes 5000 pv d1h5 g7g6"
    minfo = vb.parse_uci_info_line(mate_line)
    assert minfo is not None
    assert vb.format_score(minfo.score_type, minfo.score_val) == "#-3"


def test_parse_uci_info_ignores_currmove():
    assert vb.parse_uci_info_line("info depth 10 currmove e2e4 currmovenumber 1") is None


def test_build_go_command_modes():
    assert vb.build_go_command(movetime_ms=500) == "go movetime 500"
    assert vb.build_go_command(nodes=100000) == "go nodes 100000"
    assert vb.build_go_command(depth=12) == "go depth 12"
    assert (
        vb.build_go_command(wtime_ms=60000, btime_ms=60000, winc_ms=600, binc_ms=600)
        == "go wtime 60000 btime 60000 winc 600 binc 600"
    )
