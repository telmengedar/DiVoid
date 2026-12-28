"""File tools stage exact binary bytes without granting filesystem or native replay authority."""
import hashlib
import json
from uuid import uuid4

import httpx
import pytest
import respx
from mcp.server.fastmcp import FastMCP

from divoid_mcp import http_client, paths
from divoid_mcp.config import DivoidConfig
from divoid_mcp.tools import register_tools
from divoid_mcp.tools.teams_stage_file import stage


@pytest.fixture
def server(tmp_path):
    paths.init({"DIVOID_MCP_FILE_ROOT": str(tmp_path)})
    http_client.init("http://divoid.test", "dummy")
    server = FastMCP("files")
    server.config = DivoidConfig(base_url="http://divoid.test", api_key="dummy", source="env")
    register_tools(server)
    return server


@pytest.mark.parametrize("reply", [False, True])
@respx.mock
async def test_exact_bytes_staged_before_same_uuid_json(server, tmp_path, reply):
    content = b"%PDF-1.7\x00\xff\xfe\n exact Markdown"
    source = tmp_path / "sample.pdf"
    source.write_bytes(content)
    key = str(uuid4())
    descriptor = {"name": "sample.pdf", "contentType": "application/pdf", "size": len(content), "sha256": hashlib.sha256(content).hexdigest()}
    staging_path = f"messages/7/replies/{key}/file" if reply else f"teams/messages/{key}/file"

    async def staged(request):
        body = await request.aread()
        assert request.headers["authorization"] == "Bearer dummy"
        assert int(request.headers["content-length"]) == len(body)
        assert content in body
        assert json.dumps(descriptor).encode() in body
        assert str(source).encode() not in body
        assert body.count(b'name="file"') == 1
        return httpx.Response(200, json={**descriptor, "stage": "ready"})

    route = respx.put("http://divoid.test/" + staging_path).mock(side_effect=staged)
    sent = respx.post("http://divoid.test/" + ("messages/7/replies" if reply else "teams/messages")).mock(return_value=httpx.Response(200, json={"state": "pending", "file": {"stage": "consent-pending"}}))
    args = {"format": "file", "file_path": str(source)}
    args.update({"message_id": 7, "reply_id": key} if reply else {"send_id": key, "target": {"conversationId": "personal"}})
    result = await server._tool_manager.call_tool("divoid_reply_message" if reply else "divoid_teams_send", args)
    assert result["state"] == "pending"
    assert route.call_count == sent.call_count == 1
    payload = json.loads(sent.calls[0].request.content)
    assert payload["file"] == descriptor
    assert payload["replyId" if reply else "sendId"] == key
    assert "base64" not in str(result) and str(source) not in str(result)


@pytest.mark.parametrize("kind", ["sensitive", "outside", "symlink", "empty", "directory", "filename"])
@respx.mock
async def test_refused_sources_never_stage_or_send(server, tmp_path, kind):
    source = tmp_path / "file.md"
    source.write_bytes(b"abc")
    name = None
    if kind == "sensitive":
        source = tmp_path / ".env"; source.write_bytes(b"secret")
    elif kind == "outside":
        source = tmp_path.parent / "outside.md"; source.write_bytes(b"outside")
    elif kind == "symlink":
        target = tmp_path.parent / "outside.md"; target.write_bytes(b"outside")
        source.unlink(); source.symlink_to(target)
    elif kind == "empty":
        source.write_bytes(b"")
    elif kind == "directory":
        source = tmp_path
    elif kind == "filename":
        name = "../bad.md"
    result = await stage("teams/messages/key/file", str(source), name, None, "dummy")
    assert result["isError"]
    assert not respx.calls


@pytest.mark.parametrize("status", [302, 400, 409, 500])
@respx.mock
async def test_staging_failure_never_posts_and_does_not_follow_redirect(server, tmp_path, status):
    source = tmp_path / "file.md"; source.write_bytes(b"hello")
    key = str(uuid4())
    route = respx.put(f"http://divoid.test/teams/messages/{key}/file").mock(return_value=httpx.Response(status, headers={"Location": "https://untrusted.invalid/capability?token=private"}))
    result = await server._tool_manager.call_tool("divoid_teams_send", {"send_id": key, "target": {"conversationId": "personal"}, "format": "file", "file_path": str(source)})
    assert result["isError"] and route.call_count == 1 and len(respx.calls) == 1
    assert "private" not in str(result) and "untrusted" not in str(result)


