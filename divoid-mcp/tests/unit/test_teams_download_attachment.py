"""Retained binary downloads verify exact bytes before contained atomic publication."""

import hashlib
import os
from types import SimpleNamespace

import httpx
import pytest
import respx
from mcp.server.fastmcp import FastMCP

from divoid_mcp import contained_files, http_client, paths
from divoid_mcp.config import DivoidConfig
from divoid_mcp.tools import register_tools
from divoid_mcp.tools.teams_download_attachment import _execute

_URL = "http://divoid.test/messages/7/teams/attachments/2/content"


@pytest.fixture
def server(tmp_path):
    paths.init({"DIVOID_MCP_FILE_ROOT": str(tmp_path)})
    http_client.init("http://divoid.test", "dummy-private-api-key")
    server = FastMCP("teams-download")
    server.config = DivoidConfig(base_url="http://divoid.test", api_key="dummy-private-api-key", source="env")
    register_tools(server)
    yield server


def response(payload=b"\x00exact\xffbinary", **headers):
    return httpx.Response(200, stream=httpx.ByteStream(payload), headers={
        "content-length": str(len(payload)), "x-content-sha256": hashlib.sha256(payload).hexdigest(),
        "content-type": "application/zip", **headers,
    })


@respx.mock
async def test_registered_binary_download_atomically_replaces_existing_file(server, tmp_path):
    destination = tmp_path / "sub" / "file.zip"
    destination.parent.mkdir()
    destination.write_bytes(b"old")
    payload = b"\x00\xffexact raw zip bytes" * 10_000
    route = respx.get(_URL).mock(return_value=response(payload))
    result = await server._tool_manager.call_tool("divoid_teams_download_attachment", {"message_id": 7, "index": 2, "path": str(destination)})
    assert result["success"]
    assert result["bytes_written"] == len(payload)
    assert result["sha256"] == hashlib.sha256(payload).hexdigest()
    assert destination.read_bytes() == payload
    assert list(destination.parent.iterdir()) == [destination]
    assert route.call_count == 1
    assert route.calls[0].request.headers["authorization"] == "Bearer dummy-private-api-key"
    assert payload[:10].hex() not in str(result)


@pytest.mark.parametrize("configuration", ["sole", "multiple", "nested"])
@pytest.mark.parametrize("spelling", ["exact", "dot", "alias"])
@respx.mock
async def test_registered_root_directory_target_refused_before_http_or_temporary(server, tmp_path, configuration, spelling):
    arena = tmp_path / "arena"
    arena.mkdir()
    root = arena / "allowed"
    root.mkdir()
    roots = [root]
    if configuration == "multiple":
        other = arena / "other"
        other.mkdir()
        roots.append(other)
    elif configuration == "nested":
        nested = root / "nested"
        nested.mkdir()
        roots.append(nested)
        root = nested
    paths.init({"DIVOID_MCP_FILE_ROOT": os.pathsep.join(map(str, roots))})
    sentinel = arena / "sentinel.bin"
    sentinel.write_bytes(b"outside unchanged")
    target = str(root)
    if spelling == "dot":
        target += os.sep + "."
    elif spelling == "alias":
        alias = arena / "alias"
        alias.symlink_to(root, target_is_directory=True)
        target = str(alias)
    payload = b"X" * 262_144
    observations = []

    class Observed(httpx.AsyncByteStream):
        async def __aiter__(self):
            yield payload[:65_536]
            yield payload[65_536:131_072]
            attempts = list(arena.rglob(".divoid-attachment-*"))
            outside = [path for path in attempts if not any(path.is_relative_to(base) for base in roots)]
            observations.append({"outside_count": len(outside),
                                 "outside_bytes": sum(path.stat().st_size for path in outside)})
            yield payload[131_072:]

    reply = response(payload)
    reply.stream = Observed()
    route = respx.get(_URL).mock(return_value=reply)
    result = await server._tool_manager.call_tool("divoid_teams_download_attachment",
        {"message_id": 7, "index": 2, "path": target})
    assert result["isError"]
    assert observations == []
    assert not respx.calls
    assert route.call_count == 0
    assert root.is_dir()
    assert sentinel.read_bytes() == b"outside unchanged"
    assert not list(arena.rglob(".divoid-attachment-*"))


@pytest.mark.parametrize("headers", [
    {"content-length": "999"}, {"content-length": "1"}, {"content-length": "100000001"},
    {"content-length": "-1"}, {"content-length": "oops"}, {"x-content-sha256": "0" * 64},
    {"x-content-sha256": "invalid"}, {"content-encoding": "identity, gzip"},
])
@respx.mock
async def test_invalid_length_hash_or_encoding_never_publishes(server, tmp_path, headers):
    destination = tmp_path / "keep.zip"
    destination.write_bytes(b"previous exact file")
    route = respx.get(_URL).mock(return_value=response(**headers))
    result = await _execute(7, 2, str(destination), server.config)
    assert result["isError"]
    assert route.call_count == 1
    assert destination.read_bytes() == b"previous exact file"
    assert list(tmp_path.iterdir()) == [destination]


@pytest.mark.parametrize("status,state", [(202, "pending"), (202, "capturing"), (409, "unavailable")])
@respx.mock
async def test_pending_and_unavailable_are_status_without_local_file(server, tmp_path, status, state):
    route = respx.get(_URL).mock(return_value=httpx.Response(status, json={"index": 2, "availability": state, "reason": "source-denied"}))
    result = await _execute(7, 2, str(tmp_path / "never.zip"), server.config)
    assert result["status"] == status
    assert result["attachment"]["availability"] == state
    assert route.call_count == 1
    assert not list(tmp_path.iterdir())


