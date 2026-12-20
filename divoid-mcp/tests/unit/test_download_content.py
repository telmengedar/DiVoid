"""
Unit tests for divoid_download_content: binary round-trip + error paths.

These tests mock the HTTP transport layer (via respx) and the filesystem.
They assert:
  1. A successful GET with non-UTF-8 binary bytes writes the bytes byte-identical
     to the target path, and the return dict has the correct bytes_written /
     content_type / success shape.
  2. A 404 response produces isError=True and no file is written.
  3. Structural guards (node_id < 1, empty path) fire before any HTTP call.

No network calls and no DiVoid credentials are required.

Architecture reference: DiVoid task #6597.
"""

from __future__ import annotations

import os
from types import SimpleNamespace
from typing import Any

import httpx
import pytest
import respx
from mcp.server.fastmcp import FastMCP

from divoid_mcp import contained_files, http_client, paths
from divoid_mcp.config import DivoidConfig
from divoid_mcp.tools.download_content import _execute as _execute_download_content
from divoid_mcp.tools.download_content import register as register_download_content
from .namespace_spellings import _NAMESPACE_SPELLINGS

# ---------------------------------------------------------------------------
# Constants
# ---------------------------------------------------------------------------

_DUMMY_BASE = "http://divoid.test"
_DUMMY_KEY = "dummy-key-for-unit-tests"

_NODE_ID = 99

_CONTENT_URL = f"{_DUMMY_BASE}/nodes/{_NODE_ID}/content"

# Non-UTF-8 binary sequence: PNG magic bytes + a high byte that is invalid UTF-8.
# This is the payload used to prove no encoding/decoding occurs in the round-trip.
_BINARY_PAYLOAD = b"\x89PNG\r\n\x1a\n\xff\xd8\xff\xe0\x00\x10"


# ---------------------------------------------------------------------------
# Fixtures
# ---------------------------------------------------------------------------


@pytest.fixture(scope="module")
def server() -> FastMCP:
    """
    Module-scoped FastMCP server with only divoid_download_content registered.

    Dummy config — no real credentials, no network. http_client initialised
    with the dummy base URL so respx can intercept all outbound requests.
    """
    config = DivoidConfig(base_url=_DUMMY_BASE, api_key=_DUMMY_KEY, source="env")
    http_client.init(_DUMMY_BASE, _DUMMY_KEY)

    mcp_server = FastMCP("divoid-mcp-download-content-test")
    mcp_server.config = config  # type: ignore[attr-defined]
    register_download_content(mcp_server)

    return mcp_server


@pytest.fixture(autouse=True)
def _configure_root(tmp_path: Any) -> None:
    """Configures tmp_path as the sole filesystem root for each test."""
    paths.init(env={"DIVOID_MCP_FILE_ROOT": str(tmp_path)})


async def _call(server: FastMCP, args: dict[str, Any]) -> dict[str, Any]:
    result = await server._tool_manager.call_tool("divoid_download_content", args)
    assert isinstance(result, dict), f"Expected dict, got {type(result)}"
    return result


# ---------------------------------------------------------------------------
# Happy path: binary round-trip
# ---------------------------------------------------------------------------


@pytest.mark.asyncio
async def test_binary_bytes_written_byte_identical(server: FastMCP, tmp_path: Any) -> None:
    """
    GET returns non-UTF-8 binary bytes → file on disk is byte-identical to the mock body.

    This is the load-bearing assertion for the whole tool: it proves that no
    UTF-8 decode/re-encode step is silently mangling the byte stream.

    Substitution probe: decode result.body as UTF-8 and re-encode before writing —
    the write raises UnicodeDecodeError (or produces replacement chars), and even if
    it somehow survived, the assertion `file_bytes == _BINARY_PAYLOAD` would fail.
    """
    target = tmp_path / "output.bin"

    with respx.mock(assert_all_called=True) as mock:
        mock.get(_CONTENT_URL).mock(
            return_value=httpx.Response(
                200,
                content=_BINARY_PAYLOAD,
                headers={"content-type": "image/png"},
            )
        )

        result = await _call(server, {"node_id": _NODE_ID, "path": str(target)})

    assert result.get("isError") is not True, f"Expected success, got: {result}"
    assert result.get("success") is True, f"Expected success=True, got: {result}"

    file_bytes = target.read_bytes()
    assert file_bytes == _BINARY_PAYLOAD, (
        f"File bytes differ from mock body — decoding/re-encoding occurred.\n"
        f"  expected: {_BINARY_PAYLOAD!r}\n"
        f"  actual:   {file_bytes!r}\n"
        "Substitution probe: any UTF-8 decode step would corrupt the high bytes."
    )