@respx.mock
async def test_unexpected_staging_error_shows_the_error_id(server, tmp_path):
    source = tmp_path / "file.md"; source.write_bytes(b"hello")
    key = str(uuid4())
    respx.put(f"http://divoid.test/teams/messages/{key}/file").mock(return_value=httpx.Response(
        500, json={"code": "unhandled", "text": "An unexpected error occurred. Error id: 0HNABC:00000001"}))

    result = await server._tool_manager.call_tool("divoid_teams_send", {"send_id": key, "target": {"conversationId": "personal"}, "format": "file", "file_path": str(source)})

    assert result["isError"]
    assert "Error id: 0HNABC:00000001" in str(result["content"])


@respx.mock
async def test_unexpected_staging_error_bounds_and_redacts_the_server_text(server, tmp_path):
    source = tmp_path / "file.md"; source.write_bytes(b"hello")
    key = str(uuid4())
    respx.put(f"http://divoid.test/teams/messages/{key}/file").mock(return_value=httpx.Response(
        500, json={"code": "unhandled", "text": "leaked dummy " + "y" * 60000}))

    result = await server._tool_manager.call_tool("divoid_teams_send", {"send_id": key, "target": {"conversationId": "personal"}, "format": "file", "file_path": str(source)})

    text = result["content"][0]["text"]
    assert "leaked ***" in text
    assert "dummy" not in text
    assert len(text) < 400


@pytest.mark.parametrize("status", [400, 403, 409, 413, 422, 429, 499])
@respx.mock
async def test_stage_client_error_shows_only_the_server_text(server, tmp_path, status):
    source = tmp_path / "file.md"; source.write_bytes(b"hello")
    key = str(uuid4())
    route = respx.put(f"http://divoid.test/teams/messages/{key}/file").mock(return_value=httpx.Response(
        status, json={"code": "refused", "text": "Refused dummy: " + "y" * 60000, "context": "private-context"},
        headers={"Location": "https://untrusted.invalid/capability?token=private"}))

    result = await server._tool_manager.call_tool("divoid_teams_send", {"send_id": key, "target": {"conversationId": "personal"}, "format": "file", "file_path": str(source)})

    assert route.call_count == 1 and result["http_status"] == status
    text = result["content"][0]["text"]
    assert f"DiVoid returned {status}. Body: Refused ***: yyy" in text
    assert len(text) < 600
    assert "private" not in str(result) and "dummy" not in str(result)


@pytest.mark.parametrize("status,explanation", [(401, "API key"), (404, "no eligible reply route")])
@respx.mock
async def test_stage_auth_or_route_failure_explains_without_server_text(server, tmp_path, status, explanation):
    source = tmp_path / "file.md"; source.write_bytes(b"hello")
    key = str(uuid4())
    respx.put(f"http://divoid.test/teams/messages/{key}/file").mock(return_value=httpx.Response(
        status, json={"code": "refused", "text": "server-side-detail"}))

    result = await server._tool_manager.call_tool("divoid_teams_send", {"send_id": key, "target": {"conversationId": "personal"}, "format": "file", "file_path": str(source)})

    text = result["content"][0]["text"]
    assert explanation in text and str(status) in text
    assert "server-side-detail" not in text


@respx.mock
async def test_stage_client_error_without_a_text_says_no_reason_was_given(server, tmp_path):
    source = tmp_path / "file.md"; source.write_bytes(b"hello")
    key = str(uuid4())
    respx.put(f"http://divoid.test/teams/messages/{key}/file").mock(
        return_value=httpx.Response(413, content=b"<html>private-proxy-page</html>"))

    result = await server._tool_manager.call_tool("divoid_teams_send", {"send_id": key, "target": {"conversationId": "personal"}, "format": "file", "file_path": str(source)})

    assert result["content"][0]["text"].endswith("DiVoid returned 413. Body: (no reason given)")


