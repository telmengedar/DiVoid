"""Sparse native fixtures must load their pinned source instead of installed packages."""

import hashlib
import ast
import ctypes
import json
from pathlib import Path
import shutil
import runpy
import subprocess
import sys
from types import SimpleNamespace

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


def test_native_error_report_exposes_only_numeric_error_api_and_calling_frames(monkeypatch, capsys):
    from divoid_mcp import teams_filesystem

    fixture = runpy.run_path(str(_PACKAGE / _FILES[0]))
    monkeypatch.setattr(ctypes, "get_last_error", lambda: 87, raising=False)

    def native_call():
        teams_filesystem._WindowsApi.check(0, "SetFileInformationByHandle.FileRenameInfo")

    try:
        native_call()
    except OSError:
        fixture["SafeResult"].report(SimpleNamespace(_testMethodName="synthetic"),
                                     "ERROR", sys.exc_info())
    else:
        pytest.fail("native error was not raised")
    output = capsys.readouterr().out
    result = json.loads(output)
    assert result["errno"] == 87
    assert result["operation"] == "SetFileInformationByHandle.FileRenameInfo"
    assert [frame["function"] for frame in result["frames"]][-2:] == ["native_call", "check"]
    assert all(set(frame) == {"function", "line"} for frame in result["frames"])
    assert str(_PACKAGE) not in output
    assert "Windows filesystem operation failed" not in output


def test_native_lock_probe_emits_per_operation_error_codes_without_exception_text():
    tree = ast.parse((_PACKAGE / _FILES[0]).read_text(encoding="utf-8"))
    method = next(node for node in ast.walk(tree) if isinstance(node, ast.FunctionDef)
                  and node.name == "test_ancestor_and_source_write_delete_locks")
    probe = next(ast.literal_eval(node.value) for node in method.body
                 if isinstance(node, ast.Assign) and node.targets[0].id == "probe")
    setup = (
        "import os,builtins\n"
        "def denied(*args):\n"
        " error=OSError(13,'private path and contents must not print');error.winerror=32;raise error\n"
        "os.rename=denied;os.unlink=denied;builtins.open=denied\n"
    )
    result = subprocess.run([sys.executable, "-I", "-c", setup + probe, "unused", "unused"],
                            capture_output=True, text=True, timeout=5)
    assert result.returncode == 0, result.stderr
    assert json.loads(result.stdout) == {
        name: {"blocked": True, "succeeded": False, "errno": 13, "winerror": 32}
        for name in ("rename", "write", "delete")
    }
    assert "private" not in result.stdout
