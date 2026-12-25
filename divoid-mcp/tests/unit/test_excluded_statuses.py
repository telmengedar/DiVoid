"""Unit tests for the statuses divoid_search and divoid_list leave out."""

from __future__ import annotations

from pathlib import Path
from typing import Any

import httpx
import pytest
import respx
from mcp.server.fastmcp import FastMCP

from divoid_mcp import config, http_client
from divoid_mcp.config import DivoidConfig
from divoid_mcp.tools.list_nodes import register as register_list_nodes
from divoid_mcp.tools.search import register as register_search

_BASE = "http://divoid.test"
_CREDENTIALS = {config.ENV_URL: "https://env.example/api", config.ENV_API_KEY: "env-key"}


@pytest.fixture(autouse=True)
def _http() -> None:
    http_client.init(_BASE, "dummy-key-for-unit-tests")


def _server(**settings: Any) -> FastMCP:
    mcp_server = FastMCP("excluded-statuses")
    mcp_server.config = DivoidConfig(  # type: ignore[attr-defined]
        base_url=_BASE, api_key="dummy-key-for-unit-tests", source="env", **settings
    )
    register_search(mcp_server)
    register_list_nodes(mcp_server)
    return mcp_server


async def _call(
    mcp_server: FastMCP, tool: str, args: dict[str, Any]
) -> tuple[httpx.QueryParams, dict[str, Any]]:
    with respx.mock(assert_all_called=True) as mock:
        route = mock.get(f"{_BASE}/nodes").respond(200, json={"result": [], "total": 0})

        result = await mcp_server._tool_manager.call_tool(tool, args)

    return route.calls.last.request.url.params, result


@pytest.mark.parametrize(
    ("setting", "expected"),
    [
        ({}, ("obsolete",)),
        ({"DIVOID_MCP_EXCLUDED_STATUSES": ""}, ()),
        ({"DIVOID_MCP_EXCLUDED_STATUSES": "  "}, ()),
        ({"DIVOID_MCP_EXCLUDED_STATUSES": " retired , old-%,"}, ("retired", "old-%")),
    ],
)
def test_load_secret_excluded_statuses_setting_is_read(
    setting: dict[str, str], expected: tuple[str, ...]
) -> None:
    result = config.load_secret(env={**_CREDENTIALS, **setting}, path=Path("/nonexistent"))

    assert result.excluded_statuses == expected


@pytest.mark.asyncio
@pytest.mark.parametrize(
    ("settings", "expected"),
    [
        ({}, ["obsolete"]),
        ({"excluded_statuses": ("retired", "old-%")}, ["retired", "old-%"]),
    ],
)
async def test_search_default_excludes_configured_statuses_and_says_so(
    settings: dict[str, Any], expected: list[str]
) -> None:
    params, result = await _call(_server(**settings), "divoid_search", {"query": "q"})

    assert params.get_list("excludeStatus") == expected
    assert result["excluded_statuses"] == expected


@pytest.mark.asyncio
@pytest.mark.parametrize(
    ("settings", "args"),
    [
        ({}, {"status": ["obsolete"]}),
        ({}, {"status": ["obs%"]}),
        ({}, {"exclude_status": []}),
        ({"excluded_statuses": ()}, {}),
    ],
)
async def test_search_explicit_status_or_empty_exclusion_disables_default(
    settings: dict[str, Any], args: dict[str, Any]
) -> None:
    params, result = await _call(_server(**settings), "divoid_search", {"query": "q", **args})

    assert params["query"] == "q"
    assert "excludeStatus" not in params
    assert "excluded_statuses" not in result


@pytest.mark.asyncio
@pytest.mark.parametrize("args", [{}, {"status": ["open"]}])
async def test_search_given_exclusion_replaces_default(args: dict[str, Any]) -> None:
    params, result = await _call(
        _server(), "divoid_search", {"query": "q", "exclude_status": ["closed"], **args}
    )

    assert params.get_list("excludeStatus") == ["closed"]
    assert result["excluded_statuses"] == ["closed"]


@pytest.mark.asyncio
async def test_search_several_phrasings_excludes_default_statuses() -> None:
    params, result = await _call(_server(), "divoid_search", {"query": ["q", "r"]})

    assert params.get_list("queries") == ["q", "r"]
    assert params.get_list("excludeStatus") == ["obsolete"]
    assert result["excluded_statuses"] == ["obsolete"]


@pytest.mark.asyncio
async def test_list_has_no_default_exclusion() -> None:
    params, _ = await _call(_server(), "divoid_list", {"type": ["task"]})

    assert params.get_list("type") == ["task"]
    assert "excludeStatus" not in params


@pytest.mark.asyncio
async def test_list_given_exclusion_is_forwarded() -> None:
    params, _ = await _call(_server(), "divoid_list", {"exclude_status": ["obsolete", "closed"]})

    assert params.get_list("excludeStatus") == ["obsolete", "closed"]


@pytest.mark.asyncio
async def test_list_status_with_exclusion_forwards_both() -> None:
    params, _ = await _call(
        _server(), "divoid_list", {"status": ["open"], "exclude_status": ["closed"]}
    )

    assert params.get_list("status") == ["open"]
    assert params.get_list("excludeStatus") == ["closed"]
