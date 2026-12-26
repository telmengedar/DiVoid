"""No tool answer leaves the server as a line the client would drop the connection over.

Requests run through the SDK's real stdio transport over in-memory streams, so the measured
bytes are the ones written to stdout; the backend is mocked."""

from __future__ import annotations

import asyncio
import io
import json

import anyio
import httpx
import pytest
import respx
from mcp.server.stdio import stdio_server

from divoid_mcp import http_client, message_limit
from divoid_mcp.config import DivoidConfig
from divoid_mcp.strict_fastmcp import StrictFastMCP
from divoid_mcp.tools import register_tools

_BASE = "http://divoid.test"
_CLIENT_LINE_LIMIT = 16_000_000
_HUGE = "x" * 9_000_000


@pytest.fixture
def server() -> StrictFastMCP:
    http_client.init(_BASE, "dummy-key")
    mcp_server = StrictFastMCP("divoid-mcp-test")
    mcp_server.config = DivoidConfig(  # type: ignore[attr-defined]
        base_url=_BASE, api_key="dummy-key", source="env"
    )
    register_tools(mcp_server)
    return mcp_server


def _mock_status_read(mock: respx.MockRouter) -> None:
    mock.get(f"{_BASE}/nodes", params__contains={"id": "1"}).respond(
        200, json={"result": [{"id": 1}], "total": 1}
    )


async def _call_over_stdio(
    server: StrictFastMCP, tool: str, arguments: dict, request_id: int | str = 2
) -> bytes:
    """Returns the newline-terminated line written to stdout for one tools/call."""
    requests = [
        {"jsonrpc": "2.0", "id": 1, "method": "initialize", "params": {
            "protocolVersion": "2025-06-18", "capabilities": {},
            "clientInfo": {"name": "test", "version": "0"}}},
        {"jsonrpc": "2.0", "method": "notifications/initialized"},
        {"jsonrpc": "2.0", "id": request_id, "method": "tools/call",
         "params": {"name": tool, "arguments": arguments}},
    ]
    raw = io.BytesIO()
    stdout = io.TextIOWrapper(raw, encoding="utf-8")
    answered = asyncio.Event()

    async def stdin():
        for request in requests:
            yield json.dumps(request) + "\n"
        await answered.wait()

    class Stdout:
        async def write(self, text: str) -> None:
            stdout.write(text)

        async def flush(self) -> None:
            stdout.flush()
            if raw.getvalue().count(b"\n") >= 2:
                answered.set()

    lowlevel = server._mcp_server
    with anyio.fail_after(60):
        async with stdio_server(stdin=stdin(), stdout=Stdout()) as (read, write):
            await lowlevel.run(read, write, lowlevel.create_initialization_options())

    lines = raw.getvalue().splitlines(keepends=True)
    assert len(lines) == 2
    return lines[1]


def _result(line: bytes) -> dict:
    return json.loads(line)["result"]


def _page(row: dict, rows: int = 1) -> httpx.Response:
    return httpx.Response(200, json={"result": [row] * rows, "total": rows})


_OVERSIZED_READS = [
    ("divoid_list", {"include_content": True, "count": 500},
     _page({"id": 1, "content": "y" * 20_000}, rows=500), "continue_cursor"),
    ("divoid_search", {"query": "q", "include_content": True},
     _page({"id": 1, "content": _HUGE}), "include_content"),
    ("divoid_get_content", {"id": 1},
     httpx.Response(200, content=_HUGE.encode(), headers={"content-type": "text/plain"}),
     "divoid_download_content"),
    ("divoid_get_content", {"id": 1, "with_line_numbers": True},
     httpx.Response(200, content=b"\n" * 2_000_000, headers={"content-type": "text/plain"}),
     "divoid_download_content"),
    ("divoid_get_node", {"id": 1},
     httpx.Response(200, json={"id": 1, "substance": _HUGE}), "divoid_list"),
    ("divoid_get_links", {"ids": [1]},
     _page({"sourceId": 1, "targetId": 2, "context": _HUGE}), "continue_cursor"),
    ("divoid_list_messages", {},
     _page({"id": 1, "body": _HUGE}), "continue_offset"),
    ("divoid_teams_targets", {}, _page({"name": _HUGE}), "continue_offset"),
    ("divoid_teams_people", {}, _page({"name": _HUGE}), "continue_offset"),
    ("divoid_slack_targets", {}, _page({"name": _HUGE}), "continue_cursor"),
    ("divoid_slack_people", {}, _page({"name": _HUGE}), "continue_cursor"),
    ("divoid_get_slack_send", {"send_id": "7d6f1c1e-1111-4222-8333-444455556666"},
     httpx.Response(200, json={"slackCode": _HUGE}), "no paging"),
    ("divoid_list_node_hooks", {}, httpx.Response(200, json=[{"tag": _HUGE}]), "node_id"),
    ("divoid_slack_get_activity", {"message_id": 1},
     httpx.Response(200, json={"text": _HUGE}), "no paging"),
    ("divoid_teams_get_activity", {"message_id": 1},
     httpx.Response(200, json={"text": _HUGE}), "no paging"),
]