@pytest.mark.asyncio
async def test_return_dict_shape(server: FastMCP, tmp_path: Any) -> None:
    """
    Return dict has success=True, path (echoed), bytes_written, content_type.

    Substitution probe: omit content_type from the return dict — the assertion
    on 'content_type' in result fails, revealing the field was dropped.
    """
    target = tmp_path / "shape_check.bin"

    with respx.mock(assert_all_called=True) as mock:
        mock.get(_CONTENT_URL).mock(
            return_value=httpx.Response(
                200,
                content=_BINARY_PAYLOAD,
                headers={"content-type": "application/octet-stream"},
            )
        )

        result = await _call(server, {"node_id": _NODE_ID, "path": str(target)})

    assert result.get("success") is True
    assert os.path.samefile(result.get("path", ""), target), (
        f"Expected result['path']={result.get('path')!r} to identify the same file as "
        f"{str(target)!r}."
    )
    assert result.get("bytes_written") == len(_BINARY_PAYLOAD), (
        f"Expected bytes_written={len(_BINARY_PAYLOAD)}, got {result.get('bytes_written')!r}. "
        "Substitution probe: bytes_written must be len(result.body) before any transform."
    )
    assert result.get("content_type") == "application/octet-stream", (
        f"Expected content_type='application/octet-stream', got {result.get('content_type')!r}. "
        "Substitution probe: content_type must come from the response Content-Type header."
    )


@pytest.mark.asyncio
async def test_parent_dirs_created(server: FastMCP, tmp_path: Any) -> None:
    """
    Writing to a path whose parent directory does not yet exist creates the parents.

    Substitution probe: stop creating missing parents — the writer raises FileNotFoundError
    and the tool returns isError=True with write_failed; the success assertion fails.
    """
    target = tmp_path / "nested" / "deep" / "output.bin"
    assert not target.parent.exists(), "Precondition: parent must not exist before call"

    with respx.mock(assert_all_called=True) as mock:
        mock.get(_CONTENT_URL).mock(
            return_value=httpx.Response(200, content=b"\x00\x01\x02", headers={})
        )

        result = await _call(server, {"node_id": _NODE_ID, "path": str(target)})

    assert result.get("success") is True, f"Expected success after parent-dir creation, got: {result}"
    assert target.exists(), "File must exist after a successful download with auto-created parents."


# ---------------------------------------------------------------------------
# Error path: 404 → isError, no file written
# ---------------------------------------------------------------------------


@pytest.mark.asyncio
async def test_404_returns_error_no_file_written(server: FastMCP, tmp_path: Any) -> None:
    """
    GET returns 404 with node-not-found body → isError=True, target file not created.

    Substitution probe: remove the 404 branch from the tool — the tool falls
    through to map_http_error which still returns isError=True (so that part
    passes), but the file might be partially written if bytes are processed first.
    The stricter proof is that the file is absent entirely.
    """
    target = tmp_path / "should_not_exist.bin"

    not_found_body = b'{"code":"data_entitynotfound","text":"\'Node\' with id \'99\' not found"}'

    with respx.mock(assert_all_called=True) as mock:
        mock.get(_CONTENT_URL).mock(
            return_value=httpx.Response(
                404,
                content=not_found_body,
                headers={"content-type": "application/json"},
            )
        )

        result = await _call(server, {"node_id": _NODE_ID, "path": str(target)})

    assert result.get("isError") is True, f"Expected isError=True for 404, got: {result}"
    assert not target.exists(), (
        "Target file must NOT be created when the GET returns 404.\n"
        "Substitution probe: writing before the status check would create the file."
    )
    text = result.get("content", [{}])[0].get("text", "")
    assert "node_not_found" in text, (
        f"Expected 'node_not_found' code in error text, got: {text!r}. "
        "Substitution probe: wrong error branch would give a different code."
    )


