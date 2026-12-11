"""Shared byte primitives retain regular source identity and atomic private output."""

import hashlib
import os
import stat

import pytest

from divoid_mcp import paths, teams_filesystem as filesystem


@pytest.fixture
def root(tmp_path):
    paths.init({"DIVOID_MCP_FILE_ROOT": str(tmp_path)})
    return tmp_path


def test_source_rewinds_same_handle_and_fingerprint_detects_change(root):
    source = root / "source.bin"
    payload = b"\x00\xffsame source bytes" * 1000
    source.write_bytes(payload)
    with filesystem.open_source(str(source), paths.roots(), paths.gate) as stream:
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


@pytest.mark.parametrize("kind", ["directory", "fifo"])
def test_nonregular_source_refused_without_blocking(root, kind):
    source = root / "special"
    if kind == "directory":
        source.mkdir()
    else:
        os.mkfifo(source)
    with pytest.raises((OSError, ValueError)):
        with filesystem.open_source(str(source), paths.roots(), paths.gate):
            pytest.fail("nonregular source was opened")


def test_source_parent_swap_after_gate_never_reads_outside(root):
    parent, outside = root / "parent", root / "outside"
    parent.mkdir()
    outside.mkdir()
    (outside / "source.bin").write_bytes(b"outside private sentinel")

    def gate_then_swap(path):
        gated = paths.gate(path)
        parent.rmdir()
        parent.symlink_to(outside, target_is_directory=True)
        return gated

    with pytest.raises(OSError):
        with filesystem.open_source(str(parent / "source.bin"), paths.roots(), gate_then_swap):
            pytest.fail("replaced parent was followed")


def test_posix_output_private_atomic_and_baseexception_cleanup(root):
    destination = root / "parent/output.bin"
    with filesystem.prepare_destination(str(destination), paths.roots(), paths.gate) as target:
        assert not destination.parent.exists()
        with target.writer() as attempt:
            attempt.stream.write(b"\x00\xffpublished")
            attempt.commit()
    assert destination.read_bytes() == b"\x00\xffpublished"
    assert stat.S_IMODE(destination.stat().st_mode) == 0o600
    with pytest.raises(KeyboardInterrupt):
        with filesystem.prepare_destination(str(destination), paths.roots(), paths.gate) as target:
            with target.writer() as attempt:
                attempt.stream.write(b"partial")
                raise KeyboardInterrupt()
    assert destination.read_bytes() == b"\x00\xffpublished"
    assert list(destination.parent.iterdir()) == [destination]
