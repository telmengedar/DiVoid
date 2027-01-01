"""
Error types and HTTP-to-MCP error mapping for divoid-mcp.

InvariantViolation is raised by the invariant guard in composite tools
before any HTTP call. The tool dispatcher catches it and returns a
structured MCP error envelope.

error_mapper translates (http_status, response_body) into the same
structured shape. The api key is never included in any output branch.
"""

from __future__ import annotations

import json
import logging
from typing import Any

logger = logging.getLogger(__name__)


OUTCOME_UNKNOWN = "divoid_outcome_unknown"
DATABASE_BUSY = "divoid_database_busy"

_OUTCOME_UNKNOWN = (
    "The outcome is unknown: DiVoid may or may not have applied this write and may still be "
    "applying it."
)

_NO_CERTAIN_LIMIT = (
    "may still be on its way: writes have taken almost two minutes and no limit is certain. "
    "Wait at least five minutes,"
)
READ_BACK = (
    "Do not repeat it blindly. Read the target first. A missing change "
    f"{_NO_CERTAIN_LIMIT} read again and retry only if it is still missing."
)
CREATED_NODE = (
    "Do not create it again blindly. Look for it with divoid_list by name. A missing node "
    f"{_NO_CERTAIN_LIMIT} look again and retry only if it is still missing."
)
SENT_MESSAGE = (
    "Do not send it again: no DiVoid tool shows a sent message, so not finding it proves "
    "nothing. Report the delivery as unconfirmed."
)
ENROLLMENT = (
    "Do not create another enrollment: no DiVoid tool lists them and the token of this one is "
    "lost. Ask an admin to check the API keys."
)

_DEFINITE_CODES = (
    "authorization_unavailable",
    "teams-unavailable",
    "send_unavailable",
    "reply_unavailable",
    "send_failed",
    "reply_failed",
)


class InvariantViolation(Exception):
    """
    Raised when a tool call violates a DiVoid structural invariant.

    code:    stable machine-readable code (e.g. 'content_required')
    message: human-readable explanation with actionable hint
    """

    def __init__(self, code: str, message: str) -> None:
        super().__init__(message)
        self.code = code
        self.message = message


def make_error_content(code: str, message: str) -> list[dict[str, Any]]:
    """Return the MCP 'content' array for an error response."""
    return [{"type": "text", "text": f"{code}: {message}"}]


def backend_error_text(body: bytes) -> str:
    """
    Return the 'text' field of the backend's error envelope.

    Returns an empty string when the body is not JSON, not an object, or has
    no string 'text' field. Never raises.
    """
    try:
        data = json.loads(body.decode("utf-8"))
    except Exception:
        return ""
    if not isinstance(data, dict):
        return ""
    text = data.get("text")
    return text if isinstance(text, str) else ""


def disclosable_error_body(status: int, body: bytes) -> bytes:
    """
    Return the part of a failed answer which a formatted reply or a file staging may show.

    A 500 keeps its body, a 4xx keeps only the envelope's 'text', anything else keeps nothing.
    """
    if status == 500:
        return body
    if 400 <= status < 500:
        return backend_error_text(body).encode("utf-8", errors="replace")
    return b""


def map_http_error(
    status: int,
    body: bytes,
    api_key: str,
    context: str = "",
    not_found_explanation: str | None = None,
    if_unknown: str | None = None,
) -> tuple[str, str]:
    """
    Translate an HTTP error status + body into (code, message).

    api_key is passed so we can redact it from any body text, as a
    defence-in-depth measure (the primary defence is never putting it there).

    not_found_explanation replaces the default node-oriented sentence on a 404
    when the call site knows its 404 is about something else. The code stays
    node_not_found. Ignored for every other status.

    if_unknown is given for a request which changes something: a 5xx then leaves its outcome
    unknown unless the backend's code settles it, and if_unknown says what to do about it.
    Its database_busy code settles that this one request did nothing and can be repeated.

    Returns (code, human_readable_message).
    """
    # Decode body for the message; strip the api key just in case.
    try:
        body_text = body.decode("utf-8", errors="replace")
    except Exception:
        body_text = repr(body[:200])

    body_text = _redact(body_text, api_key)

    prefix = f"{context}: " if context else ""

    if status == 401:
        return (
            "divoid_unauthorized",
            f"{prefix}DiVoid rejected the request as unauthorized (401). The API key may "
            "be invalid or expired. Check the credentials this server was started with -- "
            "DIVOID_MCP_API_KEY in the MCP client's env block, or the fallback credentials "
            "file. The startup log line \"Config loaded: source=...\" names which one was "
            "used.",
        )

    if status == 404:
        explanation = not_found_explanation or (
            "The node does not exist, or the caller's access "
            "does not permit this operation on it (DiVoid answers 404 for per-node access "
            "denials so that non-readers cannot learn a node exists)."
        )
        return ("node_not_found", f"{prefix}DiVoid returned 404. {explanation}")

    if if_unknown and database_busy(body):
        return (
            DATABASE_BUSY,
            f"{prefix}DiVoid was too busy to carry out this request ({status} database_busy). "
            "Nothing was written or sent by it and it can be repeated unchanged, with the same "
            "send_id or reply_id where it has one.",
        )

    if if_unknown and status >= 500 and not settles_outcome(body):
        return (
            OUTCOME_UNKNOWN,
            f"{prefix}DiVoid returned a server error ({status}). Body: {body_text[:200]} "
            f"{_OUTCOME_UNKNOWN} {if_unknown}",
        )

    if status >= 500:
        return (
            "divoid_server_error",
            f"{prefix}DiVoid returned a server error ({status}). Body: {body_text[:200]}",
        )

    # 4xx other than 401/404
    return (
        "divoid_bad_request",
        f"{prefix}DiVoid returned {status}. Body: {body_text[:400] or '(no reason given)'}",
    )


def map_unreachable(
    exc: Exception, api_key: str, context: str = "", if_unknown: str = READ_BACK
) -> tuple[str, str]:
    """Translate a network/timeout exception into (code, message)."""
    msg = _redact(str(exc), api_key)
    prefix = f"{context}: " if context else ""
    if getattr(exc, "outcome_unknown", False):
        return (
            OUTCOME_UNKNOWN,
            f"{prefix}No answer from DiVoid ({msg}). {_OUTCOME_UNKNOWN} {if_unknown}",
        )
    return (
        "divoid_unreachable",
        f"{prefix}Could not reach DiVoid: {msg}",
    )


def map_unreadable(
    exc: Exception, api_key: str, context: str, if_unknown: str = READ_BACK
) -> tuple[str, str]:
    """Translate a successful write answer which could not be read into (code, message)."""
    msg = _redact(f"{type(exc).__name__}: {exc}", api_key)
    return (
        OUTCOME_UNKNOWN,
        f"{context}: Could not read DiVoid's answer ({msg}). {_OUTCOME_UNKNOWN} {if_unknown}",
    )


def settles_outcome(body: bytes) -> bool:
    """Whether a failed answer carries a backend code which settles that nothing was applied."""
    return _backend_code(body) in _DEFINITE_CODES


def database_busy(body: bytes) -> bool:
    """Whether a failed answer says the database was too busy to carry out the request."""
    return _backend_code(body) == "database_busy"


def _backend_code(body: bytes) -> Any:
    try:
        return json.loads(body).get("code")
    except (ValueError, AttributeError):
        return None


def _redact(text: str, api_key: str) -> str:
    """Remove any occurrence of the api key from text."""
    if api_key and api_key in text:
        text = text.replace(api_key, "***")
    return text
