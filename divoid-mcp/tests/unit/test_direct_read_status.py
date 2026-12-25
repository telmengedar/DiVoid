"""Unit tests for what divoid_get_content and divoid_get_node say about a node's status."""

from __future__ import annotations

from typing import Any

import httpx
import pytest
import respx
from mcp.server.fastmcp import FastMCP

from divoid_mcp import http_client
from divoid_mcp.config import DivoidConfig
from divoid_mcp.tools.get_content import register as register_get_content
from divoid_mcp.tools.get_node import register as register_get_node

_BASE = "http://divoid.test"
_ID = 77
_SUCCESSOR = {
    "sourceId": 90,
    "targetId": _ID,
    "linkType": "Unidirectional",
    "context": "supersedes",
}
_EDGES = [
    _SUCCESSOR,
    {"sourceId": _ID, "targetId": 12, "linkType": "Unidirectional", "context": "supersedes"},
    {"sourceId": 33, "targetId": _ID, "linkType": "None", "context": None},
]
_NAMED_SUCCESSOR = [
    {"source_id": 90, "target_id": _ID, "link_type": "Unidirectional", "context": "supersedes"}
]


def _server(**settings: Any) -> FastMCP:
    http_client.init(_BASE, "dummy-key-for-unit-tests")
    mcp_server = FastMCP("direct-read-status")
    mcp_server.config = DivoidConfig(  # type: ignore[attr-defined]
        base_url=_BASE, api_key="dummy-key-for-unit-tests", source="env", **settings
    )
    register_get_content(mcp_server)
    register_get_node(mcp_server)
    return mcp_server


def _row(status: str | None, edges: list[dict[str, Any]]) -> httpx.Response:
    row = {"id": _ID, "status": status, "linkDetails": edges}
    return httpx.Response(200, json={"result": [row], "total": 1})


def _fields(route: respx.Route) -> list[list[str]]:
    return [call.request.url.params.get_list("fields") for call in route.calls]


def _body() -> httpx.Response:
    return httpx.Response(200, content=b"old text", headers={"content-type": "text/plain"})


async def _get_content(
    mcp_server: FastMCP, state: httpx.Response, body: httpx.Response | None = None
) -> tuple[dict[str, Any], respx.Route]:
    with respx.mock(assert_all_called=True) as mock:
        mock.get(f"{_BASE}/nodes/{_ID}/content").mock(return_value=body or _body())
        route = mock.get(f"{_BASE}/nodes").mock(return_value=state)

        result = await mcp_server._tool_manager.call_tool("divoid_get_content", {"id": _ID})

    return result, route


async def _get_node(
    mcp_server: FastMCP, status: str | None, state: httpx.Response | None = None
) -> dict[str, Any]:
    with respx.mock(assert_all_called=True) as mock:
        mock.get(f"{_BASE}/nodes/{_ID}").respond(200, json={"id": _ID, "status": status})
        if state is not None:
            mock.get(f"{_BASE}/nodes").mock(return_value=state)

        return await mcp_server._tool_manager.call_tool("divoid_get_node", {"id": _ID})


@pytest.mark.asyncio
async def test_get_content_of_excluded_status_names_successor() -> None:
    result, route = await _get_content(_server(), _row("obsolete", _EDGES))

    assert [call.request.url.params["id"] for call in route.calls] == [str(_ID)] * 2
    assert _fields(route) == [["id", "status"], ["id", "linkDetails"]]
    assert result["content"] == "old text"
    assert result["status"] == "obsolete"
    assert result["link_details"] == _NAMED_SUCCESSOR


@pytest.mark.asyncio
@pytest.mark.parametrize("status", [None, "", "open"])
async def test_get_content_of_living_node_carries_no_edges(status: str | None) -> None:
    result, route = await _get_content(_server(), _row(status, _EDGES))

    assert _fields(route) == [["id", "status"]]
    assert result["content"] == "old text"
    assert result["status"] == status
    assert "link_details" not in result


