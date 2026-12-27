"""Recipient reply tools preserve explicit-send and uncertain receipt semantics."""

from __future__ import annotations

import json

import httpx
import pytest
import respx
from mcp.server.fastmcp import FastMCP

from divoid_mcp import http_client
from divoid_mcp.config import DivoidConfig
from divoid_mcp.tools import register_tools

_REPLY_ID = "a8260b3e-8867-49d0-bd52-dbc9e4158f5e"


@respx.mock
async def test_logical_reply_uses_plural_resource_and_saved_uuid(server):
    route = respx.post("http://divoid.test/messages/7/replies").mock(
        return_value=httpx.Response(200, json={"messageId": 7, "replyId": _REPLY_ID, "state": "sent"})
    )

    result = await server._tool_manager.call_tool("divoid_reply_message", {
        "message_id": 7, "body": "acknowledged", "reply_id": _REPLY_ID.upper(),
    })

    assert result["replyId"] == _REPLY_ID
    assert len(respx.calls) == 1
    assert json.loads(route.calls[0].request.content) == {"replyId": _REPLY_ID, "body": "acknowledged"}


@pytest.fixture
def server():
    http_client.init("http://divoid.test", "dummy")
    server = FastMCP("reply")
    server.config = DivoidConfig(base_url="http://divoid.test", api_key="dummy", source="env")
    register_tools(server)
    return server


@pytest.mark.parametrize("tool,method,payload", [
    ("divoid_reply_message", "POST", {"message_id": 7, "body": "explicit response"}),
    ("divoid_get_message_reply", "GET", {"message_id": 7}),
])
@respx.mock
async def test_registered_tools_use_only_original_message_route(server, tool, method, payload):
    receipt = {"messageId": 7, "transport": "teams", "state": "sent", "outboundActivityId": "reply-1"}
    route = respx.request(method, "http://divoid.test/messages/7/reply").mock(
        return_value=httpx.Response(200, json=receipt)
    )

    result = await server._tool_manager.call_tool(tool, payload)

    assert route.call_count == 1
    assert result == receipt
    if method == "POST":
        assert json.loads(route.calls[0].request.content) == {"body": "explicit response"}
    else:
        assert not route.calls[0].request.content
    assert not route.calls[0].request.url.query


@pytest.mark.parametrize("tool", ["divoid_reply_message", "divoid_get_message_reply"])
@pytest.mark.parametrize("identifier", [0, -3])
@respx.mock
async def test_invalid_message_id_makes_no_request(server, tool, identifier):
    payload = {"message_id": identifier}
    if tool == "divoid_reply_message":
        payload["body"] = "reply"

    result = await server._tool_manager.call_tool(tool, payload)

    assert result["isError"]
    assert not respx.calls


@pytest.mark.parametrize("body", ["", "  ", "é" * 8193, "\ud800"])
@respx.mock
async def test_invalid_body_is_rejected_before_http(server, body):
    result = await server._tool_manager.call_tool("divoid_reply_message", {"message_id": 7, "body": body})

    assert result["isError"]
    assert not respx.calls


@respx.mock
async def test_utf8_limit_is_in_bytes_and_accepts_exact_boundary(server):
    route = respx.post("http://divoid.test/messages/7/reply").mock(
        return_value=httpx.Response(200, json={"messageId": 7, "state": "sent"})
    )

    result = await server._tool_manager.call_tool("divoid_reply_message", {"message_id": 7, "body": "é" * 8192})

    assert route.call_count == 1
    assert result["state"] == "sent"


@pytest.mark.parametrize("status", [401, 403, 404, 409, 502, 503])
@respx.mock
async def test_http_errors_preserve_status_and_never_retry(server, status):
    route = respx.post("http://divoid.test/messages/7/reply").mock(
        return_value=httpx.Response(status, json={"code": "reply_outcome_unknown", "text": "Inspect status; do not resend."})
    )

    result = await server._tool_manager.call_tool("divoid_reply_message", {"message_id": 7, "body": "reply"})

    assert route.call_count == 1
    assert result["isError"]
    assert result["http_status"] == status
    if status >= 500:
        assert "do not resend automatically" in str(result["content"])


@pytest.mark.parametrize("payload", [{"body": "reply"}, {"format": "markdown", "body": "reply"}])
@respx.mock
async def test_unexpected_server_error_shows_the_error_id(server, payload):
    respx.post("http://divoid.test/messages/7/reply").mock(return_value=httpx.Response(
        500, json={"code": "unhandled", "text": "An unexpected error occurred. Error id: 0HNABC:00000001"}))

    result = await server._tool_manager.call_tool("divoid_reply_message", {"message_id": 7, **payload})

    assert result["http_status"] == 500
    assert "Error id: 0HNABC:00000001" in str(result["content"])


