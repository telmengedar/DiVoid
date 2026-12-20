"""Shared byte primitives retain regular source identity and atomic private output."""

import hashlib
import os
import stat
import sys
import ntpath
from types import SimpleNamespace

import pytest

from divoid_mcp import contained_files as filesystem, paths
from divoid_mcp.errors import InvariantViolation
from .namespace_spellings import _NAMESPACE_SPELLINGS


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


@pytest.mark.parametrize("outer_first", [True, False])
def test_posix_walk_anchors_at_longest_containing_root_in_any_order(tmp_path, monkeypatch, outer_first):
    outer, inner = tmp_path / "outer", tmp_path / "outer/inner"
    inner.mkdir(parents=True)
    roots = [str(outer), str(inner)]
    paths.init({"DIVOID_MCP_FILE_ROOT": os.pathsep.join(roots if outer_first else roots[::-1])})
    opened = []
    real_open = os.open

    def recording_open(path, *arguments, **keywords):
        opened.append(path)
        return real_open(path, *arguments, **keywords)

    destination = str(inner / "sub/output.bin")
    with filesystem.prepare_destination(destination) as target:
        monkeypatch.setattr(os, "open", recording_open)
        with target.writer() as attempt:
            attempt.stream.write(b"anchored")
            attempt.commit()
    assert opened[0] == str(inner.resolve())
    assert (inner / "sub/output.bin").read_bytes() == b"anchored"


def test_posix_created_parents_are_private(root):
    destination = root / "a/b/output.bin"
    previous = os.umask(0o022)
    try:
        with filesystem.prepare_destination(str(destination)) as target:
            with target.writer() as attempt:
                attempt.stream.write(b"x")
                attempt.commit()
    finally:
        os.umask(previous)
    assert destination.read_bytes() == b"x"
    for created in (root / "a", root / "a/b"):
        assert stat.S_IMODE(created.stat().st_mode) == 0o700


@pytest.mark.parametrize("plant", ["before_mkdir", "after_mkdir"])
def test_posix_symlink_planted_after_mkdir_is_refused(root, monkeypatch, plant):
    outside = root / "outside"
    outside.mkdir()
    inside = root / "inside"
    inside.mkdir()
    planted = []
    real_mkdir = os.mkdir

    def mkdir_with_plant(name, mode=0o777, *, dir_fd=None):
        if name != "parent":
            return real_mkdir(name, mode, dir_fd=dir_fd)
        if plant == "before_mkdir":
            os.symlink(outside, name, target_is_directory=True, dir_fd=dir_fd)
            planted.append(name)
        try:
            real_mkdir(name, mode, dir_fd=dir_fd)
        finally:
            if plant == "after_mkdir":
                os.rmdir(name, dir_fd=dir_fd)
                os.symlink(outside, name, target_is_directory=True, dir_fd=dir_fd)
                planted.append(name)

    destination = inside / "parent/output.bin"
    with filesystem.prepare_destination(str(destination)) as target:
        monkeypatch.setattr(os, "mkdir", mkdir_with_plant)
        with pytest.raises(OSError):
            with target.writer():
                pytest.fail("planted symlink was followed")
    assert planted == ["parent"]
    assert (inside / "parent").is_symlink()
    assert list(outside.iterdir()) == []


class _FakeWindowsApi:
    def __init__(self):
        self.children = []
        self.created = []
        self.where = {}

    def drive_type(self, drive):
        return 3

    def private_descriptor(self):
        return 1, object()

    def create(self, drive, *arguments):
        self.created.append(drive)
        self.where[100] = drive
        return 100

    def metadata(self, handle, directory):
        return SimpleNamespace(Volume=7)

    def filesystem(self, handle):
        return "NTFS"

    def name(self, handle):
        return self.where[handle]

    def child(self, parent, name, directory, *arguments):
        self.children.append(name)
        handle = 100 + len(self.children)
        self.where[handle] = ntpath.join(self.where[parent], name)
        return handle

    def close(self, handle):
        pass

    def free(self, descriptor):
        pass


def _windows_dispatch(monkeypatch, caller, resolved):
    monkeypatch.setattr(paths, "_roots", (r"C:\Allowed",))
    monkeypatch.setattr(paths, "gate", lambda path: resolved if path == caller else path)
    platform = SimpleNamespace(**vars(os))
    platform.name = "nt"
    monkeypatch.setattr(filesystem, "os", platform)
    api = _FakeWindowsApi()
    monkeypatch.setattr(filesystem, "_WindowsApi", lambda: api)
    return api


def test_walk_uses_gate_resolved_components(monkeypatch):
    caller = r"C:\Allowed\link\..\sub\.\file.bin"
    api = _windows_dispatch(monkeypatch, caller, r"C:\Allowed\real\sub\file.bin")

    parent = filesystem.prepare_destination(caller)

    assert api.children == ["Allowed", "real", "sub"]
    assert parent.leaf == "file.bin"
    assert parent.destination == r"C:\Allowed\real\sub\file.bin"


@pytest.mark.parametrize("caller", [
    r"C:\Allowed\file.bin:stream", r"C:\Allowed\trailing.", "C:\\Allowed\\trailing ",
    r"C:\Allowed\CON", r"C:\Allowed\sub\NUL.txt", r"C:\Allowed\a\..\COM1",
])
def test_windows_lexical_refusals_hold_before_any_native_handle(monkeypatch, caller):
    api = _windows_dispatch(monkeypatch, caller, r"C:\Allowed\resolved.bin")

    with pytest.raises(ValueError):
        filesystem.prepare_destination(caller)

    assert api.created == []
    assert api.children == []


@pytest.mark.parametrize("candidate", _NAMESPACE_SPELLINGS)
def test_posix_entries_refuse_namespace_prefix_in_any_separator_spelling(root, candidate):
    with pytest.raises(InvariantViolation) as prepared:
        filesystem.prepare_destination(candidate)
    with pytest.raises(InvariantViolation) as opened:
        with filesystem.open_source(candidate):
            pytest.fail("namespace-prefixed source was opened")
    assert "namespace prefix" in prepared.value.message
    assert "namespace prefix" in opened.value.message


@pytest.mark.parametrize("candidate", _NAMESPACE_SPELLINGS)
def test_windows_walk_entry_refuses_namespace_prefix_before_any_native_handle(monkeypatch, candidate):
    monkeypatch.setattr(paths, "_roots", (r"C:\Allowed",))
    platform = SimpleNamespace(**vars(os))
    platform.name = "nt"
    monkeypatch.setattr(filesystem, "os", platform)
    api = _FakeWindowsApi()
    monkeypatch.setattr(filesystem, "_WindowsApi", lambda: api)
    monkeypatch.setitem(sys.modules, "msvcrt", SimpleNamespace())

    with pytest.raises(InvariantViolation) as refused:
        filesystem.prepare_destination(candidate)
    with pytest.raises(InvariantViolation):
        with filesystem.open_source(candidate):
            pytest.fail("namespace-prefixed source was opened")

    assert "namespace prefix" in refused.value.message
    assert api.created == []
    assert api.children == []
