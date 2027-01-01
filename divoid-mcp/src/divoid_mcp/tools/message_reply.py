"""Explicit recipient-authorized external replies and receipt inspection."""

from __future__ import annotations

from typing import Any
from uuid import UUID

import mcp.server.fastmcp as fastmcp

from .. import http_client
from ..config import DivoidConfig
from ..errors import (
    database_busy,
    disclosable_error_body,
    make_error_content,
    map_http_error,
    map_unreachable,
    map_unreadable,
    settles_outcome,
)


_IF_UNKNOWN = "Inspect reply status; do not resend automatically."
_NOT_FOUND = "No eligible reply route exists for this authenticated recipient."


async def _execute(
    message_id: int, config: DivoidConfig, body: str | None = None, reply_id: str | None = None,
    *, send: bool = False, format: str | None = None, card: dict[str, Any] | None = None,
    mentions: list[dict[str, str]] | None = None, file: dict[str, Any] | None = None,
) -> dict[str, Any]:
    if isinstance(message_id, bool) or not isinstance(message_id, int) or message_id <= 0:
        return {"isError": True, "content": make_error_content(
            "invalid_message_id", "message_id must be a positive integer.",
        )}
    formatted = format is not None or card is not None or mentions is not None
    if send and formatted:
        effective_format = "markdown" if format is None else format
        valid = effective_format in ("markdown", "adaptiveCard", "blockKit", "file")
        if effective_format == "markdown":
            valid = valid and isinstance(body, str) and bool(body.strip()) and card is None
        elif effective_format == "file":
            valid = valid and isinstance(file, dict) and reply_id is not None and card is None and mentions is None
        else:
            valid = valid and isinstance(card, dict) and body is None
        if valid and isinstance(body, str):
            try:
                body.encode("utf-8")
            except UnicodeError:
                valid = False
        if not valid:
            return {"isError": True, "content": make_error_content(
                "invalid-body", "Markdown requires body and no card; adaptiveCard and blockKit require card and no body.",
            )}
    if send and not formatted:
        try:
            valid = isinstance(body, str) and bool(body.strip()) and len(body.encode("utf-8")) <= 16 * 1024
        except UnicodeError:
            valid = False
        if not valid:
            return {"isError": True, "content": make_error_content(
                "invalid_reply_body", "body must be nonblank UTF-8 text of at most 16 KiB.",
            )}
    key = None
    if reply_id is not None:
        try:
            identifier = UUID(reply_id)
            if not identifier.int:
                raise ValueError("zero UUID")
            key = str(identifier)
        except (ValueError, TypeError, AttributeError):
            return {"isError": True, "content": make_error_content(
                "invalid_reply_id", "reply_id must be a nonzero UUID; never omit or change it to retry.",
            )}
    route = f"messages/{message_id}/reply" if key is None else f"messages/{message_id}/replies"
    payload: dict[str, Any] = {} if key is None else {"replyId": key}
    for name, value in (("body", body), ("format", format), ("card", card), ("mentions", mentions), ("file", file)):
        if value is not None:
            payload[name] = value
    if key is not None and not send:
        route += f"/{key}"
    context = "reply to original external conversation" if send else "inspect message reply"
    try:
        response = await http_client.post_json(route, payload) if send \
            else await http_client.get(route)
    except http_client.DiVoidUnreachable as exc:
        code, message = map_unreachable(exc, config.api_key, context, _IF_UNKNOWN)
        return {"isError": True, "content": make_error_content(code, message)}
    if not response.ok:
        repeatable = format != "file" and database_busy(response.body)
        shown = disclosable_error_body(response.status, response.body) \
            if formatted and not repeatable else response.body
        code, message = map_http_error(response.status, shown, config.api_key, context,
            not_found_explanation=_NOT_FOUND if key is not None
            else f"{_NOT_FOUND} A Slack message is answered only with a saved reply_id.",
            if_unknown=_IF_UNKNOWN if send and not settles_outcome(response.body) else None)
        selected: dict[str, Any] = {}
        try:
            fields = response.json()
            for name in ("slackCode", "teamsCode") if formatted else ("slackCode",):
                upstream = fields.get(name)
                if isinstance(upstream, str) and 0 < len(upstream) <= 128 and all(c.isascii() and (c.isalnum() or c in "_.-") for c in upstream):
                    selected[name] = upstream
            for name in ("retryAfter", "teamsStatus") if formatted else ("retryAfter",):
                if isinstance(fields.get(name), int) and not isinstance(fields[name], bool):
                    selected[name] = fields[name]
            refused = fields.get("refusedText")
            if isinstance(refused, str) and 0 < len(refused) <= 64:
                selected["refusedText"] = refused
                message += f" Refused part of the text: {refused} Rewrite it and send again."
            if formatted and fields.get("code") in {"invalid-body", "mention-mismatch", "teams-rejected", "teams-unavailable", "reply_conflict", "reply_outcome_unknown", "reply_unavailable", "reply_in_progress", "send-outcome-unknown", "reply_failed", "reply_rate_limited", "file_not_staged", "invalid-file", "file_too_large"}:
                code = fields["code"]
        except (ValueError, TypeError, AttributeError):
            pass
        return {"isError": True, "content": make_error_content(code, message),
                "http_status": response.status, **selected}
    if not send:
        return response.json()
    try:
        return response.json()
    except ValueError as exc:
        code, message = map_unreadable(exc, config.api_key, context, _IF_UNKNOWN)
        return {"isError": True, "content": make_error_content(code, message)}


