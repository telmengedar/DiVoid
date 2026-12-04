"""Proactive send tools preserve saved keys and uncertain outcome semantics."""
import json
from uuid import uuid4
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
    server = FastMCP("send")
    server.config = DivoidConfig(base_url="http://divoid.test", api_key="dummy", source="env")
    register_tools(server)
    return server

def arguments():
    return {"send_id": str(uuid4()), "target": {"conversationId": "opaque"}, "format": "markdown", "text": "<at>Toni</at>",
            "mentions": [{"id": "29:toni", "name": "Toni"}], "thread_root_activity_id": "root"}

@respx.mock
async def test_teams_send_validation_post_and_receipt(server):
    args = arguments()
    receipt = {"sendId": args["send_id"], "state": "sent", "outboundActivityId": "activity"}
    route = respx.post("http://divoid.test/teams/messages").mock(return_value=httpx.Response(200, json=receipt))
    assert await server._tool_manager.call_tool("divoid_teams_send", args) == receipt
    assert route.call_count == 1
    assert json.loads(route.calls[0].request.content) == {"sendId": args["send_id"], "target": args["target"],
        "format": "markdown", "text": args["text"], "mentions": args["mentions"], "threadRootActivityId": "root"}

@pytest.mark.parametrize("change", [{"send_id": "invalid"}, {"send_id": "00000000-0000-0000-0000-000000000000"},
    {"target": {}}, {"target": {"conversationId": "c", "userId": "u"}}, {"text": " "}, {"format": "html"},
    {"format": "adaptiveCard", "text": None}])
@respx.mock
async def test_invalid_send_makes_no_request(server, change):
    args = arguments(); args.update(change)
    assert (await server._tool_manager.call_tool("divoid_teams_send", args))["isError"]
    assert not respx.calls

@respx.mock
async def test_get_teams_send_never_posts(server):
    key = str(uuid4()); receipt = {"sendId": key, "state": "unknown"}
    route = respx.get(f"http://divoid.test/teams/messages/{key}").mock(return_value=httpx.Response(200, json=receipt))
    assert await server._tool_manager.call_tool("divoid_get_teams_send", {"send_id": key}) == receipt
    assert route.call_count == 1
    assert len(respx.calls) == 1
    assert not route.calls[0].request.content

@pytest.mark.parametrize("status,code", [(400, "mention-mismatch"), (404, "target-unknown"), (409, "send-outcome-unknown"), (502, "teams-rejected")])
@respx.mock
async def test_safe_server_codes_and_native_metadata_are_preserved(server, status, code):
    route = respx.post("http://divoid.test/teams/messages").mock(return_value=httpx.Response(status,
        json={"code": code, "text": "Safe failure", "teamsStatus": 413, "teamsCode": "MessageSizeTooBig"}))
    result = await server._tool_manager.call_tool("divoid_teams_send", arguments())
    assert result["isError"] and code in str(result["content"])
    assert result["http_status"] == status
    assert result["teamsStatus"] == 413 and result["teamsCode"] == "MessageSizeTooBig"
    assert route.call_count == 1

@respx.mock
async def test_send_timeout_requires_saved_receipt_without_retry(server):
    route = respx.post("http://divoid.test/teams/messages").mock(side_effect=httpx.ReadTimeout("uncertain"))
    result = await server._tool_manager.call_tool("divoid_teams_send", arguments())
    assert result["isError"] and "Inspect the saved" in str(result["content"])
    assert "retry automatically" in str(result["content"])
    assert route.call_count == 1
