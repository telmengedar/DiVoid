"""
Unit tests for tools/_content.py: the shared exclusivity guard and body
resolution used by divoid_set_content and the four composite create tools.
"""

from __future__ import annotations

import os
import signal
import stat
from types import SimpleNamespace
from typing import Any

import pytest

from divoid_mcp import contained_files, paths
from divoid_mcp.errors import InvariantViolation
from divoid_mcp.tools._content import guard_exclusive, resolve_body
from .namespace_spellings import _NAMESPACE_SPELLINGS


@pytest.fixture(autouse=True)
def _configure_root(tmp_path: Any) -> None:
    """Configures tmp_path as the sole filesystem root for each test."""
    paths.init(env={"DIVOID_MCP_FILE_ROOT": str(tmp_path)})


def _error_code(envelope: dict[str, Any]) -> str:
    text = envelope["content"][0]["text"]
    return text.split(":", 1)[0]


def test_guard_exclusive_raises_on_both_given() -> None:
    with pytest.raises(InvariantViolation) as excinfo:
        guard_exclusive("inline", "/some/path")
    assert excinfo.value.code == "content_path_conflict"


def test_guard_exclusive_silent_on_content_only() -> None:
    guard_exclusive("inline", None)


def test_guard_exclusive_silent_on_path_only() -> None:
    guard_exclusive(None, "/some/path")


def test_guard_exclusive_silent_on_neither() -> None:
    guard_exclusive(None, None)


def test_resolve_body_content_given_encodes_utf8() -> None:
    content_bytes, err = resolve_body("hello über", None, "test-label")
    assert err is None
    assert content_bytes == "hello über".encode("utf-8")


def test_resolve_body_both_absent_yields_no_body_not_a_refusal() -> None:
    content_bytes, err = resolve_body(None, None, "test-label")
    assert content_bytes is None
    assert err is None


def test_resolve_body_empty_path_string_refused() -> None:
    content_bytes, err = resolve_body(None, "", "test-label")
    assert content_bytes is None
    assert err is not None
    assert err["isError"] is True
    assert _error_code(err) == "path_empty"


def test_resolve_body_missing_file_refused(tmp_path: Any) -> None:
    target = tmp_path / "does_not_exist.md"
    content_bytes, err = resolve_body(None, str(target), "test-label")
    assert content_bytes is None
    assert _error_code(err) == "file_not_found"


def test_resolve_body_directory_path_refused(tmp_path: Any) -> None:
    target = tmp_path / "a_directory"
    target.mkdir()
    content_bytes, err = resolve_body(None, str(target), "test-label")
    assert content_bytes is None
    assert _error_code(err) == "file_read_failed"


def test_resolve_body_zero_byte_file_refused(tmp_path: Any) -> None:
    target = tmp_path / "empty.md"
    target.write_bytes(b"")
    content_bytes, err = resolve_body(None, str(target), "test-label")
    assert content_bytes is None
    assert _error_code(err) == "file_empty"


def test_resolve_body_whitespace_only_file_uploaded_as_is(tmp_path: Any) -> None:
    """A whitespace-only FILE is uploaded verbatim, unlike whitespace-only
    inline content (which each tool's own required-check refuses before
    resolve_body is ever reached)."""
    target = tmp_path / "whitespace.md"
    target.write_bytes(b"   \n  ")
    content_bytes, err = resolve_body(None, str(target), "test-label")
    assert err is None
    assert content_bytes == b"   \n  "


def test_resolve_body_out_of_root_path_refused(tmp_path: Any) -> None:
    root_dir = tmp_path / "workspace"
    evil_dir = tmp_path / "workspace-evil"
    root_dir.mkdir()
    evil_dir.mkdir()
    paths.init(env={"DIVOID_MCP_FILE_ROOT": str(root_dir)})

    secret = evil_dir / "secret.txt"
    secret.write_bytes(b"should never leave this directory")

    content_bytes, err = resolve_body(None, str(secret), "test-label")
    assert content_bytes is None
    assert _error_code(err) == "path_outside_root"


def test_resolve_body_sensitive_in_root_path_refused(tmp_path: Any) -> None:
    root_dir = tmp_path / "workspace"
    git_dir = root_dir / ".git"
    git_dir.mkdir(parents=True)
    target = git_dir / "config"
    target.write_bytes(b"[remote]token=shhh")
    paths.init(env={"DIVOID_MCP_FILE_ROOT": str(root_dir)})

    content_bytes, err = resolve_body(None, str(target), "test-label")
    assert content_bytes is None
    assert _error_code(err) == "path_denied_sensitive"


def test_resolve_body_reads_relative_path_against_working_directory(
    tmp_path: Any, monkeypatch: Any
) -> None:
    root_dir = tmp_path / "workspace"
    root_dir.mkdir()
    paths.init(env={"DIVOID_MCP_FILE_ROOT": str(root_dir)})
    (root_dir / "doc.md").write_bytes(b"# hi\n")
    monkeypatch.chdir(root_dir)

    content_bytes, err = resolve_body(None, "doc.md", "test-label")

    assert err is None
    assert content_bytes == b"# hi\n"


