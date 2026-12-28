"""Explicit idempotent native Teams sends and side-effect-free receipt inspection."""

from __future__ import annotations

from typing import Any
from uuid import UUID

import mcp.server.fastmcp as fastmcp

from .. import http_client
from ..config import DivoidConfig
from ..errors import make_error_content, map_http_error, map_unreachable, map_unreadable


_IF_UNKNOWN = ("Inspect the saved send_id receipt; never generate a replacement key or retry "
               "automatically.")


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
                or body.get("format") not in ("markdown", "adaptiveCard", "file"):
            return {"isError": True, "content": make_error_content("invalid-body", "Supply one nonblank target and a supported format.")}
        if body["format"] == "markdown":
            if not isinstance(body.get("text"), str) or not body["text"].strip() or body.get("card") is not None:
                return {"isError": True, "content": make_error_content("invalid-body", "Markdown requires text and no card.")}
        elif body["format"] == "file":
            if not isinstance(body.get("file"), dict) or any(body.get(k) is not None for k in ("card", "mentions", "threadRootActivityId")):
                return {"isError": True, "content": make_error_content("invalid-body", "A file requires a staged descriptor and optional description only.")}
        elif not isinstance(body.get("card"), dict) or body.get("text") is not None:
            return {"isError": True, "content": make_error_content("invalid-body", "Adaptive Card requires an object and no text.")}
        body = {"sendId": key, **body}
    context = "send saved Teams message" if body is not None else "inspect Teams send receipt"
    try:
        response = await http_client.post_json(route, body) if body is not None else await http_client.get(route)
    except http_client.DiVoidUnreachable as exc:
        code, message = map_unreachable(exc, config.api_key, context, _IF_UNKNOWN)
        return {"isError": True, "content": make_error_content(code, message)}
    if not response.ok:
        code, message = map_http_error(
            response.status, response.body, config.api_key, context,
            if_unknown=None if body is None else _IF_UNKNOWN)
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
        return {"isError": True, "content": make_error_content(code, message), "http_status": response.status, **selected}
    if body is None:
        return response.json()
    try:
        return response.json()
    except ValueError as exc:
        code, message = map_unreadable(exc, config.api_key, context, _IF_UNKNOWN)
        return {"isError": True, "content": make_error_content(code, message)}


def register(mcp_server: fastmcp.FastMCP) -> None:
    """Register explicit proactive send and receipt tools."""
    config: DivoidConfig = mcp_server.config  # type: ignore[attr-defined]

    @mcp_server.tool(description=(
        "Send one explicitly authorized Teams message to a known caller-scoped target. Requires an enabled caller "
        "with write permission on the server allow-list. Persist a UUIDv4 send_id and exact request before the first "
        "attempt; reuse it for reconciliation. target is exactly {conversationId:...} or {userId:...}. Optional "
        "thread_root_activity_id targets an explicit channel root; omit for a new thread. format is markdown "
        "(wire extendedmarkdown) with text, adaptiveCard with card object/version through1.6, or file with "
        "contained file_path and optional file_name/file_content_type. File sends are personal-only, stage exact bytes "
        "under the saved UUID, max62586880bytes, and await native consent; no automatic failed/Unknown replay. "
        "receipt.file distinguishes consent/upload/final acceptance; file Sent requires the final file-info. Final serialized "
        "message ceiling80000UTF8bytes. mentions entries {id,name} must match every literal <at>Name</at> tag "
        "in markdown or card TextBlocks. Sent confirms Connector acceptance, not delivery. Same-key changed "
        "requests conflict. Sending/Unknown must never replay; inspect divoid_get_teams_send. Failed permits "
        "only an understood explicit same-key/request retry. Never generate a new key for retry."
    ))
    async def divoid_teams_send(send_id: str, target: dict[str, str], format: str, text: str | None = None,
                               card: dict[str, Any] | None = None, mentions: list[dict[str, str]] | None = None,
                               thread_root_activity_id: str | None = None, file_path: str | None = None,
                               file_name: str | None = None, file_content_type: str | None = None) -> dict[str, Any]:
        body: dict[str, Any] = {"target": target, "format": format}
        for name, value in (("text", text), ("card", card), ("mentions", mentions), ("threadRootActivityId", thread_root_activity_id)):
            if value is not None:
                body[name] = value
        if format == "file":
            key = _key(send_id)
            if key is None or file_path is None or card is not None or mentions is not None or thread_root_activity_id is not None:
                return {"isError": True, "content": make_error_content("invalid-body", "Files require a saved UUIDv4, file_path and optional description only.")}
            from .teams_stage_file import stage
            staged = await stage(f"teams/messages/{key}/file", file_path, file_name, file_content_type, config.api_key)
            if staged.get("isError"):
                return staged
            body["file"] = staged["file"]
        elif any(value is not None for value in (file_path, file_name, file_content_type)):
            return {"isError": True, "content": make_error_content("invalid-body", "File arguments require format=file.")}
        return await _execute(send_id, config, body)

    @mcp_server.tool(description=(
        "Inspect this allowed caller's saved Teams send_id UUIDv4 receipt without sending, creating or resetting "
        "anything. Requires read permission and the current sender allow-list. Returns saved state/target/format, "
        "confirmed activity/conversation IDs and selected Teams failure status/code. Sending/Unknown require "
        "external reconciliation and never permit automatic replay."
    ))
    async def divoid_get_teams_send(send_id: str) -> dict[str, Any]:
        return await _execute(send_id, config)
