"""Teams registry tools preserve public metadata and standard paging without lookup."""

import httpx
import pytest
import respx
from mcp.server.fastmcp import FastMCP

from divoid_mcp import http_client
from divoid_mcp.config import DivoidConfig
from divoid_mcp.tools import register_tools


@pytest.fixture
def server():
    http_client.init("http://divoid.test", "dummy")
    server = FastMCP("teams")
    server.config = DivoidConfig(base_url="http://divoid.test", api_key="dummy", source="env")
    register_tools(server)
    return server


@pytest.mark.parametrize("resource,fields,row", [
    ("targets", {"conversationid", "type", "teamid", "teamname", "channelid", "channelname", "installed"},
     {"conversationId": "opaque", "teamName": None, "channelName": None, "installed": None}),
    ("people", {"userid", "aadobjectid", "displayname", "lastseen"},
     {"userId": "toni", "aadObjectId": None, "displayName": None, "lastSeen": "2026-12-04T00:00:00Z"}),
])
@respx.mock
async def test_teams_paging_and_public_projection(server, resource, fields, row):
    page = {"result": [row], "total": 3, "continue": 2}
    route = respx.get(f"http://divoid.test/teams/{resource}").mock(return_value=httpx.Response(200, json=page))
    result = await server._tool_manager.call_tool(f"divoid_teams_{resource}", {"count": 1, "continue_offset": 1})
    assert route.call_count == 1
    assert result == page
    params = route.calls[0].request.url.params
    assert params["count"] == "1"
    assert params["continue"] == "1"
    assert set(params.get_list("fields")) == fields
    assert len(respx.calls) == 1


@pytest.mark.parametrize("resource", ["targets", "people"])
@pytest.mark.parametrize("arguments", [{"count": 0}, {"count": -1}, {"continue_offset": -1}])
@respx.mock
async def test_invalid_paging_makes_no_request(server, resource, arguments):
    result = await server._tool_manager.call_tool(f"divoid_teams_{resource}", arguments)
    assert result["isError"]
    assert not respx.calls


@pytest.mark.parametrize("resource", ["targets", "people"])
@pytest.mark.parametrize("status", [401, 403, 404, 500, 503])
@respx.mock
async def test_teams_http_errors_never_retry(server, resource, status):
    route = respx.get(f"http://divoid.test/teams/{resource}").mock(return_value=httpx.Response(status, json={"error": "unavailable"}))
    result = await server._tool_manager.call_tool(f"divoid_teams_{resource}", {})
    assert route.call_count == 1
    assert result["isError"]


@pytest.mark.parametrize("resource", ["targets", "people"])
@respx.mock
async def test_teams_unreachable_is_safely_mapped(server, resource):
    route = respx.get(f"http://divoid.test/teams/{resource}").mock(side_effect=httpx.ConnectError("offline"))
    result = await server._tool_manager.call_tool(f"divoid_teams_{resource}", {})
    assert route.call_count == 1
    assert result["isError"]


@respx.mock
async def test_list_messages_teams_projection(server):
    teams = {"conversationId": "opaque", "from": {"id": "toni", "name": None}, "mentions": [{"id": "person", "text": "<at>literal</at>"}]}
    page = {"result": [{"id": 7}, {"id": 8}], "total": 2, "continue": None}
    route = respx.get("http://divoid.test/messages").mock(return_value=httpx.Response(200, json=page))
    respx.get("http://divoid.test/slack/inbox-messages").mock(return_value=httpx.Response(404))
    records = respx.get("http://divoid.test/teams/inbox-messages").mock(
        return_value=httpx.Response(200, json={"result": [{"messageId": 7, "teams": teams}], "total": 1}))
    result = await server._tool_manager.call_tool("divoid_list_messages", {})
    assert route.call_count == 1
    assert records.call_count == 1
    assert "teams" not in route.calls[0].request.url.params.get_list("fields")
    assert result == {"result": [{"id": 7, "replyTransport": "teams", "teams": teams}, {"id": 8}], "total": 2, "continue": None}
    assert len(respx.calls) == 3
