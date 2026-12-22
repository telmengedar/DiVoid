"""Free Slack sends and lists pass saved keys and server answers through unchanged."""

import json

import httpx
import pytest
import respx
from mcp.server.fastmcp import FastMCP

from divoid_mcp import http_client
from divoid_mcp.config import DivoidConfig
from divoid_mcp.tools import register_tools

_ID = "7c1a9e02-3b4d-4f6a-8e21-5d90ab4c7e13"
_SENDS = "http://divoid.test/slack/messages"


@pytest.fixture
def server():
    http_client.init("http://divoid.test", "dummy")
    server = FastMCP("slack-send")
    server.config = DivoidConfig(base_url="http://divoid.test", api_key="dummy", source="env")
    register_tools(server)
    return server


async def call(server, tool, arguments):
    return await server._tool_manager.call_tool(tool, arguments)


@respx.mock
async def test_send_posts_the_saved_request(server):
    receipt = {"sendId": _ID, "state": "sent"}
    route = respx.post(_SENDS).mock(return_value=httpx.Response(200, json=receipt))
    mentions = [{"id": "U1", "name": "Ada"}]

    result = await call(server, "divoid_slack_send", {
        "send_id": _ID, "target": {"userId": "U1"}, "body": "<at>Ada</at>", "mentions": mentions,
    })

    assert result == receipt
    assert json.loads(route.calls.last.request.content) == {
        "sendId": _ID, "target": {"userId": "U1"}, "body": "<at>Ada</at>", "mentions": mentions,
    }


@respx.mock
async def test_send_posts_blocks_without_a_body(server):
    route = respx.post(_SENDS).mock(return_value=httpx.Response(200, json={"state": "sent"}))
    card = {"blocks": [{"type": "divider"}], "text": "decide"}

    await call(server, "divoid_slack_send", {
        "send_id": _ID, "target": {"conversationId": "C1"}, "format": "blockKit", "card": card,
    })

    assert json.loads(route.calls.last.request.content) == {
        "sendId": _ID, "target": {"conversationId": "C1"}, "format": "blockKit", "card": card,
    }


@respx.mock
async def test_receipt_is_read_without_sending(server):
    respx.get(f"{_SENDS}/{_ID}").mock(return_value=httpx.Response(200, json={"state": "unknown"}))

    result = await call(server, "divoid_get_slack_send", {"send_id": _ID})

    assert result == {"state": "unknown"}
    assert len(respx.calls) == 1


@pytest.mark.parametrize("send_id", ["", "once", "00000000-0000-0000-0000-000000000000"])
@pytest.mark.parametrize("tool", ["divoid_slack_send", "divoid_get_slack_send"])
@respx.mock
async def test_unusable_send_id_never_requests(server, tool, send_id):
    arguments = {"send_id": send_id}
    if tool == "divoid_slack_send":
        arguments.update(target={"conversationId": "C1"}, body="news")

    result = await call(server, tool, arguments)

    assert result["isError"]
    assert "invalid_send_id" in str(result)
    assert not respx.calls


@pytest.mark.parametrize("code", [
    "invalid-body", "mention-mismatch", "send_forbidden", "send_not_found", "send_conflict",
    "send_in_progress", "send_outcome_unknown", "send_failed", "send_rate_limited",
    "send_unavailable",
])
@respx.mock
async def test_refusal_is_reported_under_the_server_code(server, code):
    respx.post(_SENDS).mock(return_value=httpx.Response(409, json={"code": code, "text": "no"}))

    result = await call(server, "divoid_slack_send",
                        {"send_id": _ID, "target": {"conversationId": "C1"}, "body": "news"})

    assert result["content"][0]["text"].startswith(f"{code}: ")


@respx.mock
async def test_unopened_conversation_asks_for_no_receipt(server):
    respx.post(_SENDS).mock(return_value=httpx.Response(502, json={
        "code": "send_unavailable", "text": "Repeat it with the same sendId.",
    }))

    result = await call(server, "divoid_slack_send",
                        {"send_id": _ID, "target": {"userId": "U1"}, "body": "news"})

    message = result["content"][0]["text"]
    assert message.startswith("send_unavailable: ")
    assert "same sendId" in message
    assert "receipt" not in message
    assert "do not retry" not in message