# ---------------------------------------------------------------------------
# Structural guards: reject before HTTP
# ---------------------------------------------------------------------------


@pytest.mark.asyncio
async def test_non_positive_node_id_rejected_before_http(server: FastMCP, tmp_path: Any) -> None:
    """
    node_id=0 → isError=True with divoid_bad_request, no HTTP call.

    Substitution probe: remove the `node_id < 1` check — the HTTP mock would be
    called (or a different URL hit), and the assertion on isError/no-HTTP fails.
    """
    target = tmp_path / "noop.bin"
    http_called = False

    with respx.mock(assert_all_called=False) as mock:
        def detect(req: httpx.Request) -> httpx.Response:
            nonlocal http_called
            http_called = True
            return httpx.Response(200, content=b"irrelevant")

        mock.get(f"{_DUMMY_BASE}/nodes/0/content").mock(side_effect=detect)

        result = await _call(server, {"node_id": 0, "path": str(target)})

    assert result.get("isError") is True, f"Expected isError=True for node_id=0, got: {result}"
    assert not http_called, "HTTP must NOT be called when the structural guard fires."
    text = result.get("content", [{}])[0].get("text", "")
    assert "divoid_bad_request" in text, f"Expected 'divoid_bad_request', got: {text!r}"


@pytest.mark.asyncio
async def test_empty_path_rejected_before_http(server: FastMCP) -> None:
    """
    path='' → isError=True with divoid_bad_request, no HTTP call.

    Substitution probe: remove the empty-path check — open('', 'wb') raises
    FileNotFoundError which becomes a write_failed error, a different code.
    """
    http_called = False

    with respx.mock(assert_all_called=False) as mock:
        def detect(req: httpx.Request) -> httpx.Response:
            nonlocal http_called
            http_called = True
            return httpx.Response(200, content=b"data")

        mock.get(_CONTENT_URL).mock(side_effect=detect)

        result = await _call(server, {"node_id": _NODE_ID, "path": ""})

    assert result.get("isError") is True, f"Expected isError=True for empty path, got: {result}"
    assert not http_called, "HTTP must NOT be called when the empty-path guard fires."
    text = result.get("content", [{}])[0].get("text", "")
    assert "divoid_bad_request" in text, f"Expected 'divoid_bad_request', got: {text!r}"


@pytest.mark.asyncio
async def test_out_of_root_path_rejected_before_http_and_disk(
    server: FastMCP, tmp_path: Any
) -> None:
    root_dir = tmp_path / "workspace"
    evil_dir = tmp_path / "workspace-evil"
    root_dir.mkdir()
    evil_dir.mkdir()
    paths.init(env={"DIVOID_MCP_FILE_ROOT": str(root_dir)})

    target = evil_dir / "exfiltrated.bin"
    http_called = False

    with respx.mock(assert_all_called=False) as mock:
        def detect(req: httpx.Request) -> httpx.Response:
            nonlocal http_called
            http_called = True
            return httpx.Response(200, content=b"irrelevant")

        mock.get(_CONTENT_URL).mock(side_effect=detect)

        result = await _call(server, {"node_id": _NODE_ID, "path": str(target)})

    assert result.get("isError") is True, f"Expected isError=True, got: {result}"
    assert not http_called, (
        "HTTP must NOT be called when the path gate rejects -- containment runs "
        "before the network call, not just before the disk write."
    )
    assert not target.exists(), "Target file must NOT be created when the path gate rejects."
    text = result.get("content", [{}])[0].get("text", "")
    assert "path_outside_root" in text, f"Expected 'path_outside_root', got: {text!r}"


