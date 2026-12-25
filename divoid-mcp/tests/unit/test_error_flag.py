"""A failed tool call reaches a real MCP client with the protocol's error flag, its data unchanged."""

from __future__ import annotations

import json

import httpx
import pytest
import respx
from mcp.shared.memory import create_connected_server_and_client_session
from mcp.types import CallToolResult

from divoid_mcp import http_client
from divoid_mcp.config import DivoidConfig
from divoid_mcp.strict_fastmcp import StrictFastMCP
from divoid_mcp.tools import register_tools

_BASE = "http://divoid.test"


@pytest.fixture
def server() -> StrictFastMCP:
    http_client.init(_BASE, "dummy-key")
    mcp_server = StrictFastMCP("divoid-mcp-test")
    mcp_server.config = DivoidConfig(  # type: ignore[attr-defined]
        base_url=_BASE, api_key="dummy-key", source="env"
    )
    register_tools(mcp_server)
    return mcp_server


async def _call(server: StrictFastMCP, tool: str, arguments: dict) -> CallToolResult:
    async with create_connected_server_and_client_session(server._mcp_server) as session:
        return await session.call_tool(tool, arguments)


def _assert_flagged_envelope(result: CallToolResult, code: str) -> None:
    data = result.structuredContent
    assert data["isError"] is True
    assert data["content"][0]["text"].startswith(f"{code}: ")
    assert [block.text for block in result.content] == [json.dumps(data, indent=2)]
    assert result.isError is True


@pytest.mark.parametrize(("status", "code"), [
    (401, "divoid_unauthorized"),
    (404, "node_not_found"),
    (400, "divoid_bad_request"),
    (500, "divoid_server_error"),
])
@respx.mock
async def test_call_tool_with_http_failure_sets_error_flag(server, status, code):
    respx.get(f"{_BASE}/nodes/5").mock(return_value=httpx.Response(status, json={}))

    result = await _call(server, "divoid_get_node", {"id": 5})

    _assert_flagged_envelope(result, code)


@respx.mock
async def test_call_tool_with_unreachable_backend_sets_error_flag(server):
    respx.get(f"{_BASE}/nodes/5").mock(side_effect=httpx.ConnectError("refused"))

    result = await _call(server, "divoid_get_node", {"id": 5})

    _assert_flagged_envelope(result, "divoid_unreachable")


@respx.mock
async def test_call_tool_with_refused_arguments_sets_error_flag(server):
    result = await _call(server, "divoid_create_task", {"name": "n"})

    _assert_flagged_envelope(result, "no_link_target")
    assert not respx.calls


@respx.mock
async def test_call_tool_with_partial_create_sets_error_flag_and_names_the_node(server):
    respx.post(f"{_BASE}/nodes").mock(return_value=httpx.Response(200, json={"id": 77}))
    respx.post(f"{_BASE}/nodes/77/content").mock(return_value=httpx.Response(500, json={}))

    result = await _call(
        server, "divoid_create_task", {"name": "n", "content": "b", "tasks_group_id": 9}
    )

    _assert_flagged_envelope(result, "partial_state")
    assert "Node #77 " in result.structuredContent["content"][0]["text"]


@respx.mock
async def test_call_tool_with_extra_error_fields_keeps_them(server):
    send_id = "8c1f3f57-9d7f-4a4e-9a36-0a2f3f8f0b11"
    respx.get(f"{_BASE}/slack/messages/{send_id}").mock(return_value=httpx.Response(
        429, json={"code": "send_rate_limited", "retryAfter": 30}
    ))

    result = await _call(server, "divoid_get_slack_send", {"send_id": send_id})

    _assert_flagged_envelope(result, "send_rate_limited")
    assert result.structuredContent["http_status"] == 429
    assert result.structuredContent["retryAfter"] == 30


@respx.mock
async def test_call_tool_with_successful_answer_leaves_it_unflagged_and_unchanged(server):
    send_id = "8c1f3f57-9d7f-4a4e-9a36-0a2f3f8f0b11"
    receipt = {"sendId": send_id, "state": "sent"}
    respx.get(f"{_BASE}/slack/messages/{send_id}").mock(
        return_value=httpx.Response(200, json=receipt)
    )

    result = await _call(server, "divoid_get_slack_send", {"send_id": send_id})

    assert result.isError is False
    assert result.structuredContent == receipt
    assert [block.text for block in result.content] == [json.dumps(receipt, indent=2)]
