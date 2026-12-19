"""Unit tests for the configurable Tasks/Docs group names and the instance-id-free composite texts."""

from __future__ import annotations

import json
import re
from pathlib import Path
from typing import Any

import httpx
import pytest
import respx
from mcp.server.fastmcp import FastMCP

from divoid_mcp import config, http_client, paths
from divoid_mcp.config import DivoidConfig
from divoid_mcp.tools.create_documentation import (
    _resolve_docs_group,
    register as register_create_documentation,
)
from divoid_mcp.tools.create_session_log import register as register_create_session_log
from divoid_mcp.tools.create_task import _resolve_tasks_group, register as register_create_task

_BASE = "http://divoid.test"
_NODES_URL = f"{_BASE}/nodes"
_CREDENTIALS = {config.ENV_URL: "https://env.example/api", config.ENV_API_KEY: "env-key"}


@pytest.fixture(autouse=True)
def _http() -> None:
    http_client.init(_BASE, "dummy-key-for-unit-tests")


def _config(**names: str) -> DivoidConfig:
    return DivoidConfig(base_url=_BASE, api_key="dummy-key-for-unit-tests", source="env", **names)


def _path_query(request: httpx.Request) -> str:
    return request.url.params["path"]


def _group_lookup(mock: respx.MockRouter, result: list[dict[str, Any]]) -> list[httpx.Request]:
    captured: list[httpx.Request] = []

    def lookup(req: httpx.Request) -> httpx.Response:
        captured.append(req)
        return httpx.Response(200, json={"result": result, "total": len(result)})

    mock.get(_NODES_URL).mock(side_effect=lookup)
    return captured


def test_group_names_default_to_tasks_and_docs() -> None:
    result = config.load_secret(env=dict(_CREDENTIALS), path=Path("/nonexistent"))

    assert result.tasks_group_name == "Tasks"
    assert result.docs_group_name == "Docs"


def test_group_names_default_when_credentials_come_from_the_fallback_file(tmp_path: Path) -> None:
    path = tmp_path / ".divoid-online"
    path.write_text("Url=https://file.example/api\nApiKey=file-key\n", encoding="utf-8")

    result = config.load_secret(env={}, path=path)

    assert result.source == f"file:{path}"
    assert (result.tasks_group_name, result.docs_group_name) == ("Tasks", "Docs")


def test_group_names_are_read_from_the_settings() -> None:
    env = {**_CREDENTIALS, config.ENV_TASKS_GROUP: " Work ", config.ENV_DOCS_GROUP: "Wiki"}

    result = config.load_secret(env=env, path=Path("/nonexistent"))

    assert (result.tasks_group_name, result.docs_group_name) == ("Work", "Wiki")


@pytest.mark.parametrize(("tasks", "docs"), [("  ", ""), ("", "  ")])
def test_blank_group_settings_fall_back_to_the_defaults(tasks: str, docs: str) -> None:
    env = {**_CREDENTIALS, config.ENV_TASKS_GROUP: tasks, config.ENV_DOCS_GROUP: docs}

    result = config.load_secret(env=env, path=Path("/nonexistent"))

    assert (result.tasks_group_name, result.docs_group_name) == ("Tasks", "Docs")


def test_env_credentials_are_used_when_group_settings_are_also_set() -> None:
    env = {**_CREDENTIALS, config.ENV_TASKS_GROUP: "Work", config.ENV_DOCS_GROUP: "Wiki"}

    result = config.load_secret(env=env, path=Path("/nonexistent"))

    assert (result.source, result.base_url, result.api_key) == (
        "env", "https://env.example/api", "env-key",
    )
    assert (result.tasks_group_name, result.docs_group_name) == ("Work", "Wiki")


def test_group_settings_alone_do_not_select_the_env_credential_source(tmp_path: Path) -> None:
    path = tmp_path / ".divoid-online"
    path.write_text("Url=https://file.example/api\nApiKey=file-key\n", encoding="utf-8")
    env = {config.ENV_TASKS_GROUP: "Work", config.ENV_DOCS_GROUP: "Wiki"}

    result = config.load_secret(env=env, path=path)

    assert (result.source, result.base_url, result.api_key) == (
        f"file:{path}", "https://file.example/api", "file-key",
    )
    assert (result.tasks_group_name, result.docs_group_name) == ("Work", "Wiki")