@pytest.mark.parametrize("status", [302, 502, 503])
@respx.mock
async def test_stage_other_failure_does_not_show_the_server_text(server, tmp_path, status):
    source = tmp_path / "file.md"; source.write_bytes(b"hello")
    key = str(uuid4())
    route = respx.put(f"http://divoid.test/teams/messages/{key}/file").mock(return_value=httpx.Response(
        status, json={"code": "refused", "text": "server-side-detail"}))

    result = await server._tool_manager.call_tool("divoid_teams_send", {"send_id": key, "target": {"conversationId": "personal"}, "format": "file", "file_path": str(source)})

    assert route.call_count == 1 and result["http_status"] == status
    assert "server-side-detail" not in str(result)


@respx.mock
async def test_file_reply_requires_saved_uuid_before_read(server, tmp_path):
    result = await server._tool_manager.call_tool("divoid_reply_message", {"message_id": 7, "format": "file", "file_path": str(tmp_path / "missing.md")})
    assert result["isError"] and not respx.calls


@respx.mock
async def test_file_change_after_hash_does_not_bind_new_bytes_or_send(server, tmp_path, monkeypatch):
    source = tmp_path / "file.md"; source.write_bytes(b"first")
    key = str(uuid4())
    original_stream = http_client._assert_ready().stream
    attempted = False

    def changed_before_stream(*args, **kwargs):
        nonlocal attempted
        attempted = True
        source.write_bytes(b"other")
        return original_stream(*args, **kwargs)

    monkeypatch.setattr(http_client._assert_ready(), "stream", changed_before_stream)
    result = await server._tool_manager.call_tool("divoid_teams_send", {"send_id": key, "target": {"conversationId": "personal"}, "format": "file", "file_path": str(source)})
    assert attempted and result["isError"] and not respx.calls


@respx.mock
async def test_unqualified_platform_is_explicit_and_never_opens_source(server, tmp_path, monkeypatch):
    import os
    monkeypatch.delattr(os, "O_NOFOLLOW")
    result = await stage("teams/messages/key/file", str(tmp_path / "not-opened.md"), None, None, "dummy")
    assert result["isError"] and "file-platform-unavailable" in str(result["content"])
    assert not respx.calls


@respx.mock
async def test_shared_source_is_opened_once_and_all_fingerprints_use_same_stream(server, tmp_path, monkeypatch):
    from contextlib import contextmanager
    from divoid_mcp import contained_files
    source = tmp_path / "file.md"; source.write_bytes(b"exact\x00\xff")
    original_open = contained_files.open_source
    original_fingerprint = contained_files.fingerprint
    streams = []
    fingerprints = []

    @contextmanager
    def observed_open(path):
        with original_open(path) as (stream, source):
            streams.append(stream)
            yield stream, source

    def observed_fingerprint(stream):
        fingerprints.append(stream)
        return original_fingerprint(stream)

    monkeypatch.setattr(contained_files, "open_source", observed_open)
    monkeypatch.setattr(contained_files, "fingerprint", observed_fingerprint)
    descriptor = {"name": source.name, "contentType": "text/markdown", "size": 7,
                  "sha256": hashlib.sha256(source.read_bytes()).hexdigest()}
    respx.put("http://divoid.test/teams/messages/key/file").mock(return_value=httpx.Response(200, json={**descriptor, "stage": "ready"}))
    result = await stage("teams/messages/key/file", str(source), None, None, "dummy")
    assert result == {"file": descriptor}
    assert len(streams) == 1 and len(fingerprints) >= 4
    assert all(stream is streams[0] for stream in fingerprints)
    assert streams[0].closed


@respx.mock
async def test_fingerprint_change_after_server_200_cannot_initiate_send(server, tmp_path, monkeypatch):
    from divoid_mcp import contained_files
    source = tmp_path / "file.md"; source.write_bytes(b"first")
    original = contained_files.fingerprint
    changed = False

    def fingerprint(stream):
        return (*original(stream), int(changed))

    monkeypatch.setattr(contained_files, "fingerprint", fingerprint)
    key = str(uuid4())
    descriptor = {"name": source.name, "contentType": "text/markdown", "size": 5,
                  "sha256": hashlib.sha256(b"first").hexdigest()}

    async def accepted(request):
        nonlocal changed
        await request.aread()
        changed = True
        return httpx.Response(200, json={**descriptor, "stage": "ready"})

    route = respx.put(f"http://divoid.test/teams/messages/{key}/file").mock(side_effect=accepted)
    result = await server._tool_manager.call_tool("divoid_teams_send", {"send_id": key, "target": {"conversationId": "personal"}, "format": "file", "file_path": str(source)})
    assert changed and route.call_count == len(respx.calls) == 1
    assert result["isError"]


