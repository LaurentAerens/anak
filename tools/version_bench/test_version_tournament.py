"""Unit tests for tools/version_bench/version_tournament.py."""

import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import version_bench as vb
import version_tournament as vt


def _make_engine(tag: str, family: str = "anak", tmp_path: Path = Path("C:/tmp")) -> vt.BuiltEngine:
    exe = "zanak.exe" if family == "zanak" else "anak.exe"
    return vt.BuiltEngine(
        version=vb.ReleaseVersion(tag=tag, family=family, semver=(1, 0, 0)),
        cmd=[str(tmp_path / tag / exe)],
        bin_dir=tmp_path / tag,
    )


def test_build_fastchess_command_no_openings_and_roundrobin():
    engines = [_make_engine("v1.0.0"), _make_engine("zanak-v1.0.0", family="zanak")]
    cmd = vt.build_fastchess_command(
        Path("tools/fastchess/bin/fastchess.exe"),
        engines,
        pgn_path=Path("out/t.pgn"),
        tc="1+0.01",
        rounds=2,
        concurrency=4,
    )
    assert "-tournament" in cmd and cmd[cmd.index("-tournament") + 1] == "roundrobin"
    assert "-rounds" in cmd and cmd[cmd.index("-rounds") + 1] == "2"
    assert "-games" in cmd and cmd[cmd.index("-games") + 1] == "1"
    assert "-startup-ms" in cmd and cmd[cmd.index("-startup-ms") + 1] == "30000"
    assert "-openings" not in cmd
    assert "tc=1+0.01" in cmd
    assert "timemargin=500" in cmd
    assert "name=v1.0.0" in cmd
    assert "name=zanak-v1.0.0" in cmd


def test_preflight_engine_missing_binary(tmp_path: Path):
    ok, err = vt.preflight_engine([str(tmp_path / "does_not_exist.exe")], tmp_path, timeout_s=2.0)
    assert not ok
    assert "Failed to launch" in err


def test_discover_pre_release_commits_before_v001():
    commits = vb.discover_pre_release_commits(vt.REPO_ROOT, first_tag="v0.0.1")
    assert len(commits) == 7
    assert commits[0].tag == "pre-01-72332d3"


def test_parse_pgn_results_and_merge_ratings(tmp_path: Path):
    pgn = tmp_path / "t.pgn"
    pgn.write_text(
        '[Event "t"]\n[White "v1.0.0"]\n[Black "zanak-v1.0.0"]\n[Result "1-0"]\n\n1. e4 e5 1-0\n\n'
        '[Event "t"]\n[White "zanak-v1.0.0"]\n[Black "v1.0.0"]\n[Result "1/2-1/2"]\n\n1. d4 d5 1/2-1/2\n',
        encoding="utf-8",
    )
    engines = [_make_engine("v1.0.0"), _make_engine("zanak-v1.0.0", family="zanak")]
    standings, h2h = vt.parse_pgn_results(pgn, engines)

    assert len(standings) == 2
    assert standings[0].tag == "v1.0.0"
    assert standings[0].points == 1.5
    assert standings[0].wins == 1 and standings[0].draws == 1 and standings[0].losses == 0
    assert standings[1].tag == "zanak-v1.0.0"
    assert standings[1].points == 0.5
    assert h2h["v1.0.0"]["zanak-v1.0.0"] == (1.5, 2)

    fc_out = (
        "--------------------------------------------------\n"
        "Rank Name                             Elo        +/-       nElo        +/-      Games      Score       Draw\n"
        "   1 v1.0.0                        120.50      50.00     140.00      60.00          2      75.0%      50.0%\n"
        "   2 zanak-v1.0.0                 -120.50      50.00    -140.00      60.00          2      25.0%      50.0%\n"
        "--------------------------------------------------\n"
    )
    fc_ratings = vt.parse_fastchess_standings(fc_out)
    vt.merge_fastchess_ratings(standings, fc_ratings)
    assert standings[0].elo == 120.50
    assert standings[1].nelo == -140.00


def test_merge_fastchess_ratings_keeps_undefeated_first(tmp_path: Path):
    pgn = tmp_path / "t2.pgn"
    pgn.write_text(
        '[Event "t"]\n[White "v1.2.2"]\n[Black "zanak-v1.2.0"]\n[Result "1-0"]\n\n1. e4 e5 1-0\n',
        encoding="utf-8",
    )
    engines = [_make_engine("v1.2.2"), _make_engine("zanak-v1.2.0", family="zanak")]
    standings, _ = vt.parse_pgn_results(pgn, engines)
    # Fastchess prints "inf" for 100% score, which yields no finite Elo entry.
    vt.merge_fastchess_ratings(standings, {"zanak-v1.2.0": (-190.0, None, -200.0, None)})
    assert standings[0].tag == "v1.2.2"
    assert standings[0].rank == 1