@respx.mock
async def test_missing_receipt_is_explained_as_a_send(server):
    respx.get(f"{_SENDS}/{_ID}").mock(return_value=httpx.Response(404, json={
        "code": "send_not_found", "text": "No receipt exists.",
    }))

    result = await call(server, "divoid_get_slack_send", {"send_id": _ID})

    message = result["content"][0]["text"]
    assert message.startswith("send_not_found: ")
    assert "node" not in message
    assert "same send_id" in message
    assert result["http_status"] == 404


@pytest.mark.parametrize("upstream,kept", [("ratelimited", "ratelimited"), ("x" * 129, None)])
@respx.mock
async def test_refusal_carries_slack_details(server, upstream, kept):
    respx.post(_SENDS).mock(return_value=httpx.Response(429, json={
        "code": "send_rate_limited", "text": "wait", "slackCode": upstream, "retryAfter": 30,
    }))

    result = await call(server, "divoid_slack_send",
                        {"send_id": _ID, "target": {"conversationId": "C1"}, "body": "news"})

    assert result["isError"]
    assert "send_rate_limited" in str(result["content"])
    assert (result["http_status"], result.get("slackCode"), result["retryAfter"]) == (
        429, kept, 30)


@respx.mock
async def test_refused_text_names_the_part_to_rewrite(server):
    respx.post(_SENDS).mock(return_value=httpx.Response(400, json={
        "code": "mention-mismatch", "text": "Nothing was sent.", "refusedText": "@here",
    }))

    result = await call(server, "divoid_slack_send",
                        {"send_id": _ID, "target": {"conversationId": "C1"}, "body": "@here"})

    assert result["refusedText"] == "@here"
    assert "Refused part of the text: @here Rewrite it" in str(result["content"])


@pytest.mark.parametrize("failure", [httpx.ConnectError("offline"), httpx.Response(502)])
@respx.mock
async def test_unconfirmed_send_forbids_a_new_key(server, failure):
    route = respx.post(_SENDS)
    if isinstance(failure, httpx.Response):
        route.mock(return_value=failure)
    else:
        route.mock(side_effect=failure)

    result = await call(server, "divoid_slack_send",
                        {"send_id": _ID, "target": {"conversationId": "C1"}, "body": "news"})

    assert result["isError"]
    assert "Inspect the saved" in str(result["content"])
    assert route.call_count == 1


@pytest.mark.parametrize("resource", ["targets", "people"])
@respx.mock
async def test_list_passes_count_and_cursor(server, resource):
    page = {"result": [], "continue": "next"}
    route = respx.get(url__startswith=f"http://divoid.test/slack/{resource}").mock(
        return_value=httpx.Response(200, json=page))

    result = await call(server, f"divoid_slack_{resource}",
                        {"count": 7, "continue_cursor": "abc+/="})

    assert result == page
    assert dict(route.calls.last.request.url.params) == {"count": "7", "continue": "abc+/="}


@pytest.mark.parametrize("resource", ["targets", "people"])
@respx.mock
async def test_refused_list_is_reported_as_error(server, resource):
    respx.get(url__startswith=f"http://divoid.test/slack/{resource}").mock(
        return_value=httpx.Response(403))

    result = await call(server, f"divoid_slack_{resource}", {})

    assert result["isError"]


@pytest.mark.parametrize("count", [0, -1, True])
@respx.mock
async def test_invalid_count_never_requests(server, count):
    from divoid_mcp.tools.slack_directory import _execute

    result = await _execute("targets", count, None, server.config)

    assert result["isError"]
    assert not respx.calls


@pytest.mark.parametrize("tool,teams", [
    ("divoid_slack_send", "divoid_teams_send"),
    ("divoid_slack_targets", "divoid_teams_targets"),
    ("divoid_slack_people", "divoid_teams_people"),
    ("divoid_get_slack_send", "divoid_get_teams_send"),
])
async def test_description_separates_the_tool_from_teams(server, tool, teams):
    descriptions = {entry.name: entry.description for entry in await server.list_tools()}

    assert teams in descriptions[tool]
