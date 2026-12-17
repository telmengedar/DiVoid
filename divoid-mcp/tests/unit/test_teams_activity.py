"""Retained Teams reads keep original-recipient scope and return supplied content."""

import httpx
import pytest
import respx
from mcp.server.fastmcp import FastMCP

from divoid_mcp import http_client
from divoid_mcp.config import DivoidConfig
from divoid_mcp.tools import register_tools
from divoid_mcp.tools.teams_activity import _execute


@pytest.fixture
def server():
    http_client.init("http://divoid.test", "dummy")
    server = FastMCP("teams-activity")
    server.config = DivoidConfig(base_url="http://divoid.test", api_key="dummy", source="env")
    register_tools(server)
    return server


@pytest.mark.parametrize("tool,suffix,args,payload", [
    ("divoid_teams_get_activity", "activity", {"message_id": 7},
     {"messageId": 7, "activityType": "future", "replyable": False, "activity": {"future": ["😂", {"x": 1}]},
      "attachments": [{"captureDiagnostics": {"personalConversation": True, "nonemptyTempauth": None, "attempts": None}}],
      "omissions": [{"path": "/serviceUrl", "reason": "private-route", "replacement": "withheld"}]}),
    ("divoid_teams_get_attachment", "attachments/1", {"message_id": 7, "index": 1},
     {"index": 1, "name": "ready.zip", "contentType": "image/*", "availability": "not-captured",
      "captureDiagnostics": {"personalConversation": True, "nonemptyTempauth": False, "attempts": 0}}),
])
@respx.mock
async def test_registered_tools_return_safe_server_content_without_transformation(server, tool, suffix, args, payload):
    route = respx.get(f"http://divoid.test/messages/7/teams/{suffix}").mock(return_value=httpx.Response(200, json=payload))
    assert await server._tool_manager.call_tool(tool, args) == payload
    assert route.call_count == 1
    assert len(respx.calls) == 1
    assert not route.calls[0].request.url.params


@pytest.mark.parametrize("message_id,index", [(0, None), (-1, None), (True, None), (7, -1), (7, True)])
@respx.mock
async def test_invalid_local_identifiers_never_request(server, message_id, index):
    result = await _execute(message_id, index, server.config)
    assert result["isError"]
    assert not respx.calls


@pytest.mark.parametrize("status", [401, 403, 404, 500, 503])
@respx.mock
async def test_errors_are_one_read_without_retry_or_fallback(server, status):
    route = respx.get("http://divoid.test/messages/7/teams/activity").mock(return_value=httpx.Response(status, json={"error": "unavailable"}))
    result = await server._tool_manager.call_tool("divoid_teams_get_activity", {"message_id": 7})
    assert result["isError"]
    assert route.call_count == 1
    assert len(respx.calls) == 1


@respx.mock
async def test_unreachable_read_is_mapped_without_retry(server):
    route = respx.get("http://divoid.test/messages/7/teams/activity").mock(side_effect=httpx.ConnectError("offline"))
    result = await server._tool_manager.call_tool("divoid_teams_get_activity", {"message_id": 7})
    assert result["isError"]
    assert route.call_count == 1
