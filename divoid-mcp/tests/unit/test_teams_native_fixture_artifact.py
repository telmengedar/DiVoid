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
    "src/divoid_mcp/contained_files.py",
    "src/divoid_mcp/config.py",
    "src/divoid_mcp/inbox_event_error.py",
    "src/divoid_mcp/inbox_sse.py",
    "src/divoid_mcp/http_client.py",
    "src/divoid_mcp/tools/_content.py",
    "src/divoid_mcp/tools/download_content.py",
    "src/divoid_mcp/tools/teams_download_attachment.py",
    "src/divoid_mcp/tools/teams_stage_file.py",
    "src/divoid_mcp/tools/teams_send.py",
    "src/divoid_mcp/tools/message_reply.py",
    "tests/native/teams_windows_stage_fixture.py",
)


def sparse_fixture(tmp_path, missing=None, portable=False, staging=False):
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
    for module in ("errors", "paths", "contained_files"):
        (shadow / (module + ".py")).write_text(
            'raise AssertionError("installed source must never be used")\n', encoding="utf-8")
    shadow_tools = shadow / "tools"
    shadow_tools.mkdir()
    (shadow_tools / "__init__.py").write_text("", encoding="utf-8")
    for module in ("_content", "download_content", "teams_download_attachment", "teams_stage_file",
                   "teams_send", "message_reply"):
        (shadow_tools / (module + ".py")).write_text(
            'raise AssertionError("installed tools must never be used")\n', encoding="utf-8")
    bootstrap = (
        "import runpy,sys;sys.path.insert(0,sys.argv.pop(1));"
        "import divoid_mcp;assert divoid_mcp.__version__=='0.23.0';"
        "sys.argv=sys.argv[1:];runpy.run_path(sys.argv[0],run_name='__main__')"
    )
    command = [sys.executable, "-I", "-c", bootstrap, str(shadow.parent),
               str(artifact / _FILES[0])]
    if staging:
        command.extend(["--portable-tools-check", "--scratch", str(tmp_path / "scratch")])
    elif portable:
        command.extend(["--portable-download-check", "--scratch", str(tmp_path / "scratch")])
    else:
        command.append("--check-artifact")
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


def test_sparse_fixture_registered_download_uses_real_dependencies_and_pinned_sources(tmp_path):
    _, result = sparse_fixture(tmp_path, portable=True)
    assert result.returncode == 0, result.stderr
    rows = [json.loads(line) for line in result.stdout.splitlines()]
    assert rows[-1] == {"executed": 3, "failures": 0, "errors": 0, "skips": 0,
                        "scope": "portable-download"}
    assert not (tmp_path / "scratch").exists()


def test_sparse_fixture_registered_stage_and_download_use_only_pinned_sources(tmp_path):
    _, result = sparse_fixture(tmp_path, staging=True)
    assert result.returncode == 0, result.stderr
    rows = [json.loads(line) for line in result.stdout.splitlines()]
    assert rows[-1] == {"executed": 8, "failures": 0, "errors": 0, "skips": 0,
                        "scope": "portable-tools"}
    assert not result.stderr
    outcomes = {row["case"]: row["result"] for row in rows if "case" in row}
    assert outcomes["test_windows_stage_same_handle_hash_rewind"] == "PASS"
    assert outcomes["test_windows_stage_reply_preserves_saved_uuid"] == "PASS"
    assert outcomes["test_windows_download_success_and_existing_replace"] == "PASS"
    assert not (tmp_path / "scratch").exists()


def test_combined_native_plan_lists_primitive_download_generic_and_stage_cases(tmp_path):
    import unittest
    fixture = runpy.run_path(str(_PACKAGE / _FILES[0]))
    loaded = fixture["load_pinned_sources"]()
    stage_cases = loaded["native_stage_fixture"].install_stage_cases(loaded, tmp_path)
    loader = unittest.defaultTestLoader
    assert loader.loadTestsFromTestCase(fixture["PrimitiveCases"]).countTestCases() == 7
    assert loader.loadTestsFromTestCase(fixture["DownloadCases"]).countTestCases() == 16
    assert loader.loadTestsFromTestCase(fixture["GenericDownloadCases"]).countTestCases() == 2
    assert loader.loadTestsFromTestCase(stage_cases).countTestCases() == 6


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
    from divoid_mcp import contained_files

    fixture = runpy.run_path(str(_PACKAGE / _FILES[0]))
    monkeypatch.setattr(ctypes, "get_last_error", lambda: 87, raising=False)

    def native_call():
        contained_files._WindowsApi.check(0, "SetFileInformationByHandle.FileRenameInfo")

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


