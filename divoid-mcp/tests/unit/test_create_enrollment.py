"""Tool-level tests for divoid_create_enrollment (mocked HTTP transport)."""

from __future__ import annotations

import json
import logging

import httpx
import pytest
import respx
from mcp.server.fastmcp import FastMCP

from divoid_mcp import http_client
from divoid_mcp.config import DivoidConfig
from divoid_mcp.tools import register_tools

_URL = "http://divoid.test/apikeys/enrollments"
_TOKEN = "AAAAAAAAAAAA.BBBBBBBBBBBBBBBBBBBBBBBB"
_CREATED = {
    "apiKeyId": 12,
    "userId": 7,
    "name": "Nova",
    "permissions": ["read", "write"],
    "expiresAt": "2026-01-02T00:00:00Z",
    "token": _TOKEN,
}


@pytest.fixture
def server():
    http_client.init("http://divoid.test", "dummy")
    server = FastMCP("enrollment")
    server.config = DivoidConfig(base_url="http://divoid.test/", api_key="dummy", source="env")
    register_tools(server)
    return server


async def _call(server, arguments):
    return await server._tool_manager.call_tool("divoid_create_enrollment", arguments)


@respx.mock
async def test_create_enrollment_by_name_sends_only_the_name_and_returns_the_token(server):
    route = respx.post(_URL).mock(return_value=httpx.Response(200, json=_CREATED))

    result = await _call(server, {"name": "Nova"})

    assert json.loads(route.calls[0].request.content) == {"name": "Nova"}
    assert result == {
        "api_key_id": 12,
        "user_id": 7,
        "name": "Nova",
        "permissions": ["read", "write"],
        "expires_at": "2026-01-02T00:00:00Z",
        "token": _TOKEN,
        "onboarding_address": "http://divoid.test/onboarding",
    }


@respx.mock
async def test_create_enrollment_passes_user_id_and_permissions_through(server):
    route = respx.post(_URL).mock(return_value=httpx.Response(200, json=_CREATED))

    await _call(server, {"user_id": 7, "permissions": ["read", "anything"]})

    assert json.loads(route.calls[0].request.content) == {
        "userId": 7,
        "permissions": ["read", "anything"],
    }


@respx.mock
async def test_create_enrollment_without_the_permission_says_what_is_missing(server):
    route = respx.post(_URL).mock(return_value=httpx.Response(403, json={
        "code": "authorization_missingscope", "text": "Caller lacks required permission 'enroll'",
    }))

    result = await _call(server, {"name": "Nova"})

    assert result["isError"] is True
    text = result["content"][0]["text"]
    assert text.startswith("enrollment_not_permitted:")
    assert "lacks required permission 'enroll'" in text
    assert "ask an admin" in text
    assert route.call_count == 1


@pytest.mark.parametrize("status,code,reason", [
    (403, "enrollment_not_permitted", "Only an admin may enroll an existing user"),
    (400, "divoid_bad_request", "A user with this name already exists, its id is 7."),
])
@respx.mock
async def test_create_enrollment_refusal_carries_the_reason_of_the_service(
    server, status, code, reason
):
    respx.post(_URL).mock(
        return_value=httpx.Response(status, json={"code": "any", "text": reason})
    )

    result = await _call(server, {"name": "Nova"})

    assert result["isError"] is True
    text = result["content"][0]["text"]
    assert text.startswith(f"{code}:")
    assert reason in text


@respx.mock
async def test_create_enrollment_sends_an_empty_permission_list_as_given(server):
    route = respx.post(_URL).mock(return_value=httpx.Response(200, json=_CREATED))

    await _call(server, {"name": "Nova", "permissions": []})

    assert json.loads(route.calls[0].request.content) == {"name": "Nova", "permissions": []}


@pytest.mark.parametrize("status,code,explanation", [
    (401, "divoid_unauthorized", "API key may be invalid or expired"),
    (404, "node_not_found", "There is no user with this user_id"),
])
@respx.mock
async def test_create_enrollment_explains_other_refusals(server, status, code, explanation):
    respx.post(_URL).mock(return_value=httpx.Response(status))

    result = await _call(server, {"user_id": 7})

    assert result["isError"] is True
    text = result["content"][0]["text"]
    assert text.startswith(f"{code}:")
    assert explanation in text


@respx.mock
async def test_create_enrollment_is_not_retried_without_an_answer(server):
    route = respx.post(_URL).mock(side_effect=httpx.ReadTimeout("slow"))

    result = await _call(server, {"name": "Nova"})

    assert result["isError"] is True
    assert result["content"][0]["text"].startswith("divoid_outcome_unknown:")
    assert route.call_count == 1


@respx.mock
async def test_create_enrollment_never_logs_the_token(server, caplog):
    respx.post(_URL).mock(return_value=httpx.Response(200, json=_CREATED))

    with caplog.at_level(logging.DEBUG):
        await _call(server, {"name": "Nova"})

    assert "api_key_id=12" in caplog.text
    assert _TOKEN not in caplog.text
    assert _TOKEN.split(".")[1] not in caplog.text