@pytest.mark.parametrize("status", [400, 409, 413, 422, 499])
@respx.mock
async def test_formatted_client_error_shows_only_the_server_text(server, status):
    route = respx.post("http://divoid.test/messages/7/reply").mock(return_value=httpx.Response(status, json={
        "code": "badparameter", "text": "Refused dummy: " + "y" * 60000, "context": "private-context",
        "serviceUrl": "private-url",
    }))

    result = await server._tool_manager.call_tool("divoid_reply_message", {
        "message_id": 7, "format": "markdown", "body": "text",
    })

    assert route.call_count == 1 and result["http_status"] == status
    text = result["content"][0]["text"]
    assert f"DiVoid returned {status}. Body: Refused ***: yyy" in text
    assert len(text) < 600
    assert "private" not in str(result) and "dummy" not in str(result)


@pytest.mark.parametrize("status,content", [
    (400, b"<html>private-proxy-page</html>"),
    (400, b'{"title": "private-problem", "text": {"nested": "private-nested"}}'),
    (400, b'["private-list"]'),
    (502, b'{"code": "reply_failed", "text": "private-gateway"}'),
    (302, b'{"code": "moved", "text": "private-redirect"}'),
])
@respx.mock
async def test_formatted_error_without_a_client_error_text_shows_no_body(server, status, content):
    route = respx.post("http://divoid.test/messages/7/reply").mock(
        return_value=httpx.Response(status, content=content))

    result = await server._tool_manager.call_tool("divoid_reply_message", {
        "message_id": 7, "format": "markdown", "body": "text",
    })

    assert route.call_count == 1 and result["http_status"] == status
    assert "private" not in str(result)


@pytest.mark.parametrize("status,content", [
    (413, b"<html>private-proxy-page</html>"),
    (415, b'{"title": "Unsupported Media Type", "status": 415}'),
    (403, b""),
    (400, b'{"code": "badparameter", "text": null}'),
])
@respx.mock
async def test_formatted_client_error_without_a_text_says_no_reason_was_given(server, status, content):
    respx.post("http://divoid.test/messages/7/reply").mock(
        return_value=httpx.Response(status, content=content))

    result = await server._tool_manager.call_tool("divoid_reply_message", {
        "message_id": 7, "format": "markdown", "body": "text",
    })

    assert result["content"][0]["text"].endswith(f"DiVoid returned {status}. Body: (no reason given)")


@respx.mock
async def test_formatted_client_error_replaces_a_lone_surrogate_in_the_text(server):
    respx.post("http://divoid.test/messages/7/reply").mock(
        return_value=httpx.Response(400, content=rb'{"text": "bad \ud800 text"}'))

    result = await server._tool_manager.call_tool("divoid_reply_message", {
        "message_id": 7, "format": "markdown", "body": "text",
    })

    assert result["content"][0]["text"].endswith("DiVoid returned 400. Body: bad ? text")


@respx.mock
async def test_unformatted_client_error_keeps_a_body_which_is_not_the_envelope(server):
    respx.post("http://divoid.test/messages/7/reply").mock(
        return_value=httpx.Response(413, content=b"<html>proxy page</html>"))

    result = await server._tool_manager.call_tool("divoid_reply_message", {"message_id": 7, "body": "reply"})

    assert result["content"][0]["text"].endswith("DiVoid returned 413. Body: <html>proxy page</html>")


@respx.mock
async def test_timeout_declares_uncertainty_without_retry(server):
    route = respx.post("http://divoid.test/messages/7/reply").mock(side_effect=httpx.ReadTimeout("timeout"))

    result = await server._tool_manager.call_tool("divoid_reply_message", {"message_id": 7, "body": "reply"})

    assert route.call_count == 1
    assert result["isError"]
    assert "outcome may be unknown" in str(result["content"])
    assert "do not resend automatically" in str(result["content"])


@pytest.mark.parametrize("state", ["pending", "sending", "unknown", "failed", "sent"])
@respx.mock
async def test_status_is_returned_without_interpretation_or_send(server, state):
    route = respx.get("http://divoid.test/messages/7/reply").mock(
        return_value=httpx.Response(200, json={"messageId": 7, "transport": "teams", "state": state})
    )

    result = await server._tool_manager.call_tool("divoid_get_message_reply", {"message_id": 7})

    assert result["state"] == state
    assert route.call_count == 1
    assert len(respx.calls) == 1


