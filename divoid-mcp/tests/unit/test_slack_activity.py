"""Retained Slack reads keep original-recipient scope and return supplied content."""

import httpx
import pytest
import respx
from mcp.server.fastmcp import FastMCP

from divoid_mcp import http_client
from divoid_mcp.config import DivoidConfig
from divoid_mcp.tools import register_tools
from divoid_mcp.tools.slack_activity import _execute

_ACTIVITY = "http://divoid.test/messages/7/slack/activity"


@pytest.fixture
def server():
    http_client.init("http://divoid.test", "dummy")
    server = FastMCP("slack-activity")
    server.config = DivoidConfig(base_url="http://divoid.test", api_key="dummy", source="env")
    register_tools(server)
    return server


@respx.mock
async def test_registered_tool_returns_server_content_without_transformation(server):
    payload = {"messageId": 7, "untrusted": True, "attachments": [{"id": "F1", "name": "a.txt"}]}
    route = respx.get(_ACTIVITY).mock(return_value=httpx.Response(200, json=payload))
    result = await server._tool_manager.call_tool("divoid_slack_get_activity", {"message_id": 7})
    assert result == payload
    assert route.call_count == 1
    assert len(respx.calls) == 1


@pytest.mark.parametrize("message_id", [0, -1, True])
@respx.mock
async def test_invalid_message_id_never_requests(server, message_id):
    result = await _execute(message_id, server.config)
    assert result["isError"]
    assert not respx.calls


@respx.mock
async def test_refusal_is_reported_as_error(server):
    route = respx.get(_ACTIVITY).mock(return_value=httpx.Response(404))
    result = await _execute(7, server.config)
    assert result["isError"]
    assert route.call_count == 1


@respx.mock
async def test_unreachable_is_reported_as_error(server):
    respx.get(_ACTIVITY).mock(side_effect=httpx.ConnectError("offline"))
    result = await _execute(7, server.config)
    assert result["isError"]
