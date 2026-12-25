"""Nullable content remains text through production native MCP dispatch."""

from __future__ import annotations

from pathlib import Path
from typing import Any

import httpx
import pytest
import respx
from mcp.shared.memory import create_connected_server_and_client_session
from mcp.server.fastmcp.exceptions import ToolError

from divoid_mcp import http_client, paths
from divoid_mcp.config import DivoidConfig
from divoid_mcp.server import _create_server
from divoid_mcp.strict_fastmcp import StrictFastMCP

_BASE = "http://divoid.test"
_CONTENT = f"{_BASE}/nodes/71/content"
_TOOLS = ["divoid_create_documentation", "divoid_set_content"]


@pytest.fixture
def server() -> StrictFastMCP:
    http_client.init(_BASE, "dummy-key")
    return _create_server(DivoidConfig(base_url=_BASE, api_key="dummy-key", source="env"))


def arguments(tool: str, content: Any) -> dict[str, Any]:
    return {"content": content} | ({"name": "Synthetic", "docs_group_id": 7}
                                  if tool == "divoid_create_documentation" else {"id": 71})


@pytest.mark.parametrize("tool", _TOOLS)
@pytest.mark.parametrize("body", [
    '[{"x":1}]', '{"x":[true,null]}', 'null', 'true', '[]', '  [{"Ü":"✓"}]\n',
    pytest.param("[" + "1" * 5000 + "]", id="5000-digit-array"),
])
@pytest.mark.parametrize("wire", [False, True])
async def test_call_tool_nullable_json_text_preserves_exact_utf8_and_readback(
    server: StrictFastMCP, tool: str, body: str, wire: bool,
) -> None:
    captured: list[bytes] = []
    with respx.mock(assert_all_called=True) as mock:
        if tool == "divoid_create_documentation":
            mock.post(f"{_BASE}/nodes").respond(200, json={"id": 71})
            mock.post(f"{_BASE}/nodes/71/links").respond(200, json={})

        def capture(request: httpx.Request) -> httpx.Response:
            captured.append(request.content)
            return httpx.Response(200, json={})

        mock.post(_CONTENT).mock(side_effect=capture)
        mock.get(f"{_BASE}/nodes").respond(200, json={"result": [{"id": 71}], "total": 1})
        mock.get(_CONTENT).mock(side_effect=lambda request: httpx.Response(
            200, content=captured[-1], headers={"content-type": "application/json"}))
        if wire:
            async with create_connected_server_and_client_session(server) as session:
                result = await session.call_tool(tool, arguments(tool, body))
                assert not result.isError, result
                readback = await session.call_tool("divoid_get_content", {"id": 71})
                assert not readback.isError, readback
                restored = readback.structuredContent
                written = result.structuredContent
        else:
            _, written = await server.call_tool(tool, arguments(tool, body))
            _, restored = await server.call_tool("divoid_get_content", {"id": 71})

    assert captured == [body.encode("utf-8")]
    assert written["content_length"] == len(body.encode("utf-8"))
    assert restored["content"] == body
    assert restored["byte_length"] == len(body.encode("utf-8"))


@pytest.mark.parametrize("tool", _TOOLS)
@pytest.mark.parametrize("content", [[{"x": 1}], {"x": 1}])
async def test_call_tool_actual_containers_are_rejected_before_http(
    server: StrictFastMCP, tool: str, content: list[dict[str, int]] | dict[str, int],
) -> None:
    with respx.mock(assert_all_called=False) as mock:
        async with create_connected_server_and_client_session(server) as session:
            result = await session.call_tool(tool, arguments(tool, content))

        assert result.isError
        assert "string" in result.content[0].text
        assert not mock.calls


