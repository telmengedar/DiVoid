"""Slack files are staged before their send or reply, and received files are saved verified."""

import hashlib
import json

import httpx
import pytest
import respx
from mcp.server.fastmcp import FastMCP

from divoid_mcp import http_client, paths
from divoid_mcp.config import DivoidConfig
from divoid_mcp.tools import register_tools

_ID = "7c1a9e02-3b4d-4f6a-8e21-5d90ab4c7e13"
_API = "http://divoid.test"
_PAYLOAD = b"the quarterly numbers\n"
_DESCRIPTOR = {"name": "report.txt", "contentType": "text/plain", "size": len(_PAYLOAD),
               "sha256": hashlib.sha256(_PAYLOAD).hexdigest()}


@pytest.fixture
def server(tmp_path):
    paths.init({"DIVOID_MCP_FILE_ROOT": str(tmp_path)})
    http_client.init(_API, "dummy")
    server = FastMCP("slack-files")
    server.config = DivoidConfig(base_url=_API, api_key="dummy", source="env")
    register_tools(server)
    return server


@pytest.fixture
def source(tmp_path):
    path = tmp_path / "report.txt"
    path.write_bytes(_PAYLOAD)
    return str(path)


async def call(server, tool, arguments):
    return await server._tool_manager.call_tool(tool, arguments)


def stage_route(route, response=None):
    async def consume(request):
        assert _PAYLOAD in await request.aread()
        return response or httpx.Response(200, json=_DESCRIPTOR)

    return respx.put(f"{_API}/{route}").mock(side_effect=consume)


def send_arguments(source, **extra):
    return {"send_id": _ID, "target": {"conversationId": "C1"}, "format": "file",
            "file_path": source, **extra}


@respx.mock
async def test_file_send_stages_then_sends_the_descriptor(server, source):
    staged = stage_route(f"slack/messages/{_ID}/file")
    sent = respx.post(f"{_API}/slack/messages").mock(return_value=httpx.Response(200, json={"state": "sent"}))

    result = await call(server, "divoid_slack_send", send_arguments(source, body="here"))

    assert result == {"state": "sent"}
    assert staged.call_count == 1
    assert json.loads(sent.calls.last.request.content) == {
        "sendId": _ID, "target": {"conversationId": "C1"}, "body": "here", "format": "file",
        "file": _DESCRIPTOR,
    }


@respx.mock
async def test_repeated_file_send_reads_the_receipt_of_the_claimed_send(server, source):
    stage_route(f"slack/messages/{_ID}/file", httpx.Response(409, json={"code": "file_claimed"}))
    sent = respx.post(f"{_API}/slack/messages").mock(return_value=httpx.Response(200, json={"state": "sent"}))

    result = await call(server, "divoid_slack_send", send_arguments(source))

    assert result == {"state": "sent"}
    assert json.loads(sent.calls.last.request.content)["file"] == _DESCRIPTOR


@pytest.mark.parametrize("answer", [
    httpx.Response(409, json={"code": "send_conflict"}),
    httpx.Response(409, content=b"no json"),
    httpx.Response(403, json={"code": "send_forbidden"}),
])
@respx.mock
async def test_refused_staging_sends_nothing(server, source, answer):
    staged = stage_route(f"slack/messages/{_ID}/file", answer)
    sent = respx.post(f"{_API}/slack/messages")

    result = await call(server, "divoid_slack_send", send_arguments(source))

    assert staged.call_count == 1
    assert result["isError"]
    assert result["http_status"] == answer.status_code
    assert not sent.called


@pytest.mark.parametrize("arguments", [
    {"format": "file", "card": {"text": "t"}},
    {"format": "file", "mentions": [{"id": "U1", "name": "Ada"}]},
    {"format": "file", "file_path": None},
    {"format": "file", "send_id": "not-a-uuid"},
    {"format": "markdown", "body": "words"},
])
@respx.mock
async def test_unusable_file_arguments_never_request(server, source, arguments):
    result = await call(server, "divoid_slack_send", {**send_arguments(source), **arguments})

    assert result["isError"]
    assert not respx.calls


@respx.mock
async def test_file_reply_stages_under_the_message_and_replies(server, source):
    staged = stage_route(f"messages/7/replies/{_ID}/file")
    replied = respx.post(f"{_API}/messages/7/replies").mock(
        return_value=httpx.Response(200, json={"state": "sent", "transport": "slack"}))

    result = await call(server, "divoid_reply_message",
                        {"message_id": 7, "reply_id": _ID, "format": "file", "file_path": source})

    assert result["state"] == "sent"
    assert staged.call_count == 1
    assert json.loads(replied.calls.last.request.content) == {
        "replyId": _ID, "format": "file", "file": _DESCRIPTOR,
    }


@respx.mock
async def test_file_reply_on_busy_database_reports_repeatable(server, source):
    staged = stage_route(f"messages/7/replies/{_ID}/file")
    replied = respx.post(f"{_API}/messages/7/replies").mock(
        return_value=httpx.Response(503, json={"code": "database_busy", "text": "backend text"}))

    result = await call(server, "divoid_reply_message",
                        {"message_id": 7, "reply_id": _ID, "format": "file", "file_path": source})

    assert staged.called and replied.call_count == 1
    assert result["http_status"] == 503
    text = result["content"][0]["text"]
    assert text.startswith("divoid_database_busy: ")
    assert "can be repeated unchanged" in text
    assert "backend text" not in text
    assert "unknown" not in text


@pytest.mark.parametrize("status", [400, 502, 503])
@respx.mock
async def test_failed_file_reply_withholds_the_backend_body(server, source, status):
    stage_route(f"messages/7/replies/{_ID}/file")
    respx.post(f"{_API}/messages/7/replies").mock(
        return_value=httpx.Response(status, json={"code": "other", "text": "shown text", "detail": "hidden detail"}))

    result = await call(server, "divoid_reply_message",
                        {"message_id": 7, "reply_id": _ID, "format": "file", "file_path": source})

    text = result["content"][0]["text"]
    assert result["isError"]
    assert "hidden detail" not in text
    assert ("shown text" in text) == (status == 400)
    assert not text.startswith("divoid_database_busy: ")


@respx.mock
async def test_download_saves_the_verified_slack_file(server, tmp_path):
    destination = tmp_path / "saved.txt"
    route = respx.get(f"{_API}/messages/7/slack/attachments/1/content").mock(
        return_value=httpx.Response(200, stream=httpx.ByteStream(_PAYLOAD), headers={
            "content-length": str(len(_PAYLOAD)), "x-content-sha256": _DESCRIPTOR["sha256"],
            "content-type": "text/plain",
        }))

    result = await call(server, "divoid_slack_download_attachment",
                        {"message_id": 7, "index": 1, "path": str(destination)})

    assert result["success"]
    assert destination.read_bytes() == _PAYLOAD
    assert route.call_count == 1


@respx.mock
async def test_download_refused_by_the_server_saves_nothing(server, tmp_path):
    destination = tmp_path / "saved.txt"
    route = respx.get(f"{_API}/messages/7/slack/attachments/0/content").mock(
        return_value=httpx.Response(409, json={"code": "file_length_mismatch", "text": "short"}))

    result = await call(server, "divoid_slack_download_attachment",
                        {"message_id": 7, "index": 0, "path": str(destination)})

    assert route.call_count == 1
    assert result["isError"]
    assert not destination.exists()