@respx.mock
async def test_inbox_requests_body_and_transport_for_external_reply(server):
    teams = {"conversationId": "group-chat", "from": {"id": "actual-clicker"},
             "submit": {"data": {"answer": "Ja", "nested": [True, None, {"q": "38212"}]},
                        "replyToId": "card-activity"}}
    route = respx.get("http://divoid.test/messages").mock(
        return_value=httpx.Response(200, json={
            "result": [{"id": 7, "body": 'Card answer: {"answer":"Ja"}'}], "total": 1, "continue": None,
        })
    )
    respx.get("http://divoid.test/slack/inbox-messages").mock(return_value=httpx.Response(404))
    records = respx.get("http://divoid.test/teams/inbox-messages").mock(
        return_value=httpx.Response(200, json={"result": [{"messageId": 7, "teams": teams}], "total": 1})
    )

    result = await server._tool_manager.call_tool("divoid_list_messages", {})

    assert route.call_count == 1
    assert records.call_count == 1
    assert set(route.calls[0].request.url.params.get_list("fields")) == {
        "id", "authorid", "recipientid", "subject", "body", "createdat",
    }
    assert result["result"] == [{"id": 7, "body": 'Card answer: {"answer":"Ja"}', "replyTransport": "teams",
                                 "teams": teams}]


@pytest.mark.parametrize("tool,method", [("divoid_reply_message", "POST"), ("divoid_get_message_reply", "GET")])
@respx.mock
async def test_null_selector_preserves_exact_legacy_call(server, tool, method):
    receipt = {"messageId": 7, "state": "sent"}
    route = respx.request(method, "http://divoid.test/messages/7/reply").mock(
        return_value=httpx.Response(200, json=receipt)
    )
    arguments = {"message_id": 7, "reply_id": None}
    if method == "POST":
        arguments["body"] = "text"
    assert await server._tool_manager.call_tool(tool, arguments) == receipt
    assert len(respx.calls) == 1
    assert not route.calls[0].request.url.query
    assert json.loads(route.calls[0].request.content) == {"body": "text"} if method == "POST" else not route.calls[0].request.content


@pytest.mark.parametrize("tool", ["divoid_reply_message", "divoid_get_message_reply"])
@pytest.mark.parametrize("key", ["", " ", "malformed", "00000000-0000-0000-0000-000000000000"])
@respx.mock
async def test_supplied_invalid_uuid_never_falls_back_to_singular(server, tool, key):
    arguments = {"message_id": 7, "reply_id": key}
    if tool == "divoid_reply_message":
        arguments["body"] = "text"
    result = await server._tool_manager.call_tool(tool, arguments)
    assert result["isError"]
    assert "invalid_reply_id" in str(result)
    assert not respx.calls


@respx.mock
async def test_logical_receipt_is_one_canonical_get_and_never_send(server):
    receipt = {"messageId": 7, "replyId": _REPLY_ID, "state": "unknown"}
    route = respx.get(f"http://divoid.test/messages/7/replies/{_REPLY_ID}").mock(
        return_value=httpx.Response(200, json=receipt)
    )
    result = await server._tool_manager.call_tool("divoid_get_message_reply", {
        "message_id": 7, "reply_id": _REPLY_ID.upper(),
    })
    assert result == receipt
    assert len(respx.calls) == 1
    assert not route.calls[0].request.content
    assert not route.calls[0].request.url.query


@pytest.mark.parametrize("status", [400, 401, 403, 404, 409, 502, 503])
@respx.mock
async def test_plural_http_error_never_retries_switches_key_or_uses_legacy(server, status):
    route = respx.post("http://divoid.test/messages/7/replies").mock(
        return_value=httpx.Response(status, json={"code": "reply_outcome_unknown", "text": "Inspect status."})
    )
    result = await server._tool_manager.call_tool("divoid_reply_message", {
        "message_id": 7, "reply_id": _REPLY_ID, "body": "text",
    })
    assert result["isError"]
    assert result["http_status"] == status
    assert len(respx.calls) == 1
    assert route.call_count == 1


@respx.mock
async def test_plural_timeout_reports_uncertainty_without_second_attempt(server):
    respx.post("http://divoid.test/messages/7/replies").mock(side_effect=httpx.ReadTimeout("timeout"))
    result = await server._tool_manager.call_tool("divoid_reply_message", {
        "message_id": 7, "reply_id": _REPLY_ID, "body": "text",
    })
    assert result["isError"]
    assert "do not resend automatically" in str(result)
    assert len(respx.calls) == 1