def test_native_rename_uses_source_relative_basename_and_native_class():
    from divoid_mcp import contained_files as fs

    api = fs._WindowsApi.__new__(fs._WindowsApi)
    observed = {}
    encoded = "file-\u00dc.bin".encode("utf-16-le")

    def native_set(handle, status, buffer, length, information_class):
        info = ctypes.cast(buffer, ctypes.POINTER(fs._RenameInformation)).contents
        observed.update(handle=handle, information_class=information_class,
                        replace=info.ReplaceIfExists, root=info.RootDirectory,
                        length=info.FileNameLength,
                        name=ctypes.string_at(ctypes.addressof(buffer) + fs._RenameInformation.FileName.offset,
                                             info.FileNameLength), buffer_bytes=length)
        return 0

    api.nt_set = native_set
    api.rename(123, "file-\u00dc.bin")
    assert observed == {"handle": 123, "information_class": 10, "replace": 1,
                        "root": None, "length": len(encoded), "name": encoded,
                        "buffer_bytes": ctypes.sizeof(fs._RenameInformation) + len(encoded) + 2}
    with pytest.raises(ValueError):
        api.rename(123, "../escape.bin")


def test_native_rename_failure_preserves_ntstatus_without_last_error(monkeypatch):
    from divoid_mcp import contained_files as fs

    api = fs._WindowsApi.__new__(fs._WindowsApi)
    api.nt_set = lambda *arguments: -1073741811
    api.nt_error = lambda status: 87
    monkeypatch.setattr(ctypes, "get_last_error", lambda: pytest.fail("NTSTATUS must not use GetLastError"),
                        raising=False)
    with pytest.raises(OSError) as error:
        api.rename(123, "file.bin")
    assert error.value.errno == 87
    assert error.value.operation == "NtSetInformationFile.FileRenameInformation"
    assert error.value.ntstatus == 0xC000000D


@pytest.mark.parametrize("completion", [0, 0xC000000D])
def test_native_rename_pending_keeps_buffer_and_waits_for_final_status(completion):
    from divoid_mcp import contained_files as fs

    api = fs._WindowsApi.__new__(fs._WindowsApi)
    pending = {}

    def native_set(handle, status, buffer, length, information_class):
        pending.update(status=status, buffer=buffer, handle=handle)
        return 0x103

    def wait(handle, timeout):
        assert handle == pending["handle"] == 123
        assert timeout == 0xFFFFFFFF
        info = ctypes.cast(pending["buffer"], ctypes.POINTER(fs._RenameInformation)).contents
        assert info.FileNameLength == len("file.bin".encode("utf-16-le"))
        ctypes.cast(pending["status"], ctypes.POINTER(fs._IoStatusBlock)).contents.Status = completion
        return 0

    api.nt_set, api.wait, api.nt_error = native_set, wait, lambda status: 87
    if completion:
        with pytest.raises(OSError) as error:
            api.rename(123, "file.bin")
        assert error.value.ntstatus == completion
    else:
        api.rename(123, "file.bin")


@pytest.mark.parametrize("blocked", [False, True])
def test_native_writer_probe_uses_nonmutating_write_open_and_closes_success(blocked):
    fixture = runpy.run_path(str(_PACKAGE / _FILES[0]))
    setup = (
        "import ctypes as c,types\n"
        "def create(path,access,sharing,security,disposition,flags,template):\n"
        " assert (access,sharing,disposition,flags)==(0x40000000,7,3,0)\n"
        f" return c.c_void_p(-1).value if {blocked!r} else 123\n"
        "def close(handle):\n assert handle==123;return 1\n"
        "c.WinDLL=lambda *args,**kwargs:types.SimpleNamespace(CreateFileW=create,CloseHandle=close)\n"
        "c.get_last_error=lambda:32\n"
    )
    result = subprocess.run([sys.executable, "-I", "-c", setup + fixture["_WRITER_PROBE"], "unused"],
                            capture_output=True, text=True, timeout=5)
    assert result.returncode == 0, result.stderr
    assert json.loads(result.stdout) == (
        {"succeeded": False, "winerror": 32} if blocked
        else {"succeeded": True, "winerror": None, "closed": True}
    )
