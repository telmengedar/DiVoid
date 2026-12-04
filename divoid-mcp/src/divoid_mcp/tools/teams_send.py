"""Explicit idempotent native Teams sends and side-effect-free receipt inspection."""

from __future__ import annotations

from typing import Any
from uuid import UUID

import mcp.server.fastmcp as fastmcp

from .. import http_client
from ..config import DivoidConfig
from ..errors import make_error_content, map_http_error, map_unreachable


def _key(value: str) -> str | None:
    try:
        identifier = UUID(value)
        return str(identifier) if identifier.version == 4 else None
    except (ValueError, TypeError, AttributeError):
        return None


async def _execute(send_id: str, config: DivoidConfig, body: dict[str, Any] | None = None) -> dict[str, Any]:
    key = _key(send_id)
    if key is None:
        return {"isError": True, "content": make_error_content("invalid-body", "send_id must be a saved UUIDv4.")}
    route = "teams/messages" if body is not None else f"teams/messages/{key}"
    if body is not None:
        target = body.get("target")
        if not isinstance(target, dict) or set(target) not in ({"conversationId"}, {"userId"}) \
                or not all(isinstance(value, str) and value.strip() for value in target.values()) \
                or body.get("format") not in ("markdown", "adaptiveCard"):
            return {"isError": True, "content": make_error_content("invalid-body", "Supply one nonblank target and a supported format.")}
        if body["format"] == "markdown":
            if not isinstance(body.get("text"), str) or not body["text"].strip() or body.get("card") is not None:
                return {"isError": True, "content": make_error_content("invalid-body", "Markdown requires text and no card.")}
        elif not isinstance(body.get("card"), dict) or body.get("text") is not None:
            return {"isError": True, "content": make_error_content("invalid-body", "Adaptive Card requires an object and no text.")}
        body = {"sendId": key, **body}
    context = "send saved Teams message" if body is not None else "inspect Teams send receipt"
    try:
        response = await http_client.post_json(route, body) if body is not None else await http_client.get(route)
    except http_client.DiVoidUnreachable as exc:
        code, message = map_unreachable(exc, config.api_key, context)
        if body is not None:
            message += " The send outcome may be unknown. Inspect the saved send_id receipt; never generate a replacement key or retry automatically."
        return {"isError": True, "content": make_error_content(code, message)}
    if not response.ok:
        code, message = map_http_error(response.status, response.body, config.api_key, context)
        selected: dict[str, Any] = {}
        try:
            fields = response.json()
            if isinstance(fields.get("code"), str):
                allowed = {"target-unknown", "bot-not-installed", "invalid-body", "mention-mismatch", "teams-rejected", "send-forbidden", "send-not-found", "teams-unavailable", "send-conflict", "send-outcome-unknown", "target-ambiguous", "target-unavailable"}
                if fields["code"] in allowed:
                    code = fields["code"]
            if isinstance(fields.get("teamsStatus"), int) and not isinstance(fields["teamsStatus"], bool):
                selected["teamsStatus"] = fields["teamsStatus"]
            upstream = fields.get("teamsCode")
            if isinstance(upstream, str) and 0 < len(upstream) <= 128 and all(c.isascii() and (c.isalnum() or c in "_.-") for c in upstream):
                selected["teamsCode"] = upstream
        except (ValueError, TypeError, AttributeError):
            pass
        if body is not None and response.status >= 500:
            message += " Inspect the saved receipt; do not retry automatically or change the send_id."
        return {"isError": True, "content": make_error_content(code, message), "http_status": response.status, **selected}
    return response.json()


def register(mcp_server: fastmcp.FastMCP) -> None:
    """Register explicit proactive send and receipt tools."""
    config: DivoidConfig = mcp_server.config  # type: ignore[attr-defined]

    @mcp_server.tool(description=(
        "Send one explicitly authorized Teams message to a known caller-scoped target. Requires an enabled caller "
        "with write permission on the server allow-list. Persist a UUIDv4 send_id and exact request before the first "
        "attempt; reuse it for reconciliation. target is exactly {conversationId:...} or {userId:...}. Optional "
        "thread_root_activity_id targets an explicit channel root; omit for a new thread. format is markdown "
        "(wire extendedmarkdown) with text, or adaptiveCard with card object/version through1.6. Final serialized "
        "message ceiling80000UTF8bytes. mentions entries {id,name} must match every literal <at>Name</at> tag "
        "in markdown or card TextBlocks. Sent confirms Connector acceptance, not delivery. Same-key changed "
        "requests conflict. Sending/Unknown must never replay; inspect divoid_get_teams_send. Failed permits "
        "only an understood explicit same-key/request retry. Never generate a new key for retry."
    ))
    async def divoid_teams_send(send_id: str, target: dict[str, str], format: str, text: str | None = None,
                               card: dict[str, Any] | None = None, mentions: list[dict[str, str]] | None = None,
                               thread_root_activity_id: str | None = None) -> dict[str, Any]:
        body: dict[str, Any] = {"target": target, "format": format}
        for name, value in (("text", text), ("card", card), ("mentions", mentions), ("threadRootActivityId", thread_root_activity_id)):
            if value is not None:
                body[name] = value
        return await _execute(send_id, config, body)

    @mcp_server.tool(description=(
        "Inspect this allowed caller's saved Teams send_id UUIDv4 receipt without sending, creating or resetting "
        "anything. Requires read permission and the current sender allow-list. Returns saved state/target/format, "
        "confirmed activity/conversation IDs and selected Teams failure status/code. Sending/Unknown require "
        "external reconciliation and never permit automatic replay."
    ))
    async def divoid_get_teams_send(send_id: str) -> dict[str, Any]:
        return await _execute(send_id, config)