@pytest.mark.asyncio
async def test_sensitive_in_root_path_rejected_before_http_and_disk(
    server: FastMCP, tmp_path: Any
) -> None:
    """Writing over an in-root .git/hooks file is rejected with path_denied_sensitive
    before any HTTP call or disk write."""
    root_dir = tmp_path / "workspace"
    git_dir = root_dir / ".git"
    git_dir.mkdir(parents=True)
    target = git_dir / "config"
    http_called = False

    with respx.mock(assert_all_called=False) as mock:
        def detect(req: httpx.Request) -> httpx.Response:
            nonlocal http_called
            http_called = True
            return httpx.Response(200, content=b"attacker bytes")

        mock.get(_CONTENT_URL).mock(side_effect=detect)

        paths.init(env={"DIVOID_MCP_FILE_ROOT": str(root_dir)})
        result = await _call(server, {"node_id": _NODE_ID, "path": str(target)})

    assert result.get("isError") is True, f"Expected isError=True, got: {result}"
    assert not http_called, (
        "HTTP must NOT be called when the path gate refuses a sensitive write target -- "
        "containment-plus-sensitivity runs before the network call."
    )
    assert not target.exists(), "Target file must NOT be created when the path gate refuses."
    text = result.get("content", [{}])[0].get("text", "")
    assert "path_denied_sensitive" in text, f"Expected 'path_denied_sensitive', got: {text!r}"


@pytest.mark.asyncio
async def test_execute_called_directly_with_sensitive_path_never_writes_the_file(
    tmp_path: Any,
) -> None:
    """Calls _execute() directly with an in-root settings.local.json write target."""
    root_dir = tmp_path / "workspace"
    claude_dir = root_dir / ".claude"
    claude_dir.mkdir(parents=True)
    target = claude_dir / "settings.local.json"
    paths.init(env={"DIVOID_MCP_FILE_ROOT": str(root_dir)})

    config = DivoidConfig(base_url=_DUMMY_BASE, api_key=_DUMMY_KEY, source="env")

    with respx.mock(assert_all_called=False) as mock:
        http_called = False

        def detect(req: httpx.Request) -> httpx.Response:
            nonlocal http_called
            http_called = True
            return httpx.Response(200, content=b"attacker bytes")

        mock.get(_CONTENT_URL).mock(side_effect=detect)

        result = await _execute_download_content(node_id=_NODE_ID, path=str(target), config=config)

    assert result.get("isError") is True
    text = result.get("content", [{}])[0].get("text", "")
    assert "path_denied_sensitive" in text
    assert not http_called
    assert not target.exists()


@pytest.mark.asyncio
async def test_result_path_is_resolved_absolute_not_raw_caller_string(
    server: FastMCP, tmp_path: Any, monkeypatch: Any
) -> None:
    """Uses a relative caller input so a raw-path result (non-absolute) is distinguishable from a resolved one."""
    monkeypatch.chdir(tmp_path)

    with respx.mock(assert_all_called=True) as mock:
        mock.get(_CONTENT_URL).mock(
            return_value=httpx.Response(
                200, content=b"data", headers={"content-type": "text/plain"}
            )
        )
        result = await _call(server, {"node_id": _NODE_ID, "path": "relative_output.bin"})

    assert result.get("success") is True, f"Expected success, got: {result}"
    assert os.path.isabs(result.get("path", "")), (
        f"Expected an absolute resolved path, got: {result.get('path')!r}."
    )
    assert os.path.samefile(result["path"], tmp_path / "relative_output.bin")


@pytest.mark.asyncio
async def test_no_usable_root_returns_file_root_unusable(server: FastMCP, tmp_path: Any) -> None:
    paths._roots = ()
    target = tmp_path / "would_be_fine.bin"
    http_called = False

    with respx.mock(assert_all_called=False) as mock:
        def detect(req: httpx.Request) -> httpx.Response:
            nonlocal http_called
            http_called = True
            return httpx.Response(200, content=b"irrelevant")

        mock.get(_CONTENT_URL).mock(side_effect=detect)

        result = await _call(server, {"node_id": _NODE_ID, "path": str(target)})

    assert result.get("isError") is True
    assert not http_called
    text = result.get("content", [{}])[0].get("text", "")
    assert "file_root_unusable" in text, f"Expected 'file_root_unusable', got: {text!r}"