def test_fallback_file_with_blank_group_settings_uses_the_defaults(tmp_path: Path) -> None:
    path = tmp_path / ".divoid-online"
    path.write_text("Url=https://file.example/api\nApiKey=file-key\n", encoding="utf-8")
    env = {config.ENV_TASKS_GROUP: " ", config.ENV_DOCS_GROUP: ""}

    result = config.load_secret(env=env, path=path)

    assert result.source == f"file:{path}"
    assert (result.tasks_group_name, result.docs_group_name) == ("Tasks", "Docs")


def test_group_name_settings_do_not_change_credential_resolution(tmp_path: Path) -> None:
    group_settings = {config.ENV_TASKS_GROUP: "Work", config.ENV_DOCS_GROUP: "Wiki"}

    with pytest.raises(SystemExit) as no_credentials:
        config.load_secret(env=dict(group_settings), path=tmp_path / "missing")
    with pytest.raises(SystemExit) as key_without_url:
        config.load_secret(
            env={**group_settings, config.ENV_API_KEY: "env-key"}, path=tmp_path / "missing"
        )

    assert no_credentials.value.code == 1
    assert key_without_url.value.code == 1


@pytest.mark.asyncio
async def test_resolve_group_uses_configured_tasks_group_name() -> None:
    with respx.mock(assert_all_called=True) as mock:
        captured = _group_lookup(mock, [{"id": 501}])

        group_id, err = await _resolve_tasks_group(9, _config(tasks_group_name="Work"))

    assert (group_id, err) == (501, None)
    assert _path_query(captured[0]) == "[id:9]/[name:Work]"


@pytest.mark.asyncio
async def test_resolve_group_uses_configured_docs_group_name() -> None:
    with respx.mock(assert_all_called=True) as mock:
        captured = _group_lookup(mock, [{"id": 502}])

        group_id, err = await _resolve_docs_group(9, _config(docs_group_name="Wiki"))

    assert (group_id, err) == (502, None)
    assert _path_query(captured[0]) == "[id:9]/[name:Wiki]"


@pytest.mark.asyncio
async def test_default_config_resolves_the_literal_tasks_and_docs_names() -> None:
    with respx.mock(assert_all_called=True) as mock:
        captured = _group_lookup(mock, [{"id": 503}])

        await _resolve_tasks_group(9, _config())
        await _resolve_docs_group(9, _config())

    assert [_path_query(r) for r in captured] == ["[id:9]/[name:Tasks]", "[id:9]/[name:Docs]"]


@pytest.mark.asyncio
async def test_session_log_resolves_the_configured_docs_group_name() -> None:
    mcp_server = FastMCP("group-names-session-log")
    mcp_server.config = _config(docs_group_name="Wiki")  # type: ignore[attr-defined]
    register_create_session_log(mcp_server)

    with respx.mock(assert_all_called=True) as mock:
        captured = _group_lookup(mock, [])

        result = await mcp_server._tool_manager.call_tool(
            "divoid_create_session_log",
            {"name": "log", "content": "narrative", "project_id": 9},
        )

    assert _path_query(captured[0]) == "[id:9]/[name:Wiki]"
    assert result.get("isError") is True
    text = result["content"][0]["text"]
    assert "'Wiki'" in text
    assert config.ENV_DOCS_GROUP in text


@pytest.mark.asyncio
async def test_zero_matches_fail_naming_the_configured_name_and_the_setting() -> None:
    with respx.mock(assert_all_called=True) as mock:
        _group_lookup(mock, [])

        group_id, err = await _resolve_tasks_group(9, _config(tasks_group_name="Work"))

    assert group_id is None
    assert err is not None
    assert err.startswith("group_not_found:")
    assert "'Work'" in err
    assert config.ENV_TASKS_GROUP in err


@pytest.mark.asyncio
async def test_several_matches_fail_naming_the_configured_name_and_the_setting() -> None:
    with respx.mock(assert_all_called=True) as mock:
        _group_lookup(mock, [{"id": 11}, {"id": 12}])

        group_id, err = await _resolve_docs_group(9, _config(docs_group_name="Wiki"))

    assert group_id is None
    assert err is not None
    assert err.startswith("group_not_found:")
    assert "[name:Wiki]" in err
    assert "ids=[11, 12]" in err
    assert config.ENV_DOCS_GROUP in err