def register(mcp_server: fastmcp.FastMCP) -> None:
    """Register explicit reply and status tools."""
    config: DivoidConfig = mcp_server.config  # type: ignore[attr-defined]

    @mcp_server.tool(description=(
        "Without reply_id, send the legacy ONE final reply; with reply_id, send one independently "
        "idempotent logical reply to the same originating Teams or Slack conversation of an "
        "inbox message. A Slack message is answered only with a saved reply_id; the reply goes into "
        "the message's thread in channels and stays flat in direct and group messages outside a "
        "thread. Slack takes markdown of at most 12000 characters, or format blockKit for buttons and "
        "form fields: card={blocks: [...], text: fallback shown in notifications} and no body. Slack "
        "takes no Adaptive Card, and Teams takes no blockKit. A Slack file reply takes no mentions and "
        "body is its optional description. Slack notifies only the "
        "users declared in mentions, with their Slack user id as id; in blockKit write them as "
        "<at>Name</at> in the card text or in mrkdwn/markdown text, or as <@id> or a rich text user "
        "element. A click on a button (not a link button, and not a select or checkbox change alone) "
        "arrives as a new inbox message with the form values; its message timestamp equals this "
        "reply's outboundActivityId. Requires the original enabled recipient's write permission and explicit "
        "caller intent within the originating task; inbox arrival alone grants no other external "
        "send authority. Supply message_id, body and optional reply_id, never a destination. With all new fields omitted, maximum body16KiB "
        "UTF-8. Optional format markdown sends extendedmarkdown, including fenced code; adaptiveCard requires a card object/version through1.6 and no body. Optional mentions {id,name} must match literal <at>Name</at> tags. Formatted final message ceiling80000UTF8bytes. Sent confirms Connector acceptance, not client display. An identical Sent retry "
        "returns its receipt. Legacy different final text conflicts after Sent; UUID payload is immutable in every state. For acknowledgment, "
        "answer and delayed relay, persist a distinct nonzero UUID and exact payload for each NEW stage "
        "before its first attempt; reuse that same key/payload for reconciliation. Never generate a new "
        "key for a retry or omit it as fallback on an old server. Failed permits only an understood "
        "explicit retry, never an automatic retry. Sending/Unknown may have been "
        "accepted externally: inspect status and reconcile, never resend automatically. "
        "For format=file require reply_id and contained file_path; optional file_name/file_content_type, max62586880bytes. "
        "In Teams, personal native consent is separate from upload and final Connector acceptance. In Slack the "
        "file appears only when the reply is sent. File failures never auto-replay. "
        "Per #435, save message_id in authorized work before consuming/deleting the inbox item; "
        "its private return route remains eligible for 30 days after consumption."
    ))
    async def divoid_reply_message(message_id: int, body: str | None = None, reply_id: str | None = None,
                                   format: str | None = None, card: dict[str, Any] | None = None,
                                   mentions: list[dict[str, str]] | None = None, file_path: str | None = None,
                                   file_name: str | None = None, file_content_type: str | None = None) -> dict[str, Any]:
        file = None
        if format == "file":
            try:
                key = str(UUID(reply_id))
                if not UUID(key).int or isinstance(message_id, bool) or not isinstance(message_id, int) or message_id <= 0 or file_path is None or card is not None or mentions is not None:
                    raise ValueError()
            except (ValueError, TypeError, AttributeError):
                return {"isError": True, "content": make_error_content("invalid-body", "File replies require the original message_id, saved nonzero reply_id and file_path.")}
            from .teams_stage_file import stage
            staged = await stage(f"messages/{message_id}/replies/{key}/file", file_path, file_name, file_content_type, config.api_key)
            if staged.get("isError"):
                return staged
            file = staged["file"]
        elif any(value is not None for value in (file_path, file_name, file_content_type)):
            return {"isError": True, "content": make_error_content("invalid-body", "File arguments require format=file.")}
        return await _execute(message_id, config, body, reply_id, send=True, format=format, card=card, mentions=mentions, file=file)

    @mcp_server.tool(description=(
        "Without reply_id, inspect the legacy ONE-final receipt; with reply_id, inspect that saved "
        "logical reply UUID only. Inspect the original recipient-authorized receipt after a timeout or "
        "later response. Returns only messageId, optional replyId, transport, state, confirmed outboundActivityId "
        "and, for Slack, the slackCode of a send which was not confirmed. "
        "Requires the original enabled recipient's read permission. Sending/Unknown is uncertain "
        "and must not cause automatic resend. Failed retries require explicit authorization after "
        "understanding the failure. Never change/omit a key to retry or fall back on an old server. "
        "A missing logical receipt is 404 and never creates a send. Works after #435 inbox consumption for 30 days; "
        "save message_id in the authorized task before deleting the inbox item."
    ))
    async def divoid_get_message_reply(message_id: int, reply_id: str | None = None) -> dict[str, Any]:
        return await _execute(message_id, config, reply_id=reply_id)
