"""divoid_list_messages lists core fields and merges the channel inbox records under their keys."""

from __future__ import annotations

import httpx
import pytest
import respx
from mcp.server.fastmcp import FastMCP

from divoid_mcp import http_client
from divoid_mcp.config import DivoidConfig
from divoid_mcp.tools import register_tools

_TEAMS = {"conversationId": "opaque", "from": {"id": "toni"}}


@pytest.fixture
def server():
    http_client.init("http://divoid.test", "dummy")
    server = FastMCP("list-messages")
    server.config = DivoidConfig(base_url="http://divoid.test", api_key="dummy", source="env")
    register_tools(server)
    return server


def _page(*ids: int) -> dict:
    return {"result": [{"id": i, "authorId": 0, "subject": f"s{i}"} for i in ids], "total": len(ids), "continue": None}


@respx.mock
async def test_list_messages_enriches_teams_fields(server):
    route = respx.get("http://divoid.test/messages").mock(return_value=httpx.Response(200, json=_page(7, 8)))
    respx.get("http://divoid.test/slack/inbox-messages").mock(return_value=httpx.Response(404))
    records = respx.get("http://divoid.test/teams/inbox-messages").mock(return_value=httpx.Response(200, json={
        "result": [{"messageId": 7, "externalAuthorDisplayName": "Toni", "teams": _TEAMS}], "total": 1,
    }))

    result = await server._tool_manager.call_tool("divoid_list_messages", {})

    assert route.call_count == 1
    assert set(route.calls[0].request.url.params.get_list("fields")) == {
        "id", "authorid", "recipientid", "subject", "body", "createdat",
    }
    assert records.call_count == 1
    assert records.calls[0].request.url.params["messageId"] == "7,8"
    assert result == {
        "result": [
            {"id": 7, "authorId": 0, "subject": "s7", "replyTransport": "teams",
             "externalAuthorDisplayName": "Toni", "teams": _TEAMS},
            {"id": 8, "authorId": 0, "subject": "s8"},
        ],
        "total": 2,
        "continue": None,
    }


@respx.mock
async def test_list_messages_module_absent_returns_core_fields(server):
    respx.get("http://divoid.test/messages").mock(return_value=httpx.Response(200, json=_page(7, 8)))
    respx.get("http://divoid.test/slack/inbox-messages").mock(return_value=httpx.Response(404))
    records = respx.get("http://divoid.test/teams/inbox-messages").mock(return_value=httpx.Response(404))

    result = await server._tool_manager.call_tool("divoid_list_messages", {})

    assert records.call_count == 1
    assert "isError" not in result
    assert result == _page(7, 8)


@respx.mock
async def test_list_messages_empty_page_makes_no_teams_request(server):
    route = respx.get("http://divoid.test/messages").mock(return_value=httpx.Response(200, json=_page()))

    result = await server._tool_manager.call_tool("divoid_list_messages", {})

    assert route.call_count == 1
    assert result == _page()
    assert len(respx.calls) == 1


@pytest.mark.parametrize("status", [400, 401, 403, 500])
@respx.mock
async def test_list_messages_teams_failure_reports_error(server, status):
    respx.get("http://divoid.test/messages").mock(return_value=httpx.Response(200, json=_page(7)))
    respx.get("http://divoid.test/slack/inbox-messages").mock(return_value=httpx.Response(404))
    records = respx.get("http://divoid.test/teams/inbox-messages").mock(
        return_value=httpx.Response(status, json={"error": "unavailable"}))

    result = await server._tool_manager.call_tool("divoid_list_messages", {})

    assert records.call_count == 1
    assert result["isError"]


@respx.mock
async def test_list_messages_teams_unreachable_reports_error(server):
    respx.get("http://divoid.test/messages").mock(return_value=httpx.Response(200, json=_page(7)))
    respx.get("http://divoid.test/slack/inbox-messages").mock(return_value=httpx.Response(404))
    records = respx.get("http://divoid.test/teams/inbox-messages").mock(side_effect=httpx.ConnectError("offline"))

    result = await server._tool_manager.call_tool("divoid_list_messages", {})

    assert records.call_count == 1
    assert result["isError"]


_SLACK = {"conversationId": "C1", "senderId": "U1", "kind": "message", "replyable": True}


@pytest.mark.parametrize("teams_status", [200, 404])
@respx.mock
async def test_list_messages_enriches_slack_fields(server, teams_status):
    respx.get("http://divoid.test/messages").mock(return_value=httpx.Response(200, json=_page(7, 8)))
    respx.get("http://divoid.test/teams/inbox-messages").mock(
        return_value=httpx.Response(teams_status, json={"result": [], "total": 0}))
    records = respx.get("http://divoid.test/slack/inbox-messages").mock(return_value=httpx.Response(200, json={
        "result": [{"messageId": 8, "externalAuthorDisplayName": "Ada", "slack": _SLACK}], "total": 1,
    }))

    result = await server._tool_manager.call_tool("divoid_list_messages", {})

    assert records.call_count == 1
    assert records.calls[0].request.url.params["messageId"] == "7,8"
    assert result["result"] == [
        {"id": 7, "authorId": 0, "subject": "s7"},
        {"id": 8, "authorId": 0, "subject": "s8", "replyTransport": "slack",
         "externalAuthorDisplayName": "Ada", "slack": _SLACK},
    ]


@pytest.mark.parametrize("status", [400, 401, 403, 500])
@respx.mock
async def test_list_messages_slack_failure_reports_error(server, status):
    respx.get("http://divoid.test/messages").mock(return_value=httpx.Response(200, json=_page(7)))
    respx.get("http://divoid.test/teams/inbox-messages").mock(return_value=httpx.Response(404))
    records = respx.get("http://divoid.test/slack/inbox-messages").mock(
        return_value=httpx.Response(status, json={"error": "unavailable"}))

    result = await server._tool_manager.call_tool("divoid_list_messages", {})

    assert records.call_count == 1
    assert result["isError"]