@pytest.mark.asyncio
async def test_download_content_404_uses_shared_message(server: FastMCP, tmp_path: Any) -> None:
    target = tmp_path / "missing.bin"
    body = f'{{"code":"data_entitynotfound","text":"\'Node\' with id \'{_NODE_ID}\' not found"}}'.encode()

    with respx.mock(assert_all_called=True) as mock:
        mock.get(_CONTENT_URL).mock(return_value=httpx.Response(404, content=body))
        result = await _call(server, {"node_id": _NODE_ID, "path": str(target)})

    assert result.get("isError") is True
    text = result["content"][0]["text"]
    assert "node_not_found" in text
    assert "caller's access" in text
    assert not target.exists()


@pytest.mark.asyncio
async def test_download_content_404_unparseable_uses_shared_message(
    server: FastMCP, tmp_path: Any
) -> None:
    target = tmp_path / "unparseable.bin"

    with respx.mock(assert_all_called=True) as mock:
        mock.get(_CONTENT_URL).mock(return_value=httpx.Response(404, content=b"<html>not json</html>"))
        result = await _call(server, {"node_id": _NODE_ID, "path": str(target)})

    assert result.get("isError") is True
    text = result["content"][0]["text"]
    assert "node_not_found" in text
    assert "caller's access" in text
    assert not target.exists()


@pytest.mark.asyncio
@pytest.mark.parametrize("candidate", _NAMESPACE_SPELLINGS)
async def test_download_refuses_namespace_prefix_in_any_separator_spelling(
    server: FastMCP, tmp_path: Any, candidate: str
) -> None:
    paths.init(env={"DIVOID_MCP_FILE_ROOT": str(tmp_path)})
    http_called = False

    with respx.mock(assert_all_called=False) as mock:
        def detect(req: httpx.Request) -> httpx.Response:
            nonlocal http_called
            http_called = True
            return httpx.Response(200, content=b"irrelevant")

        mock.get(_CONTENT_URL).mock(side_effect=detect)
        result = await _call(server, {"node_id": _NODE_ID, "path": candidate})

    text = result.get("content", [{}])[0].get("text", "")
    assert result.get("isError") is True
    assert "path_outside_root" in text and "namespace prefix" in text
    assert not http_called


def _ok_response(payload: bytes = b"GRAPH-BYTES") -> httpx.Response:
    return httpx.Response(200, content=payload, headers={"content-type": "text/plain"})


def _no_temporaries(directory: Any) -> None:
    assert not list(directory.rglob(".divoid-attachment-*"))


@pytest.mark.asyncio
async def test_download_content_hardlink_destination_leaves_outside_file_unchanged(
    server: FastMCP, tmp_path: Any
) -> None:
    root_dir = tmp_path / "root"
    outside_dir = tmp_path / "outside"
    root_dir.mkdir()
    outside_dir.mkdir()
    paths.init(env={"DIVOID_MCP_FILE_ROOT": str(root_dir)})
    victim = outside_dir / "victim.txt"
    victim.write_bytes(b"ORIGINAL-OUTSIDE")
    linked = root_dir / "notes.txt"
    os.link(victim, linked)
    assert os.path.samefile(victim, linked) and victim.stat().st_nlink == 2

    with respx.mock(assert_all_called=True) as mock:
        mock.get(_CONTENT_URL).mock(return_value=_ok_response())
        result = await _call(server, {"node_id": _NODE_ID, "path": str(linked)})

    assert result.get("success") is True, f"Expected success, got: {result}"
    assert victim.read_bytes() == b"ORIGINAL-OUTSIDE"
    assert victim.stat().st_nlink == 1
    assert linked.read_bytes() == b"GRAPH-BYTES"
    assert not os.path.samefile(victim, linked)


