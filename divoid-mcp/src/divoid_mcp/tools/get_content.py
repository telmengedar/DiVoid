"""
divoid_get_content — fetch the text body of a node, decoded as UTF-8.

Wraps GET /api/nodes/{id}/content. Returns the body verbatim as a string.
Non-text content types produce a structured error rather than binary noise.
with_line_numbers=True returns a 1-based numbered rendering instead, split on
'\\n' only to match Backend/Models/Nodes/ContentEditor.cs's line model.

Architecture reference: §8.3
"""

from __future__ import annotations

import logging
from typing import Any

import mcp.server.fastmcp as fastmcp

from .. import http_client
from ..config import DivoidConfig
from ..errors import backend_error_text, make_error_content, map_http_error, map_unreachable
from ._node_status import add_status

logger = logging.getLogger(__name__)

_TOOL_DESCRIPTION = """\
Fetch the content body of a node, decoded as a UTF-8 string. Use this on \
documentation, task, bug, session-log, and chat nodes after you've identified \
them via search or divoid_get_node. Returns the body verbatim (no further \
processing). If the node has no content the result has content="" and \
content_type=null — that is itself a signal: per DiVoid structural conventions \
(#493 §4), content-required types should never be empty. Set with_line_numbers=True \
to get a 1-based numbered rendering instead ("N\\tline text" per row) so \
divoid_edit_content's line ops (replace_lines, delete_lines, insert_before_line) can \
be addressed against ground truth instead of a hand-derived line count, and the text of \
the rows can be given as their "expected"; the response \
then also carries line_count. Each displayed row has its own trailing newline \
stripped; divoid_edit_content terminates a non-empty replace_lines/insert_before_line \
value automatically, so it need not carry its own trailing "\\n". No effect when the \
node has no content or non-text content. The result carries the node's status. When \
that status is one of those divoid_search leaves out by default (setting \
DIVOID_MCP_EXCLUDED_STATUSES), link_details lists the labelled edges pointing at this \
node: a supersedes edge names in source_id the node to read instead.\
"""

# Content-type prefixes considered text (safe to decode as UTF-8).
_TEXT_PREFIXES = (
    "text/",
    "application/json",
    "application/xml",
    "application/javascript",
    "application/typescript",
)


def _number_lines(text: str) -> tuple[str, int]:
    """1-based numbered rendering of text ("N\\tline" per row), split on '\\n' only —
    matching Backend/Models/Nodes/ContentEditor.cs's BuildLineOffsets. Returns
    (numbered_text, line_count)."""
    lines = text.split("\n")
    numbered = "\n".join(f"{i}\t{line}" for i, line in enumerate(lines, start=1))
    return numbered, len(lines)


def register(mcp_server: fastmcp.FastMCP) -> None:
    config: DivoidConfig = mcp_server.config  # type: ignore[attr-defined]

    @mcp_server.tool(description=_TOOL_DESCRIPTION)
    async def divoid_get_content(id: int, with_line_numbers: bool = False) -> dict[str, Any]:
        """
        Fetch the content body of a node, decoded as a UTF-8 string.

        Args:
            id: The node id whose content body to fetch. Must be a positive integer.
            with_line_numbers: When True, return a 1-based numbered rendering
                ("N\\tline text" per row) instead of the raw body, plus a
                line_count field. Each row's own trailing newline is stripped;
                divoid_edit_content terminates a non-empty replace_lines/
                insert_before_line value automatically, so it need not carry
                its own trailing "\\n". No effect when the node has no content
                or non-text content.

        The result also carries status, and for a left-out status link_details with
        the labelled edges pointing at the node, when there are any.
        """
        if id < 1:
            return {
                "isError": True,
                "content": make_error_content("divoid_bad_request", "id must be a positive integer."),
            }

        logger.info("divoid_get_content id=%d with_line_numbers=%s", id, with_line_numbers)

        try:
            result = await http_client.get(f"nodes/{id}/content")
        except http_client.DiVoidUnreachable as exc:
            code, msg = map_unreachable(exc, config.api_key, "divoid_get_content")
            logger.warning("divoid_get_content id=%d err=%s", id, code)
            return {"isError": True, "content": make_error_content(code, msg)}

        # 404 on the content endpoint covers two distinct cases:
        #   (a) Node does not exist or is not readable -> a node_not_found error
        #   (b) Node exists but has no content -> body text contains "has no content"
        # (b) is a valid empty-content signal; (a) is a hard error.
        if result.status == 404 and "has no content" in backend_error_text(result.body):
            logger.info("divoid_get_content id=%d → empty (node has no content)", id)
            empty = {"id": id, "content": "", "content_type": None, "byte_length": 0}
            return await add_status(empty, id, config, "divoid_get_content")

        if not result.ok:
            code, msg = map_http_error(result.status, result.body, config.api_key, "divoid_get_content")
            logger.info("divoid_get_content id=%d err=%s status=%d", id, code, result.status)
            return {"isError": True, "content": make_error_content(code, msg)}

        content_type = result.headers.get("content-type", "")
        byte_length = len(result.body)

        # Check if the content is text before decoding.
        is_text = not content_type or any(
            content_type.lower().startswith(p) for p in _TEXT_PREFIXES
        )

        if not is_text:
            logger.info(
                "divoid_get_content id=%d content_type=%r is not text; returning error",
                id, content_type,
            )
            return {
                "isError": True,
                "content": make_error_content(
                    "content_not_text",
                    f"Node {id} has non-text content (content-type: {content_type!r}). "
                    f"Byte length: {byte_length}. Use raw HTTP if you need binary content.",
                ),
            }

        try:
            decoded = result.body.decode("utf-8")
        except UnicodeDecodeError:
            logger.warning("divoid_get_content id=%d UTF-8 decode failed, byte_length=%d", id, byte_length)
            return {
                "isError": True,
                "content": make_error_content(
                    "content_decode_failed",
                    f"Node {id} content could not be decoded as UTF-8 despite text content-type "
                    f"({content_type!r}). Byte length: {byte_length}.",
                ),
            }

        logger.info(
            "divoid_get_content id=%d ok content_type=%r byte_length=%d",
            id, content_type, byte_length,
        )

        response = {
            "id": id,
            "content": decoded,
            "content_type": content_type or None,
            "byte_length": byte_length,
        }
        if with_line_numbers:
            response["content"], response["line_count"] = _number_lines(decoded)

        return await add_status(response, id, config, "divoid_get_content")