@pytest.mark.parametrize("mutate", [False, True])
@respx.mock
async def test_streamed_digest_detects_mutation_even_if_fingerprint_is_bypassed(server, tmp_path, monkeypatch, mutate):
    import os
    if mutate and os.name == "nt":
        pytest.skip("Native Windows sharing exclusion is asserted by the offline staging fixture.")
    from divoid_mcp import contained_files
    source = tmp_path / "file.md"; source.write_bytes(b"first")
    descriptor = {"name": source.name, "contentType": "text/markdown", "size": 5,
                  "sha256": hashlib.sha256(b"first").hexdigest()}
    monkeypatch.setattr(contained_files, "fingerprint", lambda stream: (1, 2, 5, 3, 4))
    original_stream = http_client._assert_ready().stream
    attempted = False

    def changed_before_stream(*args, **kwargs):
        nonlocal attempted
        attempted = True
        if mutate:
            source.write_bytes(b"other")
        return original_stream(*args, **kwargs)

    monkeypatch.setattr(http_client._assert_ready(), "stream", changed_before_stream)
    key = str(uuid4())
    route = respx.put(f"http://divoid.test/teams/messages/{key}/file").mock(
        return_value=httpx.Response(200, json={**descriptor, "stage": "ready"}))
    send = respx.post("http://divoid.test/teams/messages").mock(
        return_value=httpx.Response(200, json={"state": "pending"}))
    result = await server._tool_manager.call_tool("divoid_teams_send", {
        "send_id": key, "target": {"conversationId": "personal"}, "format": "file", "file_path": str(source)})
    assert attempted and source.read_bytes() == (b"other" if mutate else b"first")
    if mutate:
        assert result.get("isError") is True
        assert send.call_count == 0
        assert str(source) not in str(result) and "other" not in str(result)
    else:
        assert result == {"state": "pending"}
        assert route.call_count == send.call_count == 1
        assert json.loads(send.calls[0].request.content)["file"] == descriptor
        assert json.loads(send.calls[0].request.content)["sendId"] == key


async def test_response_without_consuming_source_is_not_success(server, tmp_path, monkeypatch):
    from contextlib import asynccontextmanager
    source = tmp_path / "file.md"; source.write_bytes(b"first")
    descriptor = {"name": source.name, "contentType": "text/markdown", "size": 5,
                  "sha256": hashlib.sha256(b"first").hexdigest()}

    class Response:
        status_code = 200

        async def aiter_raw(self, size):
            yield json.dumps({**descriptor, "stage": "ready"}).encode()

    class Client:
        @asynccontextmanager
        async def stream(self, *args, **kwargs):
            yield Response()

    monkeypatch.setattr(http_client, "_assert_ready", lambda: Client())
    result = await stage("teams/messages/key/file", str(source), None, None, "dummy")
    assert result["isError"]


@respx.mock
async def test_concurrent_explicit_uuids_keep_independent_same_handle_streams(server, tmp_path, monkeypatch):
    import asyncio
    from contextlib import contextmanager
    from divoid_mcp import contained_files
    source = tmp_path / "file.md"; source.write_bytes(b"same exact file\x00\xff")
    original_open = contained_files.open_source
    opened = []
    ready = asyncio.Event()
    count = 0

    @contextmanager
    def observed_open(path):
        with original_open(path) as (stream, source):
            opened.append(stream)
            yield stream, source

    monkeypatch.setattr(contained_files, "open_source", observed_open)
    keys = [str(uuid4()), str(uuid4())]
    descriptor = {"name": source.name, "contentType": "text/markdown", "size": source.stat().st_size,
                  "sha256": hashlib.sha256(source.read_bytes()).hexdigest()}

    async def accepted(request):
        nonlocal count
        count += 1
        if count == 2:
            assert len(opened) == 2 and all(not stream.closed for stream in opened)
            ready.set()
        await asyncio.wait_for(ready.wait(), 5)
        return httpx.Response(200, json={**descriptor, "stage": "ready"})

    for key in keys:
        respx.put(f"http://divoid.test/teams/messages/{key}/file").mock(side_effect=accepted)
    sent = respx.post("http://divoid.test/teams/messages").mock(return_value=httpx.Response(200, json={"state": "pending"}))
    results = await asyncio.gather(*(server._tool_manager.call_tool("divoid_teams_send", {
        "send_id": key, "target": {"conversationId": "personal"}, "format": "file", "file_path": str(source),
    }) for key in keys))
    assert all(result["state"] == "pending" for result in results)
    assert len(opened) == 2 and opened[0] is not opened[1] and all(stream.closed for stream in opened)
    assert {json.loads(call.request.content)["sendId"] for call in sent.calls} == set(keys)


