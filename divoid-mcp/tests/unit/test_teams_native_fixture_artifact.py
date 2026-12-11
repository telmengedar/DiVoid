"""Sparse native fixtures must load their pinned source instead of installed packages."""

import hashlib
import json
from pathlib import Path
import shutil
import subprocess
import sys

import pytest

_PACKAGE = Path(__file__).resolve().parents[2]
_FILES = (
    "tests/native/teams_windows_filesystem_fixture.py",
    "src/divoid_mcp/errors.py",
    "src/divoid_mcp/paths.py",
    "src/divoid_mcp/teams_filesystem.py",
)


def sparse_fixture(tmp_path, missing=None):
    artifact = tmp_path / "artifact/divoid-mcp"
    for relative in _FILES:
        if relative == missing:
            continue
        destination = artifact / relative
        destination.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(_PACKAGE / relative, destination)
    shadow = tmp_path / "installed/divoid_mcp"
    shadow.mkdir(parents=True)
    (shadow / "__init__.py").write_text('__version__ = "0.23.0"\n', encoding="utf-8")
    for module in ("errors", "paths", "teams_filesystem"):
        (shadow / (module + ".py")).write_text(
            'raise AssertionError("installed source must never be used")\n', encoding="utf-8")
    bootstrap = (
        "import runpy,sys;sys.path.insert(0,sys.argv.pop(1));"
        "import divoid_mcp;assert divoid_mcp.__version__=='0.23.0';"
        "sys.argv=sys.argv[1:];runpy.run_path(sys.argv[0],run_name='__main__')"
    )
    command = [sys.executable, "-I", "-c", bootstrap, str(shadow.parent),
               str(artifact / _FILES[0]), "--check-artifact"]
    return artifact, subprocess.run(command, capture_output=True, text=True, timeout=5)


def test_sparse_fixture_uses_only_complete_pinned_sources(tmp_path):
    artifact, result = sparse_fixture(tmp_path)
    assert result.returncode == 0, result.stderr
    rows = [json.loads(line) for line in result.stdout.splitlines()]
    assert rows[-1] == {"result": "PASS", "artifact_only": True, "native_cases_executed": 0}
    assert rows[0]["artifact_sha256"] == {
        relative: hashlib.sha256((artifact / relative).read_bytes()).hexdigest()
        for relative in _FILES
    }
    assert not (artifact / "src/divoid_mcp/__init__.py").exists()
    assert not (tmp_path / "scratch").exists()


@pytest.mark.parametrize("missing", _FILES[1:])
def test_sparse_fixture_refuses_missing_pinned_source_without_installed_fallback(tmp_path, missing):
    _, result = sparse_fixture(tmp_path, missing)
    assert result.returncode == 2
    assert json.loads(result.stdout) == {
        "result": "UNVERIFIED", "reason": "pinned_artifact_incomplete",
        "missing": missing,
    }
    assert not result.stderr