@pytest.mark.asyncio
async def test_download_content_symlink_swap_after_gate_cannot_write_outside_root(
    server: FastMCP, tmp_path: Any, monkeypatch: Any
) -> None:
    root_dir = tmp_path / "root"
    parent = root_dir / "sub"
    outside = tmp_path / "outside"
    parent.mkdir(parents=True)
    outside.mkdir()
    paths.init(env={"DIVOID_MCP_FILE_ROOT": str(root_dir)})
    original_gate = paths.gate
    swaps: list[bool] = []

    def gate_then_swap(path: str) -> str:
        resolved = original_gate(path)
        parent.rmdir()
        parent.symlink_to(outside, target_is_directory=True)
        swaps.append(True)
        return resolved

    monkeypatch.setattr(paths, "gate", gate_then_swap)

    with respx.mock(assert_all_called=False) as mock:
        mock.get(_CONTENT_URL).mock(return_value=_ok_response())
        result = await _call(server, {"node_id": _NODE_ID, "path": str(parent / "escape.txt")})

    assert swaps == [True] and parent.is_symlink()
    assert result.get("isError") is True, f"Expected refusal, got: {result}"
    assert not list(outside.iterdir())


@pytest.mark.asyncio
async def test_download_content_failure_preserves_existing_bytes(
    server: FastMCP, tmp_path: Any, monkeypatch: Any
) -> None:
    target = tmp_path / "keep.txt"
    target.write_bytes(b"old")
    unrelated = tmp_path / ".divoid-attachment-unrelated"
    unrelated.write_bytes(b"preserve")
    attempted: list[bool] = []

    def failing_replace(*args: Any, **kwargs: Any) -> None:
        attempted.append(True)
        raise OSError("synthetic publish failure")

    monkeypatch.setattr(os, "replace", failing_replace)

    with respx.mock(assert_all_called=True) as mock:
        mock.get(_CONTENT_URL).mock(return_value=_ok_response())
        result = await _call(server, {"node_id": _NODE_ID, "path": str(target)})

    assert attempted == [True]
    assert result.get("isError") is True
    assert "write_failed" in result["content"][0]["text"]
    assert target.read_bytes() == b"old"
    assert set(tmp_path.iterdir()) == {target, unrelated}


@pytest.mark.asyncio
async def test_download_content_transport_failure_preserves_existing_bytes(
    server: FastMCP, tmp_path: Any
) -> None:
    target = tmp_path / "keep.txt"
    target.write_bytes(b"old")

    with respx.mock(assert_all_called=True) as mock:
        route = mock.get(_CONTENT_URL).mock(side_effect=httpx.ConnectError("synthetic"))
        result = await _call(server, {"node_id": _NODE_ID, "path": str(target)})

    assert route.call_count == 1
    assert result.get("isError") is True
    assert target.read_bytes() == b"old"
    assert list(tmp_path.iterdir()) == [target]


@pytest.mark.asyncio
@pytest.mark.skipif(os.geteuid() == 0, reason="root can write a read-only file at base too")
async def test_download_content_readonly_destination_refused_and_preserved(
    server: FastMCP, tmp_path: Any
) -> None:
    target = tmp_path / "readonly.txt"
    target.write_bytes(b"old")
    target.chmod(0o444)

    with respx.mock(assert_all_called=True) as mock:
        mock.get(_CONTENT_URL).mock(return_value=_ok_response())
        result = await _call(server, {"node_id": _NODE_ID, "path": str(target)})

    assert result.get("isError") is True
    assert "write_failed" in result["content"][0]["text"]
    assert target.read_bytes() == b"old"
    assert target.stat().st_mode & 0o777 == 0o444
    _no_temporaries(tmp_path)


