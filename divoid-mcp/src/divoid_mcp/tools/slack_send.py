"""Explicit idempotent free Slack sends and side-effect-free receipt inspection."""

from __future__ import annotations

from typing import Any
from uuid import UUID

import mcp.server.fastmcp as fastmcp

from .. import http_client
from ..config import DivoidConfig
from ..errors import make_error_content, map_http_error, map_unreachable, map_unreadable
from .teams_stage_file import stage

_CODES = {
    "invalid-body", "mention-mismatch", "send_forbidden", "send_not_found", "send_conflict",
    "send_in_progress", "send_outcome_unknown", "send_failed", "send_rate_limited",
    "send_unavailable", "file_not_staged", "invalid-file", "file_too_large",
}


_IF_UNKNOWN = ("Inspect the saved send_id receipt; never generate a replacement key or retry "
               "automatically.")


async def _send_file(send_id: str, config: DivoidConfig, request: dict[str, Any], file_path: str | None,
                     file_name: str | None, file_content_type: str | None) -> dict[str, Any]:
    try:
        identifier = UUID(send_id)
        if not identifier.int or file_path is None or "card" in request or "mentions" in request:
            raise ValueError()
    except (ValueError, TypeError, AttributeError):
        return {"isError": True, "content": make_error_content(
            "invalid-body", "A file send requires a saved nonzero send_id and file_path, and takes no card or mentions.")}
    staged = await stage(f"slack/messages/{identifier}/file", file_path, file_name, file_content_type, config.api_key)
    if staged.get("isError"):
        return staged
    return await _execute(send_id, config, {**request, "file": staged["file"]})


async def _execute(send_id: str, config: DivoidConfig,
                   body: dict[str, Any] | None = None) -> dict[str, Any]:
    try:
        identifier = UUID(send_id)
        if not identifier.int:
            raise ValueError("zero UUID")
    except (ValueError, TypeError, AttributeError):
        return {"isError": True, "content": make_error_content(
            "invalid_send_id", "send_id must be a saved nonzero UUID.")}
    key = str(identifier)
    context = "send saved Slack message" if body is not None else "inspect Slack send receipt"
    try:
        response = await http_client.post_json("slack/messages", {"sendId": key, **body}) \
            if body is not None else await http_client.get(f"slack/messages/{key}")
    except http_client.DiVoidUnreachable as exc:
        code, message = map_unreachable(exc, config.api_key, context, _IF_UNKNOWN)
        return {"isError": True, "content": make_error_content(code, message)}
    if response.ok:
        if body is None:
            return response.json()
        try:
            return response.json()
        except ValueError as exc:
            code, message = map_unreadable(exc, config.api_key, context, _IF_UNKNOWN)
            return {"isError": True, "content": make_error_content(code, message)}
    code, message = map_http_error(
        response.status, response.body, config.api_key, context,
        if_unknown=None if body is None else _IF_UNKNOWN)
    selected: dict[str, Any] = {}
    try:
        fields = response.json()
        if fields.get("code") in _CODES:
            code = fields["code"]
        if code == "send_not_found":
            message = (f"{context}: no send is recorded under this send_id. Sending the saved "
                       "request with divoid_slack_send under the same send_id is safe.")
        upstream = fields.get("slackCode")
        if isinstance(upstream, str) and 0 < len(upstream) <= 128 \
                and all(c.isascii() and (c.isalnum() or c in "_.-") for c in upstream):
            selected["slackCode"] = upstream
        if isinstance(fields.get("retryAfter"), int) and not isinstance(fields["retryAfter"], bool):
            selected["retryAfter"] = fields["retryAfter"]
        refused = fields.get("refusedText")
        if isinstance(refused, str) and 0 < len(refused) <= 64:
            selected["refusedText"] = refused
            message += f" Refused part of the text: {refused} Rewrite it and send again."
    except (ValueError, TypeError, AttributeError):
        pass
    return {"isError": True, "content": make_error_content(code, message),
            "http_status": response.status, **selected}


def register(mcp_server: fastmcp.FastMCP) -> None:
    """Register the Slack free send and receipt tools."""
    config: DivoidConfig = mcp_server.config  # type: ignore[attr-defined]

    @mcp_server.tool(description=(
        "Send one explicitly authorized SLACK message which answers nothing. Use this for people "
        "and channels in Slack (ids from divoid_slack_people / divoid_slack_targets); use "
        "divoid_teams_send only for Microsoft Teams targets, which have other ids. To answer a "
        "received Slack message use divoid_reply_message with a reply_id, not this tool. "
        "Requires an enabled caller with write permission on the server's Slack sender list. "
        "Save a nonzero UUID send_id and the exact request before the first attempt. target is "
        "exactly {conversationId: C.../G.../D...} or {userId: U.../W...}. Either body is markdown of "
        "at most 12000 characters, or format=blockKit with card={blocks: [...], text: fallback shown "
        "in notifications} and no body, for buttons and form fields; no thread. For one file use "
        "format=file with a contained file_path, optional file_name/file_content_type, optional body as "
        "its description, no mentions, at most 62586880 bytes; it appears only when the send succeeds "
        "and its receipt carries no outboundActivityId. Only users "
        "declared in mentions {id: Slack user id, name} are notified: in markdown with a matching "
        "literal <at>Name</at> tag, in blockKit with that tag in the card text or in mrkdwn/markdown "
        "text, or as <@id> or a rich text user element. Other text starting with <! or <@ and @here, "
        "@channel, @everyone are refused, also in code. A click on a button (not a link button, and "
        "not a select or checkbox change alone) arrives as an inbox message with the form values; its "
        "message timestamp equals outboundActivityId. "
        "The same send_id and request returns the stored receipt without sending; a changed message "
        "or target under it is refused (send_conflict). send_unavailable means nothing was sent "
        "and the send_id stays usable. send_failed and send_rate_limited permit only an "
        "understood explicit retry with the same send_id. sending/unknown "
        "(send_outcome_unknown) may have been posted: inspect divoid_get_slack_send, never "
        "resend or generate a new send_id."
    ))
    async def divoid_slack_send(send_id: str, target: dict[str, str], body: str | None = None,
                                mentions: list[dict[str, str]] | None = None,
                                format: str | None = None,
                                card: dict[str, Any] | None = None, file_path: str | None = None,
                                file_name: str | None = None,
                                file_content_type: str | None = None) -> dict[str, Any]:
        request: dict[str, Any] = {"target": target}
        for name, value in (("body", body), ("format", format), ("card", card), ("mentions", mentions)):
            if value is not None:
                request[name] = value
        if format == "file":
            return await _send_file(send_id, config, request, file_path, file_name, file_content_type)
        if any(value is not None for value in (file_path, file_name, file_content_type)):
            return {"isError": True, "content": make_error_content("invalid-body", "File arguments require format=file.")}
        return await _execute(send_id, config, request)

    @mcp_server.tool(description=(
        "Inspect this caller's receipt of one divoid_slack_send by its saved send_id, without "
        "sending anything. This is for Slack sends; Teams sends are read with "
        "divoid_get_teams_send and replies with divoid_get_message_reply. Requires read "
        "permission and the server's Slack sender list. Returns sendId, transport, state, "
        "conversationId, the confirmed outboundActivityId and the slackCode of an attempt which "
        "was not confirmed. sending/unknown never permit a resend. A missing receipt is 404 and "
        "creates nothing."
    ))
    async def divoid_get_slack_send(send_id: str) -> dict[str, Any]:
        return await _execute(send_id, config)
