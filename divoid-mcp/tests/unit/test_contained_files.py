"""Shared byte primitives retain regular source identity and atomic private output."""

import hashlib
import os
import stat
import ntpath
from types import SimpleNamespace

import pytest

from divoid_mcp import contained_files as filesystem, paths


@pytest.fixture
def root(tmp_path):
    paths.init({"DIVOID_MCP_FILE_ROOT": str(tmp_path)})
    return tmp_path


def test_source_rewinds_same_handle_and_fingerprint_detects_change(root):
    source = root / "source.bin"
    payload = b"\x00\xffsame source bytes" * 1000
    source.write_bytes(payload)
    with filesystem.open_source(str(source)) as (stream, _):
        before = filesystem.fingerprint(stream)
        descriptor = stream.fileno()
        assert hashlib.sha256(stream.read()).digest() == hashlib.sha256(payload).digest()
        stream.seek(0)
        assert stream.fileno() == descriptor
        assert stream.read() == payload
        assert filesystem.fingerprint(stream) == before
        with source.open("ab") as writer:
            writer.write(b"changed")
        assert filesystem.fingerprint(stream) != before
    assert stream.closed


def test_open_source_yields_resolved_path_for_symlinked_input(root):
    real = root / "real.bin"
    real.write_bytes(b"payload")
    link = root / "link.bin"
    link.symlink_to(real)
    with filesystem.open_source(str(link)) as (stream, walked):
        assert stream.read() == b"payload"
    assert link.is_symlink()
    assert walked == str(real)


@pytest.mark.parametrize("kind", ["directory", "fifo"])
def test_nonregular_source_refused_without_blocking(root, kind):
    source = root / "special"
    if kind == "directory":
        source.mkdir()
    else:
        os.mkfifo(source)
    with pytest.raises((OSError, ValueError)):
        with filesystem.open_source(str(source)):
            pytest.fail("nonregular source was opened")


def test_source_parent_swap_after_gate_never_reads_outside(root, monkeypatch):
    parent, outside = root / "parent", root / "outside"
    parent.mkdir()
    outside.mkdir()
    (outside / "source.bin").write_bytes(b"outside private sentinel")

    original_gate = paths.gate

    def gate_then_swap(path):
        gated = original_gate(path)
        parent.rmdir()
        parent.symlink_to(outside, target_is_directory=True)
        return gated

    monkeypatch.setattr(paths, "gate", gate_then_swap)
    with pytest.raises(OSError):
        with filesystem.open_source(str(parent / "source.bin")):
            pytest.fail("replaced parent was followed")


def test_posix_output_private_atomic_and_baseexception_cleanup(root):
    destination = root / "parent/output.bin"
    with filesystem.prepare_destination(str(destination)) as target:
        assert not destination.parent.exists()
        with target.writer() as attempt:
            attempt.stream.write(b"\x00\xffpublished")
            attempt.commit()
    assert destination.read_bytes() == b"\x00\xffpublished"
    assert stat.S_IMODE(destination.stat().st_mode) == 0o600
    with pytest.raises(KeyboardInterrupt):
        with filesystem.prepare_destination(str(destination)) as target:
            with target.writer() as attempt:
                attempt.stream.write(b"partial")
                raise KeyboardInterrupt()
    assert destination.read_bytes() == b"\x00\xffpublished"
    assert list(destination.parent.iterdir()) == [destination]


@pytest.mark.parametrize("roots,target", [
    ((r"C:\Allowed",), r"c:\ALLOWED"),
    ((r"C:\Allowed", r"C:\Other"), r"C:\Allowed"),
    ((r"C:\Allowed", r"C:\Allowed\Nested"), r"C:\Allowed\Nested"),
])
def test_windows_dispatch_refuses_any_configured_root_before_native_boundary(monkeypatch, roots, target):
    monkeypatch.setattr(paths, "_roots", roots)
    monkeypatch.setattr(paths, "gate", ntpath.normpath)
    platform = SimpleNamespace(**vars(os))
    platform.name = "nt"
    monkeypatch.setattr(filesystem, "os", platform)
    native_calls = []

    def native_boundary():
        native_calls.append(True)
        raise AssertionError("root file target must be refused before native handles")

    monkeypatch.setattr(filesystem, "_WindowsApi", native_boundary)
    with pytest.raises(ValueError):
        filesystem.prepare_destination(target)
    assert native_calls == []


def test_direct_posix_parent_refuses_root_before_opening_any_directory(root, monkeypatch):
    opened = []

    def observe_open(*arguments, **keywords):
        opened.append(True)
        raise AssertionError("root file geometry must be rejected before opening its parent")

    monkeypatch.setattr(filesystem.os, "open", observe_open)
    with pytest.raises(ValueError):
        filesystem._posix_parent(str(root), True)
    assert opened == []