@pytest.mark.parametrize(
    ("tool", "arguments", "response", "advice"),
    _OVERSIZED_READS,
    ids=[case[0] for case in _OVERSIZED_READS],
)
async def test_oversized_answer_is_replaced_by_advice_within_the_client_limit(
    server: StrictFastMCP, tool: str, arguments: dict, response: httpx.Response, advice: str
) -> None:
    with respx.mock(assert_all_called=False) as mock:
        mock.route(path__regex=r"/(teams|slack)/inbox-messages").mock(
            return_value=httpx.Response(404)
        )
        _mock_status_read(mock)
        mock.route().mock(return_value=response)
        line = await _call_over_stdio(server, tool, arguments)

    assert len(line) < _CLIENT_LINE_LIMIT
    result = _result(line)
    assert result["isError"] is True
    text = result["content"][0]["text"]
    assert text.startswith(f"result_too_large: the answer of {tool} ")
    assert advice in text


async def test_oversized_answer_of_a_changing_tool_says_not_to_repeat_it(
    server: StrictFastMCP,
) -> None:
    with respx.mock(assert_all_called=False) as mock:
        route = mock.patch(f"{_BASE}/nodes/1").mock(
            return_value=httpx.Response(200, json={"id": 1, "substance": _HUGE})
        )
        line = await _call_over_stdio(server, "divoid_set_status", {"id": 1, "status": "open"})

    assert route.call_count == 1
    assert len(line) < _CLIENT_LINE_LIMIT
    assert "Do not repeat it" in _result(line)["content"][0]["text"]


@pytest.mark.parametrize(
    ("tool", "arguments"),
    [
        ("divoid_get_node", {"id": "x" * 17_000_000}),
        ("divoid_" + "x" * 17_000_000, {}),
        ("divoid_get_node", {"id": 1, "k" * 17_000_000: 1}),
    ],
    ids=["invalid-argument", "unknown-tool", "unknown-parameter"],
)
async def test_oversized_error_text_is_bounded_too(
    server: StrictFastMCP, tool: str, arguments: dict
) -> None:
    line = await _call_over_stdio(server, tool, arguments)

    assert len(line) < _CLIENT_LINE_LIMIT


async def test_limit_is_exact_on_the_serialized_line(
    server: StrictFastMCP, monkeypatch: pytest.MonkeyPatch
) -> None:
    body = {"id": 1, "name": "umlaut ä, emoji \U0001F600, quote \" and \\ " * 200}
    with respx.mock(assert_all_called=False) as mock:
        mock.route().mock(return_value=httpx.Response(200, json=body))
        unbounded = await _call_over_stdio(server, "divoid_get_node", {"id": 1})

        monkeypatch.setattr(message_limit, "MAX_MESSAGE_BYTES", len(unbounded))
        at_limit = await _call_over_stdio(server, "divoid_get_node", {"id": 1})

        monkeypatch.setattr(message_limit, "MAX_MESSAGE_BYTES", len(unbounded) - 1)
        over_limit = await _call_over_stdio(server, "divoid_get_node", {"id": 1})

    assert at_limit == unbounded
    assert _result(over_limit)["isError"] is True