@pytest.mark.asyncio
async def test_get_content_of_excluded_node_without_content_names_successor() -> None:
    missing = httpx.Response(404, json={"text": "Node has no content"})

    result, _ = await _get_content(_server(), _row("obsolete", _EDGES), body=missing)

    assert result["content_type"] is None
    assert result["status"] == "obsolete"
    assert result["link_details"] == _NAMED_SUCCESSOR


@pytest.mark.asyncio
async def test_get_content_of_excluded_status_without_incoming_edge_carries_status_only() -> None:
    result, _ = await _get_content(_server(), _row("obsolete", _EDGES[1:]))

    assert result["status"] == "obsolete"
    assert "link_details" not in result


@pytest.mark.asyncio
@pytest.mark.parametrize(
    ("excluded", "status", "is_left_out"),
    [
        (("retired",), "retired", True),
        (("retired",), "obsolete", False),
        (("retired",), "Retired", False),
        (("old-%",), "OLD-draft", True),
        (("v_",), "v2", True),
        (("v_",), "v22", False),
        (("retired", "old.%"), "Retired", True),
        (("retired", "old.%"), "oldXa", False),
        ((), "obsolete", False),
        (("obsolete%",), "obsolete", True),
        (("%",), "", False),
        (("old%",), "old\nnote", True),
    ],
)
async def test_get_content_configured_statuses_decide_which_nodes_carry_edges(
    excluded: tuple[str, ...], status: str, is_left_out: bool
) -> None:
    result, _ = await _get_content(_server(excluded_statuses=excluded), _row(status, _EDGES))

    assert result["status"] == status
    assert ("link_details" in result) is is_left_out


@pytest.mark.asyncio
@pytest.mark.parametrize(
    ("state", "code"),
    [
        (httpx.Response(500, json={}), "divoid_server_error"),
        (httpx.ConnectError("refused"), "divoid_unreachable"),
    ],
)
async def test_get_content_failed_status_read_returns_error(
    state: httpx.Response | Exception, code: str
) -> None:
    with respx.mock(assert_all_called=True) as mock:
        mock.get(f"{_BASE}/nodes/{_ID}/content").mock(return_value=_body())
        mock.get(f"{_BASE}/nodes").mock(side_effect=[state])

        result = await _server()._tool_manager.call_tool("divoid_get_content", {"id": _ID})

    assert result["isError"] is True
    assert result["content"][0]["text"].startswith(f"{code}: ")


@pytest.mark.asyncio
async def test_get_content_failed_edge_read_returns_error() -> None:
    with respx.mock(assert_all_called=True) as mock:
        mock.get(f"{_BASE}/nodes/{_ID}/content").mock(return_value=_body())
        route = mock.get(f"{_BASE}/nodes").mock(
            side_effect=[_row("obsolete", []), httpx.Response(500, json={})]
        )

        result = await _server()._tool_manager.call_tool("divoid_get_content", {"id": _ID})

    assert route.call_count == 2
    assert result["isError"] is True
    assert result["content"][0]["text"].startswith("divoid_server_error: ")


@pytest.mark.asyncio
async def test_get_node_of_excluded_status_names_successor() -> None:
    result = await _get_node(_server(), "obsolete", _row("obsolete", _EDGES))

    assert result["status"] == "obsolete"
    assert result["link_details"] == _NAMED_SUCCESSOR


@pytest.mark.asyncio
async def test_get_node_of_configured_status_names_successor() -> None:
    server = _server(excluded_statuses=("retired",))

    result = await _get_node(server, "retired", _row("retired", _EDGES))

    assert result["link_details"] == _NAMED_SUCCESSOR


@pytest.mark.asyncio
async def test_get_node_of_status_outside_configuration_carries_no_edges() -> None:
    result = await _get_node(_server(excluded_statuses=("retired",)), "obsolete")

    assert result["status"] == "obsolete"
    assert "link_details" not in result


@pytest.mark.asyncio
@pytest.mark.parametrize("status", [None, "open"])
async def test_get_node_of_living_node_carries_no_edges(status: str | None) -> None:
    result = await _get_node(_server(), status)

    assert result["id"] == _ID
    assert result["status"] == status
    assert "link_details" not in result