@pytest.mark.parametrize("tool", _TOOLS)
@pytest.mark.parametrize("mode", [
    "missing", "null", "whitespace", "conflict", "outside", "sensitive", "unknown",
])
async def test_call_tool_content_invariants_and_path_boundaries_remain_enforced(
    server: StrictFastMCP, tool: str, mode: str, tmp_path: Path,
) -> None:
    paths.init(env={"DIVOID_MCP_FILE_ROOT": str(tmp_path)})
    args = arguments(tool, '[{"x":1}]')
    expected = ""
    if mode == "missing":
        args.pop("content")
        expected = ("content_whitespace_only" if tool.endswith("documentation")
                    else "content_path_required")
    elif mode == "null":
        args["content"] = None
        expected = ("content_whitespace_only" if tool.endswith("documentation")
                    else "content_path_required")
    elif mode == "whitespace":
        args["content"] = " \n "
        expected = "content_whitespace_only" if tool.endswith("documentation") else "content_empty"
    elif mode == "conflict":
        args["path"] = str(tmp_path / "unused.txt")
        expected = "content_path_conflict"
    elif mode == "outside":
        args.pop("content")
        args["path"] = str(tmp_path.parent / "outside.txt")
        expected = "path_outside_root"
    elif mode == "sensitive":
        args.pop("content")
        args["path"] = str(tmp_path / ".env")
        expected = "path_denied_sensitive"
    else:
        args["invented_argument"] = True

    with respx.mock(assert_all_called=False) as mock:
        if mode == "unknown":
            with pytest.raises(ToolError, match="Unknown parameter.*invented_argument"):
                await server.call_tool(tool, args)
        else:
            async with create_connected_server_and_client_session(server) as session:
                result = await session.call_tool(tool, args)
            assert result.isError
            assert result.structuredContent["isError"]
            assert expected in str(result.structuredContent["content"])
        assert not mock.calls


async def test_call_tool_list_query_json_normalization_remains_native(
    server: StrictFastMCP,
) -> None:
    with respx.mock(assert_all_called=True) as mock:
        route = mock.get(f"{_BASE}/nodes").respond(200, json={"result": [], "total": 0})
        async with create_connected_server_and_client_session(server) as session:
            result = await session.call_tool("divoid_search", {"query": '["first","second"]'})
        assert not result.isError
        assert route.call_count == 1
        assert route.calls[0].request.url.params.get_list("queries") == ["first", "second"]


@pytest.mark.parametrize("tool", _TOOLS)
async def test_list_tools_nullable_content_schema_is_unchanged(
    server: StrictFastMCP, tool: str,
) -> None:
    declared = next(item for item in await server.list_tools() if item.name == tool)
    assert declared.inputSchema["properties"]["content"]["anyOf"] == [
        {"type": "string"}, {"type": "null"},
    ]


@pytest.mark.parametrize("tool", _TOOLS)
@pytest.mark.parametrize("body", [b'[{"x":1}]', b' \n ', b''])
async def test_call_tool_null_content_with_file_preserves_file_semantics(
    server: StrictFastMCP, tool: str, body: bytes, tmp_path: Path,
) -> None:
    paths.init(env={"DIVOID_MCP_FILE_ROOT": str(tmp_path)})
    source = tmp_path / "body.json"
    source.write_bytes(body)
    args = arguments(tool, None) | {"path": str(source)}
    with respx.mock(assert_all_called=bool(body)) as mock:
        if body:
            if tool == "divoid_create_documentation":
                mock.post(f"{_BASE}/nodes").respond(200, json={"id": 71})
                mock.post(f"{_BASE}/nodes/71/links").respond(200, json={})
            upload = mock.post(_CONTENT).respond(200, json={})
        async with create_connected_server_and_client_session(server) as session:
            result = await session.call_tool(tool, args)
        assert result.isError is (not body)
        if body:
            assert upload.call_count == 1
            assert upload.calls[0].request.content == body
            assert result.structuredContent["content_length"] == len(body)
        else:
            assert result.structuredContent["isError"]
            assert "file_empty" in str(result.structuredContent["content"])
            assert not mock.calls