def test_resolve_body_never_opens_a_sensitive_file(tmp_path: Any, monkeypatch: Any) -> None:
    root_dir = tmp_path / "workspace"
    git_dir = root_dir / ".git"
    git_dir.mkdir(parents=True)
    target = git_dir / "config"
    target.write_bytes(b"[remote]token=shhh")
    paths.init(env={"DIVOID_MCP_FILE_ROOT": str(root_dir)})

    opened: list[Any] = []
    real_open = os.open

    def spy_open(file, *args, **kwargs):
        opened.append(file)
        return real_open(file, *args, **kwargs)

    monkeypatch.setattr(os, "open", spy_open)

    content_bytes, err = resolve_body(None, str(target), "test-label")

    assert content_bytes is None
    assert _error_code(err) == "path_denied_sensitive"
    assert "config" not in opened


def test_resolve_body_symlink_swap_after_gate_never_reads_outside(
    tmp_path: Any, monkeypatch: Any
) -> None:
    root_dir = tmp_path / "workspace"
    root_dir.mkdir()
    outside = tmp_path / "outside.md"
    outside.write_bytes(b"outside private sentinel")
    paths.init(env={"DIVOID_MCP_FILE_ROOT": str(root_dir)})
    leaf = root_dir / "doc.md"
    leaf.write_bytes(b"inside")
    original_gate = paths.gate

    def gate_then_swap(path: str) -> str:
        gated = original_gate(path)
        leaf.unlink()
        leaf.symlink_to(outside)
        return gated

    monkeypatch.setattr(paths, "gate", gate_then_swap)

    content_bytes, err = resolve_body(None, str(leaf), "test-label")

    assert leaf.is_symlink()
    assert content_bytes is None
    assert _error_code(err) == "file_read_failed"


def test_resolve_body_parent_swap_after_gate_never_reads_outside(
    tmp_path: Any, monkeypatch: Any
) -> None:
    root_dir = tmp_path / "workspace"
    parent = root_dir / "parent"
    parent.mkdir(parents=True)
    outside = tmp_path / "outside"
    outside.mkdir()
    (outside / "doc.md").write_bytes(b"outside private sentinel")
    (parent / "doc.md").write_bytes(b"inside")
    paths.init(env={"DIVOID_MCP_FILE_ROOT": str(root_dir)})
    original_gate = paths.gate

    def gate_then_swap(path: str) -> str:
        gated = original_gate(path)
        (parent / "doc.md").unlink()
        parent.rmdir()
        parent.symlink_to(outside, target_is_directory=True)
        return gated

    monkeypatch.setattr(paths, "gate", gate_then_swap)

    content_bytes, err = resolve_body(None, str(parent / "doc.md"), "test-label")

    assert parent.is_symlink()
    assert content_bytes is None
    assert _error_code(err) == "file_read_failed"


def test_resolve_body_fifo_refused_without_blocking(tmp_path: Any) -> None:
    fifo = tmp_path / "pipe"
    os.mkfifo(fifo)

    def fail_blocked(signum: int, frame: Any) -> None:
        pytest.fail("reading a FIFO blocked")

    previous = signal.signal(signal.SIGALRM, fail_blocked)
    signal.setitimer(signal.ITIMER_REAL, 5)
    try:
        content_bytes, err = resolve_body(None, str(fifo), "test-label")
    finally:
        signal.setitimer(signal.ITIMER_REAL, 0)
        signal.signal(signal.SIGALRM, previous)

    assert stat.S_ISFIFO(fifo.lstat().st_mode)
    assert content_bytes is None
    assert _error_code(err) == "file_read_failed"


@pytest.mark.parametrize("missing", ["O_NOFOLLOW", "O_DIRECTORY", "O_NONBLOCK", "supports_dir_fd"])
def test_resolve_body_unsupported_platform_refused_with_generic_code(
    tmp_path: Any, monkeypatch: Any, missing: str
) -> None:
    target = tmp_path / "doc.md"
    target.write_bytes(b"content")
    platform = SimpleNamespace(**vars(os))
    delattr(platform, missing)
    monkeypatch.setattr(contained_files, "os", platform)

    content_bytes, err = resolve_body(None, str(target), "test-label")

    assert content_bytes is None
    assert _error_code(err) == "file_platform_unsupported"


def test_resolve_body_no_usable_root_returns_file_root_unusable(tmp_path: Any) -> None:
    paths._roots = ()
    target = tmp_path / "would_be_fine.md"
    target.write_bytes(b"content")

    content_bytes, err = resolve_body(None, str(target), "test-label")
    assert content_bytes is None
    assert _error_code(err) == "file_root_unusable"


def test_resolve_body_content_takes_priority_when_both_given() -> None:
    """resolve_body itself does not enforce exclusivity (that is guard_exclusive's
    job); documents the actual precedence if called with both anyway."""
    content_bytes, err = resolve_body("inline body", "/some/path/never/read", "test-label")
    assert err is None
    assert content_bytes == b"inline body"


@pytest.mark.parametrize("candidate", _NAMESPACE_SPELLINGS)
def test_resolve_body_refuses_namespace_prefix_in_any_separator_spelling(tmp_path: Any, candidate: str) -> None:
    paths.init(env={"DIVOID_MCP_FILE_ROOT": str(tmp_path)})

    content_bytes, err = resolve_body(None, candidate, "test-label")

    assert content_bytes is None
    assert _error_code(err) == "path_outside_root"
    assert "namespace prefix" in err["content"][0]["text"]
