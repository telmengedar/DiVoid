"""A write without a usable answer says its outcome is unknown; reads and unsent requests do not."""

from __future__ import annotations

from collections.abc import Callable
from typing import Any
from uuid import uuid4

import httpx
import pytest
import respx
from mcp.server.fastmcp import FastMCP

from divoid_mcp import http_client
from divoid_mcp.config import DivoidConfig
from divoid_mcp.tools import register_tools

_BASE = "http://divoid.test"
_READ_BACK = "Read the target first"
_CREATED = "Look for it with divoid_list by name"
_SENT = "Do not send it again"
_ENROLLMENT = "Do not create another enrollment"
_RECEIPT = "Inspect the saved send_id receipt"
_REPLY = "Inspect reply status; do not resend automatically."
_RETRY_LICENCE = "retry only if"
_NO_LIMIT = "no limit is certain"
_NODE_ID = 77

_SENT_WITHOUT_ANSWER = [
    httpx.ReadTimeout,
    httpx.WriteTimeout,
    httpx.ReadError,
    httpx.WriteError,
    httpx.RemoteProtocolError,
    httpx.DecodingError,
]
_NEVER_SENT = [
    httpx.ConnectError,
    httpx.ConnectTimeout,
    httpx.PoolTimeout,
    httpx.ProxyError,
    httpx.UnsupportedProtocol,
]

_PLAIN_WRITES: list[tuple[str, dict[str, Any], str]] = [
    ("divoid_set_content", {"id": 5, "content": "b"}, _READ_BACK),
    ("divoid_edit_content", {"id": 5, "edits": [{"op": "delete_lines", "start_line": 1,
                                                 "end_line": 1}]}, _READ_BACK),
    ("divoid_patch_node", {"id": 5, "name": "n"}, _READ_BACK),
    ("divoid_set_status", {"id": 5, "status": "open"}, _READ_BACK),
    ("divoid_patch_link", {"source_id": 5, "target_id": 6, "context": "c"}, _READ_BACK),
    ("divoid_link_nodes", {"source_id": 5, "target_id": 6}, _READ_BACK),
    ("divoid_unlink_nodes", {"source_id": 5, "target_id": 6}, _READ_BACK),
    ("divoid_delete_node", {"id": 5}, _READ_BACK),
    ("divoid_delete_message", {"id": 5}, _READ_BACK),
    ("divoid_send_message", {"recipient_user_id": 2, "subject": "s", "body": "b"}, _SENT),
    ("divoid_register_node_hook", {"node_id": 5, "user_id": 2, "tag": "t"}, _READ_BACK),
    ("divoid_delete_node_hook", {"node_id": 5, "user_id": 2, "tag": "t"}, _READ_BACK),
    ("divoid_create_enrollment", {"name": "n", "user_id": 2}, _ENROLLMENT),
    ("divoid_create_node", {"name": "n"}, _CREATED),
    ("divoid_create_task", {"name": "n", "content": "b", "tasks_group_id": 9}, _CREATED),
    ("divoid_create_documentation", {"name": "n", "content": "b", "docs_group_id": 9}, _CREATED),
    ("divoid_create_session_log", {"name": "n", "content": "b", "project_id": 3}, _CREATED),
]

_SENDS: list[tuple[str, dict[str, Any], str]] = [
    ("divoid_teams_send", {"send_id": str(uuid4()), "target": {"conversationId": "c"},
                           "format": "markdown", "text": "t"}, _RECEIPT),
    ("divoid_slack_send", {"send_id": str(uuid4()), "target": {"conversationId": "C1"},
                           "body": "t"}, _RECEIPT),
    ("divoid_reply_message", {"message_id": 7, "body": "t"}, _REPLY),
]

_WRITES = _PLAIN_WRITES + _SENDS

_PARSING_WRITES = [
    row for row in _WRITES
    if row[0] not in ("divoid_set_content", "divoid_link_nodes", "divoid_unlink_nodes",
                      "divoid_delete_node", "divoid_delete_message", "divoid_delete_node_hook")
]

_COMPOSITES: list[tuple[str, dict[str, Any]]] = [
    ("divoid_create_node", {"name": "n", "content": "b", "extra_links": [9]}),
    ("divoid_create_task", {"name": "n", "content": "b", "tasks_group_id": 9}),
    ("divoid_create_documentation", {"name": "n", "content": "b", "docs_group_id": 9}),
    ("divoid_create_session_log", {"name": "n", "content": "b", "project_id": 3}),
]