@pytest.mark.parametrize(
    ("unbounded_size", "is_sent"),
    [(15_000_000, True), (_CLIENT_LINE_LIMIT, False)],
    ids=["fits", "at-client-limit"],
)
async def test_shipped_limit_on_a_line_of_exact_size(
    server: StrictFastMCP, monkeypatch: pytest.MonkeyPatch, unbounded_size: int, is_sent: bool
) -> None:
    content = b"z" * ((unbounded_size - 1000) // 2)
    call = (server, "divoid_get_content", {"id": 1})
    with respx.mock(assert_all_called=False) as mock:
        _mock_status_read(mock)
        mock.route().mock(return_value=httpx.Response(
            200, content=content, headers={"content-type": "text/plain"}
        ))
        with monkeypatch.context() as unlimited:
            unlimited.setattr(message_limit, "MAX_MESSAGE_BYTES", 10**9)
            short = await _call_over_stdio(*call, request_id="r")
            request_id = "r" * (1 + unbounded_size - len(short))
            unbounded = await _call_over_stdio(*call, request_id=request_id)

        line = await _call_over_stdio(*call, request_id=request_id)

    assert len(unbounded) == unbounded_size
    assert (line == unbounded) is is_sent
    assert ("isError" in _result(line) and _result(line)["isError"]) is not is_sent


async def test_large_answer_that_fits_is_sent_whole(server: StrictFastMCP) -> None:
    content = "z" * 7_000_000
    with respx.mock(assert_all_called=False) as mock:
        _mock_status_read(mock)
        mock.route().mock(return_value=httpx.Response(
            200, content=content.encode(), headers={"content-type": "text/plain"}
        ))
        line = await _call_over_stdio(server, "divoid_get_content", {"id": 1})

    assert 14_000_000 < len(line) <= message_limit.MAX_MESSAGE_BYTES
    assert _result(line)["structuredContent"]["content"] == content


_CHANGING_TOOLS = (
    "divoid_create_documentation",
    "divoid_create_enrollment",
    "divoid_create_node",
    "divoid_create_session_log",
    "divoid_create_task",
    "divoid_delete_message",
    "divoid_delete_node",
    "divoid_delete_node_hook",
    "divoid_download_content",
    "divoid_edit_content",
    "divoid_link_nodes",
    "divoid_patch_link",
    "divoid_patch_node",
    "divoid_register_node_hook",
    "divoid_reply_message",
    "divoid_slack_download_attachment",
    "divoid_send_message",
    "divoid_set_content",
    "divoid_set_status",
    "divoid_slack_send",
    "divoid_teams_download_attachment",
    "divoid_teams_send",
    "divoid_unlink_nodes",
)

_READ_ADVICE = {
    "divoid_list": (
        "continue_cursor", "include_content", "include_links", "include_link_details",
        "fields", "divoid_get_content(id)", "divoid_download_content(node_id, path)",
    ),
    "divoid_search": (
        "smaller count", "include_content", "include_links", "include_link_details",
        "divoid_get_content(id)", "divoid_download_content(node_id, path)",
    ),
    "divoid_get_content": ("divoid_download_content(node_id, path)",),
    "divoid_get_node": ('divoid_list(id=[<id>], fields=["id","type","name","status"])',),
    "divoid_get_links": ("smaller count", "continue_cursor", "fewer ids"),
    "divoid_list_messages": ("smaller count", "continue_offset"),
    "divoid_list_node_hooks": ("node_id", "user_id"),
    "divoid_teams_targets": ("smaller count", "continue_offset"),
    "divoid_teams_people": ("smaller count", "continue_offset"),
    "divoid_resolve_user": ("no paging",),
    "divoid_get_message_reply": ("no paging",),
    "divoid_get_teams_send": ("no paging",),
    "divoid_teams_get_activity": ("no paging",),
    "divoid_teams_get_attachment": ("no paging",),
    "divoid_slack_get_activity": ("no paging",),
    "divoid_slack_targets": ("smaller count", "continue_cursor"),
    "divoid_slack_people": ("smaller count", "continue_cursor"),
    "divoid_get_slack_send": ("no paging",),
}


def _advice(tool: str) -> str:
    return message_limit._too_large(tool, 1).root.content[0].text


async def test_every_registered_tool_is_classified_as_reading_or_changing(
    server: StrictFastMCP,
) -> None:
    registered = {tool.name for tool in await server.list_tools()}

    assert registered == set(_CHANGING_TOOLS) | set(_READ_ADVICE)


@pytest.mark.parametrize("tool", _CHANGING_TOOLS)
def test_changing_tool_is_never_presented_as_safe_to_repeat(tool: str) -> None:
    text = _advice(tool)

    assert "may have taken effect. Do not repeat it" in text
    assert "repeating the call" not in text


def test_slack_send_is_checked_through_its_receipt_not_through_nodes() -> None:
    text = _advice("divoid_slack_send")

    assert "divoid_get_slack_send(send_id)" in text
    assert "never use a new send_id" in text
    assert "divoid_get_node" not in text


@pytest.mark.parametrize("tool", _READ_ADVICE)
def test_reading_tool_gets_its_own_advice(tool: str) -> None:
    text = _advice(tool)

    for phrase in _READ_ADVICE[tool]:
        assert phrase in text
    assert "may have taken effect" not in text