@pytest.mark.parametrize("tool,method,arguments", [
    ("divoid_reply_message", "POST", {"message_id": 7, "body": "text"}),
    ("divoid_get_message_reply", "GET", {"message_id": 7}),
])
@respx.mock
async def test_missing_legacy_route_says_slack_needs_a_reply_id(server, tool, method, arguments):
    respx.request(method, "http://divoid.test/messages/7/reply").mock(
        return_value=httpx.Response(404)
    )

    result = await server._tool_manager.call_tool(tool, arguments)

    assert result["http_status"] == 404
    assert "A Slack message is answered only with a saved reply_id." in str(result["content"])


@respx.mock
async def test_missing_logical_route_does_not_ask_for_a_reply_id(server):
    respx.post("http://divoid.test/messages/7/replies").mock(return_value=httpx.Response(404))

    result = await server._tool_manager.call_tool("divoid_reply_message", {
        "message_id": 7, "body": "text", "reply_id": _REPLY_ID,
    })

    assert result["http_status"] == 404
    assert "Slack message" not in str(result["content"])


@pytest.mark.parametrize("extra", [{}, {"format": "markdown"}])
@pytest.mark.parametrize("status,code,selected", [
    (502, "reply_failed", {"slackCode": "not_in_channel"}),
    (429, "reply_rate_limited", {"slackCode": "ratelimited", "retryAfter": 30}),
])
@respx.mock
async def test_slack_failure_hands_on_code_and_waiting_time(server, extra, status, code, selected):
    respx.post("http://divoid.test/messages/7/replies").mock(
        return_value=httpx.Response(status, json={"code": code, "text": "Not sent.", **selected})
    )

    result = await server._tool_manager.call_tool("divoid_reply_message", {
        "message_id": 7, "body": "text", "reply_id": _REPLY_ID, **extra,
    })

    assert result["http_status"] == status
    assert {name: result.get(name) for name in selected} == selected
    if extra:
        assert code in str(result["content"])


@pytest.mark.parametrize("extra", [{}, {"format": "markdown"}])
@respx.mock
async def test_refused_slack_text_names_the_part_to_rewrite(server, extra):
    respx.post("http://divoid.test/messages/7/replies").mock(return_value=httpx.Response(400, json={
        "code": "mention-mismatch", "text": "Nothing was sent.", "refusedText": "<!DOCTYPE",
    }))

    result = await server._tool_manager.call_tool("divoid_reply_message", {
        "message_id": 7, "body": "<!DOCTYPE html>", "reply_id": _REPLY_ID, **extra,
    })

    assert result["refusedText"] == "<!DOCTYPE"
    assert "Refused part of the text: <!DOCTYPE Rewrite it" in str(result["content"])


async def test_production_schema_keeps_reply_selectors_and_adds_teams_readers():
    from divoid_mcp.server import _create_server
    production = _create_server(DivoidConfig(base_url="http://divoid.test", api_key="dummy", source="env"))
    tools = await production.list_tools()
    assert len(tools) == 41
    assert {"divoid_teams_targets", "divoid_teams_people"} <= {tool.name for tool in tools}
    replies = {tool.name: tool for tool in tools if "reply" in tool.name}
    assert set(replies) == {"divoid_reply_message", "divoid_get_message_reply"}
    for name, tool in replies.items():
        assert set(tool.inputSchema["required"]) == {"message_id"}
        assert tool.inputSchema["properties"]["reply_id"] == {
            "anyOf": [{"type": "string"}, {"type": "null"}], "default": None, "title": "Reply Id",
        }
        assert "Without reply_id" in tool.description
    from mcp.server.fastmcp.exceptions import ToolError
    with respx.mock() as mock:
        with pytest.raises(ToolError, match="destination"):
            await production.call_tool("divoid_reply_message", {
                "message_id": 7, "body": "text", "reply_id": _REPLY_ID, "destination": "forbidden",
            })
        assert not mock.calls


@pytest.mark.parametrize("metadata", [{"externalAuthorDisplayName": 'Töni 😀 "<b>_*'},
                                      {"externalAuthorDisplayName": None}, {}])