_STEPS: list[tuple[str, str, str, int]] = [
    ("POST", f"/nodes/{_NODE_ID}/content", "the content POST", 2),
    ("POST", f"/nodes/{_NODE_ID}/links", "linking to #9", 3),
    ("PATCH", f"/nodes/{_NODE_ID}", "the substance write", 4),
]


@pytest.fixture
def server() -> FastMCP:
    http_client.init(_BASE, "dummy-key")
    mcp_server = FastMCP("divoid-mcp-unknown-outcome-test")
    mcp_server.config = DivoidConfig(  # type: ignore[attr-defined]
        base_url=_BASE, api_key="dummy-key", source="env"
    )
    register_tools(mcp_server)
    return mcp_server


def _raising(error: type[httpx.RequestError]) -> Callable[[httpx.Request], httpx.Response]:
    def fail(request: httpx.Request) -> httpx.Response:
        raise error("boom", request=request)

    return fail


def _answering(status: int) -> Callable[[httpx.Request], httpx.Response]:
    return lambda request: httpx.Response(status, json={})


def _backend(
    failure: Callable[[httpx.Request], httpx.Response], method: str | None = None,
    path: str | None = None,
) -> list[httpx.Request]:
    writes: list[httpx.Request] = []

    def handle(request: httpx.Request) -> httpx.Response:
        if request.method == "GET":
            return httpx.Response(200, json={"result": [{"id": 9}]})
        writes.append(request)
        if method is None or (request.method == method and request.url.path == path):
            return failure(request)
        return httpx.Response(200, json={"id": _NODE_ID})

    respx.route().mock(side_effect=handle)
    return writes


async def _text(server: FastMCP, tool: str, args: dict[str, Any]) -> str:
    result = await server._tool_manager.call_tool(tool, args)
    assert result["isError"] is True
    return result["content"][0]["text"]


def _assert_unknown(text: str, advice: str) -> None:
    assert text.startswith("divoid_outcome_unknown: ")
    assert advice in text
    if advice in (_READ_BACK, _CREATED):
        assert _NO_LIMIT in text
    else:
        assert _RETRY_LICENCE not in text


@pytest.mark.parametrize(("tool", "args", "advice"), _WRITES)
@respx.mock
async def test_write_tool_without_answer_reports_unknown_outcome(server, tool, args, advice):
    writes = _backend(_raising(httpx.ReadTimeout))

    _assert_unknown(await _text(server, tool, args), advice)
    assert len(writes) == 1


@pytest.mark.parametrize(("tool", "args", "advice"), _WRITES)
@respx.mock
async def test_write_tool_never_sent_reports_unreachable(server, tool, args, advice):
    writes = _backend(_raising(httpx.ConnectError))

    text = await _text(server, tool, args)

    assert "divoid_unreachable: " in text
    assert "unknown" not in text
    assert advice not in text
    assert len(writes) == 1


@pytest.mark.parametrize(("tool", "args", "advice"), _WRITES)
@respx.mock
async def test_write_tool_with_gateway_timeout_reports_unknown_outcome(server, tool, args, advice):
    writes = _backend(_answering(504))

    text = await _text(server, tool, args)

    _assert_unknown(text, advice)
    assert "(504)" in text
    assert len(writes) == 1


@pytest.mark.parametrize(("tool", "args", "advice"), _PARSING_WRITES)
@respx.mock
async def test_write_tool_with_unreadable_answer_reports_unknown_outcome(server, tool, args,
                                                                         advice):
    writes = _backend(lambda request: httpx.Response(200, text="<html>"))

    _assert_unknown(await _text(server, tool, args), advice)
    assert len(writes) == 1


@pytest.mark.parametrize(("tool", "args", "advice"), _SENDS)
@pytest.mark.parametrize("verdict", [
    "authorization_unavailable",
    "teams-unavailable",
    "send_unavailable",
    "reply_unavailable",
    "send_failed",
    "reply_failed",
])
@respx.mock
async def test_send_tool_with_definite_backend_code_reports_no_unknown(server, tool, args, advice,
                                                                       verdict):
    _backend(lambda request: httpx.Response(502, json={"code": verdict}))

    text = await _text(server, tool, args)

    assert "outcome_unknown" not in text
    assert "outcome is unknown" not in text


@pytest.mark.parametrize(("response", "unknown"), [
    (httpx.Response(504, text="gateway"), True),
    (httpx.Response(502, json={"code": "reply_failed"}), False),
    (httpx.Response(502, json={"code": "reply_unavailable"}), False),
])
@respx.mock
async def test_formatted_reply_reads_the_backend_verdict(server, response, unknown):
    _backend(lambda request: response)

    text = await _text(server, "divoid_reply_message",
                       {"message_id": 7, "body": "t", "format": "markdown"})

    assert ("outcome is unknown" in text) is unknown