def _server(register: Any, **names: str) -> FastMCP:
    mcp_server = FastMCP("group-names-tool")
    mcp_server.config = _config(**names)  # type: ignore[attr-defined]
    register(mcp_server)
    return mcp_server


@pytest.mark.asyncio
@pytest.mark.parametrize(
    ("register", "tool", "names", "setting", "args"),
    [
        (register_create_task, "divoid_create_task", {"tasks_group_name": "Work"},
         config.ENV_TASKS_GROUP, {"name": "t", "content": "body", "project_id": 9}),
        (register_create_documentation, "divoid_create_documentation",
         {"docs_group_name": "Wiki"}, config.ENV_DOCS_GROUP,
         {"name": "d", "content": "body", "project_id": 9}),
    ],
)
async def test_tool_with_project_id_resolves_the_configured_group_name(
    register: Any, tool: str, names: dict[str, str], setting: str, args: dict[str, Any]
) -> None:
    mcp_server = _server(register, **names)
    configured = next(iter(names.values()))

    with respx.mock(assert_all_called=True) as mock:
        captured = _group_lookup(mock, [])

        result = await mcp_server._tool_manager.call_tool(tool, args)

    assert _path_query(captured[0]) == f"[id:9]/[name:{configured}]"
    assert result.get("isError") is True
    text = result["content"][0]["text"]
    assert f"'{configured}'" in text
    assert setting in text


async def _call(mcp_server: FastMCP, tool: str, args: dict[str, Any]) -> str:
    with respx.mock(assert_all_called=False):
        result = await mcp_server._tool_manager.call_tool(tool, args)
    assert result.get("isError") is True
    return result["content"][0]["text"]


@pytest.mark.asyncio
async def test_composite_texts_name_no_instance_node_id(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    task = _server(register_create_task)
    documentation = _server(register_create_documentation)
    session_log = _server(register_create_session_log)

    tools = [
        t for server in (task, documentation, session_log) for t in await server.list_tools()
    ]
    assert {t.name for t in tools} == {
        "divoid_create_task",
        "divoid_create_documentation",
        "divoid_create_session_log",
    }
    texts = [json.dumps({"d": t.description, "s": t.inputSchema}) for t in tools]

    with respx.mock(assert_all_called=True) as mock:
        _group_lookup(mock, [])
        _, zero_matches = await _resolve_tasks_group(9, _config())
    with respx.mock(assert_all_called=True) as mock:
        _group_lookup(mock, [{"id": 1}, {"id": 2}])
        _, several_matches = await _resolve_docs_group(9, _config())
    assert zero_matches is not None and several_matches is not None
    texts += [zero_matches.replace("project #9", ""), several_matches]

    empty = tmp_path / "empty.md"
    empty.write_bytes(b"")
    monkeypatch.setattr(paths, "_roots", ())
    paths.init(env={"DIVOID_MCP_FILE_ROOT": str(tmp_path)})
    composites = [
        (task, "divoid_create_task", "tasks_group_id", {"status": "open"}),
        (documentation, "divoid_create_documentation", "docs_group_id", {}),
        (session_log, "divoid_create_session_log", "docs_group_id", {}),
    ]
    expected: list[tuple[str, str]] = []
    for server, tool, group_arg, extra in composites:
        base = {"name": "n", **extra}
        refusals = [
            ("no_link_target", {**base, "content": "body"}),
            (
                "mutually_exclusive_link_target",
                {**base, "content": "body", "project_id": 9, group_arg: 1},
            ),
            ("content_path_conflict", {**base, "content": "body", "path": "x", group_arg: 1}),
            ("content_whitespace_only", {**base, "content": " ", group_arg: 1}),
            ("file_empty", {**base, "path": str(empty), group_arg: 1}),
        ]
        if tool == "divoid_create_task":
            refusals[3] = ("content_required", {**base, group_arg: 1})
        for code, args in refusals:
            text = await _call(server, tool, args)
            assert text.startswith(code), (tool, code, text)
            expected.append((tool, code))
            texts.append(text)
    assert len(set(expected)) == 15

    instance_id = re.compile(r"#\d+|\bTasks = \d+|\bDocs = \d+")
    assert [m for text in texts for m in instance_id.findall(text)] == []