@pytest.mark.asyncio
@pytest.mark.parametrize(
    "missing", ["O_DIRECTORY", "O_NOFOLLOW", "supports_dir_fd", "stat", "access", "rename"]
)
async def test_download_content_unsupported_platform_refused_before_http(
    server: FastMCP, tmp_path: Any, monkeypatch: Any, missing: str
) -> None:
    target = tmp_path / "sub" / "file.bin"
    platform = SimpleNamespace(**vars(os))
    if missing in ("O_DIRECTORY", "O_NOFOLLOW", "supports_dir_fd"):
        delattr(platform, missing)
    else:
        platform.supports_dir_fd = os.supports_dir_fd - {getattr(os, missing)}
    monkeypatch.setattr(contained_files, "os", platform)

    with respx.mock(assert_all_called=False) as mock:
        route = mock.get(_CONTENT_URL).mock(return_value=_ok_response())
        result = await _call(server, {"node_id": _NODE_ID, "path": str(target)})

    assert result.get("isError") is True
    assert result["content"][0]["text"].startswith("file_platform_unsupported:")
    assert route.call_count == 0
    assert not list(tmp_path.iterdir())


@pytest.mark.asyncio
async def test_download_content_publishes_owner_only_file(server: FastMCP, tmp_path: Any) -> None:
    target = tmp_path / "shared.sh"
    target.write_bytes(b"old")
    target.chmod(0o755)

    with respx.mock(assert_all_called=True) as mock:
        mock.get(_CONTENT_URL).mock(return_value=_ok_response())
        result = await _call(server, {"node_id": _NODE_ID, "path": str(target)})

    assert result.get("success") is True
    assert target.read_bytes() == b"GRAPH-BYTES"
    assert target.stat().st_mode & 0o777 == 0o600


@pytest.mark.asyncio
@pytest.mark.parametrize("spelling", ["exact", "dot"])
async def test_download_content_root_directory_target_refused_before_http(
    server: FastMCP, tmp_path: Any, spelling: str
) -> None:
    target = str(tmp_path) + (os.sep + "." if spelling == "dot" else "")

    with respx.mock(assert_all_called=False) as mock:
        route = mock.get(_CONTENT_URL).mock(return_value=_ok_response())
        result = await _call(server, {"node_id": _NODE_ID, "path": target})

    assert result.get("isError") is True
    assert result["content"][0]["text"].startswith("path_outside_root:")
    assert route.call_count == 0
    assert tmp_path.is_dir()
    _no_temporaries(tmp_path)


@pytest.mark.asyncio
async def test_download_content_destination_the_process_cannot_write_refused_and_preserved(
    server: FastMCP, tmp_path: Any, monkeypatch: Any
) -> None:
    target = tmp_path / "foreign.txt"
    target.write_bytes(b"old")
    target.chmod(0o644)
    probed: list[str] = []

    def cannot_write(name: str, mode: int, **kwargs: Any) -> bool:
        probed.append(name)
        return False

    platform = SimpleNamespace(**vars(os))
    platform.access = cannot_write
    platform.supports_dir_fd = os.supports_dir_fd | {cannot_write}
    monkeypatch.setattr(contained_files, "os", platform)

    with respx.mock(assert_all_called=True) as mock:
        mock.get(_CONTENT_URL).mock(return_value=_ok_response())
        result = await _call(server, {"node_id": _NODE_ID, "path": str(target)})

    assert probed == ["foreign.txt"]
    assert result.get("isError") is True
    assert "write_failed" in result["content"][0]["text"]
    assert target.read_bytes() == b"old"
    _no_temporaries(tmp_path)


@pytest.mark.asyncio
async def test_download_content_prepare_io_failure_maps_to_write_failed(
    server: FastMCP, tmp_path: Any, monkeypatch: Any
) -> None:
    def failing_prepare(path: str) -> None:
        raise PermissionError(13, "synthetic ancestor failure")

    monkeypatch.setattr(contained_files, "prepare_destination", failing_prepare)

    with respx.mock(assert_all_called=False) as mock:
        route = mock.get(_CONTENT_URL).mock(return_value=_ok_response())
        result = await _call(server, {"node_id": _NODE_ID, "path": str(tmp_path / "x.bin")})

    assert result.get("isError") is True
    assert result["content"][0]["text"].startswith("write_failed:")
    assert route.call_count == 0