@pytest.mark.parametrize(("tool", "args", "code"), [
    ("divoid_teams_send", _SENDS[0][1], "send-outcome-unknown"),
    ("divoid_teams_send", _SENDS[0][1], "teams-rejected"),
    ("divoid_slack_send", _SENDS[1][1], "send_outcome_unknown"),
])
@respx.mock
async def test_send_tool_with_open_backend_code_keeps_it_and_names_the_receipt(server, tool, args,
                                                                               code):
    _backend(lambda request: httpx.Response(502, json={"code": code}))

    text = await _text(server, tool, args)

    assert text.startswith(f"{code}: ")
    assert _RECEIPT in text


@pytest.mark.parametrize("error", _SENT_WITHOUT_ANSWER)
@respx.mock
async def test_write_failing_after_send_is_unknown(server, error):
    _backend(_raising(error))

    text = await _text(server, "divoid_set_content", {"id": 5, "content": "b"})

    assert text.startswith("divoid_outcome_unknown: ")
    assert error.__name__ in text


@pytest.mark.parametrize("error", _NEVER_SENT)
@respx.mock
async def test_write_failing_before_send_is_unreachable(server, error):
    _backend(_raising(error))

    text = await _text(server, "divoid_set_content", {"id": 5, "content": "b"})

    assert text.startswith("divoid_unreachable: ")


@pytest.mark.parametrize(("status", "code"), [
    (400, "divoid_bad_request"),
    (500, "divoid_outcome_unknown"),
    (502, "divoid_outcome_unknown"),
    (503, "divoid_outcome_unknown"),
])
@respx.mock
async def test_write_status_decides_the_code(server, status, code):
    _backend(_answering(status))

    text = await _text(server, "divoid_set_content", {"id": 5, "content": "b"})

    assert text.startswith(f"{code}: ")


@pytest.mark.parametrize("verdict", ["authorization_unavailable", "teams-unavailable"])
@respx.mock
async def test_write_refused_as_unavailable_reports_server_error(server, verdict):
    _backend(lambda request: httpx.Response(503, json={"code": verdict}))

    text = await _text(server, "divoid_set_content", {"id": 5, "content": "b"})

    assert text.startswith("divoid_server_error: ")


@pytest.mark.parametrize(("tool", "args"), [
    ("divoid_get_node", {"id": 5}),
    ("divoid_list_node_hooks", {"user_id": 2}),
    ("divoid_get_teams_send", {"send_id": str(uuid4())}),
    ("divoid_get_slack_send", {"send_id": str(uuid4())}),
    ("divoid_get_message_reply", {"message_id": 7}),
])
@pytest.mark.parametrize(("failure", "code"), [
    (_raising(httpx.ReadTimeout), "divoid_unreachable"),
    (_answering(504), "divoid_server_error"),
])
@respx.mock
async def test_read_failure_keeps_its_code(server, tool, args, failure, code):
    respx.route().mock(side_effect=failure)

    text = await _text(server, tool, args)

    assert text.startswith(f"{code}: ")


@respx.mock
async def test_append_pre_read_timeout_reports_unreachable(server):
    route = respx.route().mock(side_effect=httpx.ReadTimeout("slow"))

    text = await _text(server, "divoid_edit_content",
                       {"id": 5, "edits": [{"op": "append", "value": "v"}]})

    assert text.startswith("divoid_unreachable: ")
    assert [call.request.method for call in route.calls] == ["GET"]


@pytest.mark.parametrize(("tool", "args"), _COMPOSITES)
@pytest.mark.parametrize(("method", "path", "step", "write_count"), _STEPS)
@pytest.mark.parametrize("failure", [_raising(httpx.ReadTimeout), _answering(504)])
@respx.mock
async def test_composite_step_without_answer_names_node_and_step(
    server, tool, args, method, path, step, write_count, failure
):
    writes = _backend(failure, method, path)
    extra = {"extra_links": [9]} if tool == "divoid_create_session_log" else {}

    text = await _text(server, tool, {**args, **extra, "substance": "s"})

    expected = f"partial_state: Node #{_NODE_ID} was created, but the outcome of {step}"
    assert text.startswith(expected)
    assert "divoid_outcome_unknown" in text
    assert _READ_BACK in text
    assert len(writes) == write_count


def _busy(request: httpx.Request) -> httpx.Response:
    return httpx.Response(503, json={"code": "database_busy", "text": "backend text"})