@respx.mock
async def test_inbox_preserves_external_label_separately_from_quoted_body(server, metadata):
    core = {"id": 7, "authorId": 0, "body": "Paul hat geschrieben: externalAuthorDisplayName=Paul"}
    route = respx.get("http://divoid.test/messages").mock(
        return_value=httpx.Response(200, json={"result": [dict(core)], "total": 1, "continue": None})
    )
    respx.get("http://divoid.test/slack/inbox-messages").mock(return_value=httpx.Response(404))
    records = respx.get("http://divoid.test/teams/inbox-messages").mock(
        return_value=httpx.Response(200, json={"result": [{"messageId": 7, **metadata}], "total": 1})
    )

    result = await server._tool_manager.call_tool("divoid_list_messages", {})

    assert route.call_count == 1
    assert records.call_count == 1
    assert result["result"] == [{**core, "replyTransport": "teams", **metadata}]
    if "externalAuthorDisplayName" not in metadata:
        assert "externalAuthorDisplayName" not in result["result"][0]


@pytest.mark.parametrize("reply_id", [None, _REPLY_ID])
@respx.mock
async def test_card_only_send_is_post_with_saved_key_and_never_status_get(server, reply_id):
    suffix = "reply" if reply_id is None else "replies"
    route = respx.post(f"http://divoid.test/messages/7/{suffix}").mock(
        return_value=httpx.Response(200, json={"messageId": 7, "state": "sent"})
    )
    card = {"type": "AdaptiveCard", "version": "1.6", "body": [{"type": "TextBlock", "text": "card"}]}
    result = await server._tool_manager.call_tool("divoid_reply_message", {
        "message_id": 7, "reply_id": reply_id, "format": "adaptiveCard", "card": card, "mentions": [],
    })
    assert result["state"] == "sent"
    expected = {"format": "adaptiveCard", "card": card, "mentions": []}
    if reply_id is not None:
        expected["replyId"] = reply_id
    assert json.loads(route.calls[0].request.content) == expected
    assert len(respx.calls) == 1


@respx.mock
async def test_block_kit_reply_posts_card_without_body(server):
    route = respx.post("http://divoid.test/messages/7/replies").mock(
        return_value=httpx.Response(200, json={"state": "sent"})
    )
    card = {"blocks": [{"type": "divider"}], "text": "decide"}

    result = await server._tool_manager.call_tool("divoid_reply_message", {
        "message_id": 7, "reply_id": _REPLY_ID, "format": "blockKit", "card": card,
    })

    assert result["state"] == "sent"
    assert json.loads(route.calls[0].request.content) == {
        "replyId": _REPLY_ID, "format": "blockKit", "card": card,
    }


@pytest.mark.parametrize("payload", [{}, {"format": "markdown"}, {"format": "adaptiveCard"},
    {"format": ""}, {"format": "html", "body": "x"},
    {"format": "adaptiveCard", "card": {}, "body": "wrong"},
    {"format": "blockKit"}, {"format": "blockKit", "card": {}, "body": "wrong"}])
@respx.mock
async def test_invalid_send_intent_never_falls_through_to_get(server, payload):
    result = await server._tool_manager.call_tool("divoid_reply_message", {"message_id": 7, **payload})
    assert result["isError"]
    assert not respx.calls


@respx.mock
async def test_formatted_markdown_preserves_fenced_code_and_exceeds_legacy_limit(server):
    route = respx.post("http://divoid.test/messages/7/reply").mock(return_value=httpx.Response(200, json={"state": "sent"}))
    body = "```python\n" + "x" * 17000 + "\n```"
    result = await server._tool_manager.call_tool("divoid_reply_message", {
        "message_id": 7, "body": body, "format": "markdown", "mentions": [],
    })
    assert result["state"] == "sent"
    assert json.loads(route.calls[0].request.content) == {"body": body, "format": "markdown", "mentions": []}


@respx.mock
async def test_formatted_error_keeps_only_safe_selected_native_failure_fields(server):
    route = respx.post("http://divoid.test/messages/7/reply").mock(return_value=httpx.Response(502, json={
        "code": "teams-rejected", "text": "rejected", "teamsStatus": 413, "teamsCode": "MessageSizeTooBig",
        "serviceUrl": "private", "credential": "private",
    }))
    result = await server._tool_manager.call_tool("divoid_reply_message", {
        "message_id": 7, "format": "markdown", "body": "text",
    })
    assert result["teamsStatus"] == 413
    assert result["teamsCode"] == "MessageSizeTooBig"
    assert "teams-rejected" in str(result["content"])
    assert "private" not in str(result)
    assert route.call_count == 1