@pytest.mark.parametrize("status", [301, 302, 401, 403, 404, 500])
@respx.mock
async def test_backend_errors_never_follow_or_publish(server, tmp_path, status):
    route = respx.get(_URL).mock(return_value=httpx.Response(status, headers={"Location": "https://evil.example/collect"}, json={"error": "unavailable"}))
    result = await _execute(7, 2, str(tmp_path / "never"), server.config)
    assert result["isError"]
    assert route.call_count == 1
    assert len(respx.calls) == 1
    assert not list(tmp_path.iterdir())


@pytest.mark.parametrize("relative", ["../escape.zip", ".env", "sub/id_rsa", "sub/settings.json"])
@respx.mock
async def test_containment_and_sensitive_path_gate_before_http(server, tmp_path, relative):
    result = await _execute(7, 2, str(tmp_path / relative), server.config)
    assert result["isError"]
    assert not respx.calls


@pytest.mark.parametrize("message_id,index,path", [(True, 2, "x"), (0, 2, "x"), (7, True, "x"), (7, -1, "x"), (7, 2, "")])
@respx.mock
async def test_invalid_local_identifiers_never_request(server, message_id, index, path):
    result = await _execute(message_id, index, path, server.config)
    assert result["isError"]
    assert not respx.calls


@pytest.mark.parametrize("missing", ["O_DIRECTORY", "O_NOFOLLOW", "supports_dir_fd", "open", "mkdir", "unlink", "rename"])
@pytest.mark.parametrize("existing", [False, True])
@respx.mock
async def test_unsupported_secure_filesystem_never_requests_or_changes_files(server, tmp_path, monkeypatch, missing, existing):
    destination = tmp_path / "sub" / "file.zip"
    if existing:
        destination.parent.mkdir()
        destination.write_bytes(b"preserve existing destination")
    platform = SimpleNamespace(**vars(os))
    if missing in ("O_DIRECTORY", "O_NOFOLLOW", "supports_dir_fd"):
        delattr(platform, missing)
    else:
        platform.supports_dir_fd = os.supports_dir_fd - {getattr(os, missing)}
    monkeypatch.setattr(contained_files, "os", platform)
    route = respx.get(_URL).mock(return_value=response())
    result = await server._tool_manager.call_tool("divoid_teams_download_attachment", {"message_id": 7, "index": 2, "path": str(destination)})
    assert result["isError"]
    assert result["content"][0]["text"].startswith("attachment_download_unsupported_platform:")
    assert "directory descriptors" in result["content"][0]["text"]
    assert not respx.calls
    assert route.call_count == 0
    if existing:
        assert destination.read_bytes() == b"preserve existing destination"
        assert list(tmp_path.rglob("*")) == [destination.parent, destination]
    else:
        assert not list(tmp_path.iterdir())


@respx.mock
async def test_symlink_swap_after_gate_cannot_write_outside_root(server, tmp_path, monkeypatch):
    parent = tmp_path / "sub"
    parent.mkdir()
    outside = tmp_path.parent / (tmp_path.name + "-outside")
    outside.mkdir()
    original_gate = paths.gate
    def gate_then_swap(path):
        result = original_gate(path)
        parent.rmdir()
        parent.symlink_to(outside, target_is_directory=True)
        return result
    monkeypatch.setattr(paths, "gate", gate_then_swap)
    route = respx.get(_URL).mock(return_value=response())
    result = await _execute(7, 2, str(parent / "escape.zip"), server.config)
    assert result["isError"]
    assert route.call_count == 1
    assert not list(outside.iterdir())


@respx.mock
async def test_transport_failure_preserves_destination_and_hides_exception_secrets(server, tmp_path):
    destination = tmp_path / "old.zip"
    destination.write_bytes(b"old")
    route = respx.get(_URL).mock(side_effect=httpx.ConnectError("dummy-private-api-key url?tempauth=private"))
    result = await _execute(7, 2, str(destination), server.config)
    assert result["isError"]
    assert route.call_count == 1
    assert "private" not in str(result)
    assert destination.read_bytes() == b"old"


class Interrupted(httpx.AsyncByteStream):
    async def __aiter__(self):
        yield b"partial" * 10_000
        raise httpx.ReadError("private token must not escape")


@respx.mock
async def test_interrupted_stream_removes_only_own_temp_and_preserves_destination(server, tmp_path):
    destination = tmp_path / "old.zip"
    destination.write_bytes(b"old")
    unrelated = tmp_path / ".divoid-attachment-unrelated"
    unrelated.write_bytes(b"preserve")
    respx.get(_URL).mock(return_value=httpx.Response(200, headers={"content-length": "100000", "x-content-sha256": "0" * 64}, stream=Interrupted()))
    result = await _execute(7, 2, str(destination), server.config)
    assert result["isError"]
    assert destination.read_bytes() == b"old"
    assert unrelated.read_bytes() == b"preserve"
    assert set(tmp_path.iterdir()) == {destination, unrelated}


@respx.mock
async def test_teams_download_readonly_destination_refused_and_preserved(server, tmp_path):
    destination = tmp_path / "readonly.zip"
    destination.write_bytes(b"old")
    destination.chmod(0o444)
    route = respx.get(_URL).mock(return_value=response())
    result = await _execute(7, 2, str(destination), server.config)
    assert route.call_count == 1
    assert result["content"][0]["text"].startswith("attachment_download_failed:")
    assert destination.read_bytes() == b"old"
    assert destination.stat().st_mode & 0o777 == 0o444
    assert list(tmp_path.iterdir()) == [destination]