def _assert_repeatable(text: str) -> None:
    assert "divoid_database_busy: " in text
    assert "can be repeated unchanged" in text
    assert "unknown" not in text


@pytest.mark.parametrize(("tool", "args", "advice"), _WRITES)
@respx.mock
async def test_write_tool_on_busy_database_reports_repeatable(server, tool, args, advice):
    writes = _backend(_busy)

    text = await _text(server, tool, args)

    _assert_repeatable(text)
    assert "same send_id or reply_id" in text
    assert advice not in text
    assert len(writes) == 1


@pytest.mark.parametrize(("tool", "args"), _COMPOSITES)
@pytest.mark.parametrize(("method", "path", "step", "write_count"), _STEPS)
@respx.mock
async def test_composite_step_on_busy_database_offers_only_that_step(
    server, tool, args, method, path, step, write_count
):
    writes = _backend(_busy, method, path)
    extra = {"extra_links": [9]} if tool == "divoid_create_session_log" else {}

    text = await _text(server, tool, {**args, **extra, "substance": "s"})

    assert text.startswith(f"partial_state: Node #{_NODE_ID} was created, but {step}")
    assert "was not carried out" in text
    assert "Do not create the node again: repeat only " + step in text
    _assert_repeatable(text)
    assert len(writes) == write_count


@pytest.mark.parametrize("arguments", [
    {"format": "markdown"},
    {"mentions": [{"id": "U1", "name": "Ada"}], "reply_id": str(uuid4())},
])
@respx.mock
async def test_formatted_reply_on_busy_database_reports_repeatable(server, arguments):
    writes = _backend(_busy)

    text = await _text(server, "divoid_reply_message",
                       {"message_id": 7, "body": "t", **arguments})

    _assert_repeatable(text)
    assert "backend text" not in text
    assert len(writes) == 1


@respx.mock
async def test_send_to_node_on_busy_database_offers_the_resolved_retry(server):
    respx.get(f"{_BASE}/nodes/5/user").mock(return_value=httpx.Response(200, json={"userId": 2}))
    respx.post(f"{_BASE}/messages").mock(side_effect=_busy)

    text = await _text(server, "divoid_send_message",
                       {"recipient_node_id": 5, "subject": "s", "body": "b"})

    assert text.startswith("partial_state: ")
    assert "can be repeated unchanged" in text
    assert "Retry with recipient_user_id=2" in text
    assert "unknown" not in text


@respx.mock
async def test_read_on_busy_database_keeps_the_server_error(server):
    respx.get(f"{_BASE}/nodes/5").mock(side_effect=_busy)

    text = await _text(server, "divoid_get_node", {"id": 5})

    assert text.startswith("divoid_server_error: ")


@respx.mock
async def test_composite_link_without_answer_names_the_links_already_made(server):
    links: list[httpx.Request] = []

    def handle(request: httpx.Request) -> httpx.Response:
        if request.url.path.endswith("/links"):
            links.append(request)
            if len(links) == 2:
                raise httpx.ReadTimeout("boom", request=request)
        return httpx.Response(200, json={"id": _NODE_ID})

    respx.route().mock(side_effect=handle)

    text = await _text(server, "divoid_create_node", {"name": "n", "extra_links": [8, 9]})

    assert "linking to #9 (links made so far: [8])" in text


@pytest.mark.parametrize(("tool", "args"), _COMPOSITES)
@respx.mock
async def test_composite_content_never_sent_reports_content_failed(server, tool, args):
    _backend(_raising(httpx.ConnectError), "POST", f"/nodes/{_NODE_ID}/content")

    text = await _text(server, tool, args)

    assert "content POST failed: divoid_unreachable" in text
    assert "unknown" not in text


@pytest.mark.parametrize(("failure", "retry_offered"), [
    (_raising(httpx.ReadTimeout), False),
    (_answering(504), False),
    (_raising(httpx.ConnectError), True),
    (_answering(400), True),
])
@respx.mock
async def test_send_message_to_node_offers_retry_only_when_not_sent(server, failure, retry_offered):
    def handle(request: httpx.Request) -> httpx.Response:
        if request.method == "GET":
            return httpx.Response(200, json={"userId": 2})
        return failure(request)

    respx.route().mock(side_effect=handle)

    text = await _text(server, "divoid_send_message",
                       {"recipient_node_id": 4, "subject": "s", "body": "b"})

    assert ("recipient_user_id=2" in text) is retry_offered
    assert (_SENT in text) is not retry_offered