@respx.mock
async def test_cancelled_transport_releases_actual_source_without_send(server, tmp_path, monkeypatch):
    import asyncio
    from contextlib import contextmanager
    from divoid_mcp import contained_files
    source = tmp_path / "file.md"; source.write_bytes(b"private cancellation bytes")
    original_open = contained_files.open_source
    opened = []
    entered = asyncio.Event()

    @contextmanager
    def observed_open(path):
        with original_open(path) as (stream, source):
            opened.append(stream)
            yield stream, source

    monkeypatch.setattr(contained_files, "open_source", observed_open)
    key = str(uuid4())

    async def held(request):
        entered.set()
        await asyncio.Event().wait()

    respx.put(f"http://divoid.test/teams/messages/{key}/file").mock(side_effect=held)
    task = asyncio.create_task(server._tool_manager.call_tool("divoid_teams_send", {
        "send_id": key, "target": {"conversationId": "personal"}, "format": "file", "file_path": str(source),
    }))
    await asyncio.wait_for(entered.wait(), 5)
    assert len(opened) == 1 and not opened[0].closed
    task.cancel()
    with pytest.raises(asyncio.CancelledError):
        await task
    assert opened[0].closed
    assert not any(call.request.method == "POST" for call in respx.calls)
    with source.open("r+b") as writer:
        writer.write(b"released")


@respx.mock
async def test_stage_filename_comes_from_walked_path_not_second_gate(server, tmp_path, monkeypatch):
    from contextlib import contextmanager
    from divoid_mcp import contained_files
    source = tmp_path / "walked.md"; source.write_bytes(b"walked bytes")
    other = tmp_path / "swapped-in.md"; other.write_bytes(b"other bytes")
    original_open = contained_files.open_source
    original_gate = paths.gate
    gated = []

    def counting_gate(path):
        gated.append(path)
        return original_gate(path)

    @contextmanager
    def swap_after_open(path):
        with original_open(path) as (stream, walked):
            source.unlink()
            source.symlink_to(other)
            yield stream, walked

    monkeypatch.setattr(paths, "gate", counting_gate)
    monkeypatch.setattr(contained_files, "open_source", swap_after_open)
    descriptor = {"name": "walked.md", "contentType": "text/markdown", "size": 12,
                  "sha256": hashlib.sha256(b"walked bytes").hexdigest()}
    respx.put("http://divoid.test/teams/messages/key/file").mock(return_value=httpx.Response(200, json={**descriptor, "stage": "ready"}))
    result = await stage("teams/messages/key/file", str(source), None, None, "dummy")
    assert source.is_symlink()
    assert result == {"file": descriptor}
    assert len(gated) == 1


@respx.mock
async def test_stage_filename_comes_from_resolved_path_not_caller_spelling(server, tmp_path):
    real = tmp_path / "real.md"; real.write_bytes(b"real bytes")
    link = tmp_path / "link.md"; link.symlink_to(real)
    descriptor = {"name": "real.md", "contentType": "text/markdown", "size": 10,
                  "sha256": hashlib.sha256(b"real bytes").hexdigest()}
    respx.put("http://divoid.test/teams/messages/key/file").mock(return_value=httpx.Response(200, json={**descriptor, "stage": "ready"}))
    result = await stage("teams/messages/key/file", str(link), None, None, "dummy")
    assert link.is_symlink()
    assert result == {"file": descriptor}
