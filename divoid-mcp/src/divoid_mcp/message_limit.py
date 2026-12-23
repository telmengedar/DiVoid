"""
Upper bound on the size of a tool answer on the wire.

An MCP client reading stdio buffers until the newline that ends a message and drops the
connection when that buffer passes its limit (16 MB in Claude Code), which takes every
DiVoid tool away from the session. The bound therefore sits on the CallToolRequest
handler, behind which every tool, argument error and unknown tool name ends up, and
measures the line as the SDK will serialize it: a tool returning a dict is sent twice
(indented JSON text inside a JSON string, plus structuredContent), so the line is a
multiple of the data it carries.
"""

from __future__ import annotations

import logging

from mcp import types
from mcp.server.lowlevel import Server
from mcp.types import RequestId

logger = logging.getLogger(__name__)

MAX_MESSAGE_BYTES = 15_000_000

_BODY_BY_NODE = (
    "Fetch one body at a time with divoid_get_content(id), or write it to a file with "
    "divoid_download_content(node_id, path) and read the file in parts."
)
_TEAMS_PAGING = "Ask for a smaller count and page on with continue_offset."
_SLACK_PAGING = "Ask for a smaller count and page on with continue_cursor."

_HOW_TO_GET_LESS = {
    "divoid_list": (
        "Ask for a smaller count and page on with continue_cursor, leave out "
        "include_content, include_links and include_link_details, or name fewer fields. "
        + _BODY_BY_NODE
    ),
    "divoid_search": (
        "Ask for a smaller count, or leave out include_content, include_links and "
        "include_link_details. " + _BODY_BY_NODE
    ),
    "divoid_get_content": (
        "Write the body to a file with divoid_download_content(node_id, path) and read "
        "the file in parts."
    ),
    "divoid_get_node": (
        "Use divoid_list(id=[<id>], fields=[\"id\",\"type\",\"name\",\"status\"]), which "
        "leaves out the large properties."
    ),
    "divoid_get_links": (
        "Ask for a smaller count and page on with continue_cursor, or pass fewer ids."
    ),
    "divoid_list_messages": "Ask for a smaller count and page on with continue_offset.",
    "divoid_list_node_hooks": "Filter by node_id or user_id.",
    "divoid_teams_targets": _TEAMS_PAGING,
    "divoid_teams_people": _TEAMS_PAGING,
    "divoid_slack_targets": _SLACK_PAGING,
    "divoid_slack_people": _SLACK_PAGING,
}

_NO_PAGING = "This tool has no paging; repeating the call gives the same result."

_READ_WITHOUT_PAGING = frozenset(
    {
        "divoid_resolve_user",
        "divoid_get_message_reply",
        "divoid_get_teams_send",
        "divoid_teams_get_activity",
        "divoid_teams_get_attachment",
        "divoid_slack_get_activity",
        "divoid_get_slack_send",
    }
)

_ALREADY_EXECUTED = (
    "The call was already processed and may have taken effect. Do not repeat it before "
    "checking "
)

_CHECK_STATE = "the current state, for example with divoid_get_node or divoid_list."

_HOW_TO_CHECK = {
    "divoid_slack_send": (
        "the saved receipt with divoid_get_slack_send(send_id), and never use a new send_id."
    ),
}


def bound_tool_results(server: Server) -> None:
    """Wraps the server's tool-call handler so that an oversized answer is replaced by a
    short error saying how to get the data in pieces."""
    handle = server.request_handlers[types.CallToolRequest]

    async def bounded(request: types.CallToolRequest) -> types.ServerResult:
        result = await handle(request)
        size = wire_size(result, server.request_context.request_id)
        if size <= MAX_MESSAGE_BYTES:
            return result
        name = request.params.name
        logger.warning("%s answer withheld: %d bytes on the wire", name, size)
        return _too_large(name, size)

    server.request_handlers[types.CallToolRequest] = bounded


def wire_size(result: types.ServerResult, request_id: RequestId) -> int:
    """Bytes of the newline-terminated line the stdio transport writes for this result
    (mirrors BaseSession._send_response and stdio_server's writer)."""
    response = types.JSONRPCResponse(
        jsonrpc="2.0",
        id=request_id,
        result=result.model_dump(by_alias=True, mode="json", exclude_none=True),
    )
    line = types.JSONRPCMessage(response).model_dump_json(by_alias=True, exclude_none=True)
    return len(line.encode("utf-8")) + 1


def _too_large(name: str, size: int) -> types.ServerResult:
    advice = _HOW_TO_GET_LESS.get(name)
    if advice is None:
        advice = (
            _NO_PAGING if name in _READ_WITHOUT_PAGING
            else _ALREADY_EXECUTED + _HOW_TO_CHECK.get(name, _CHECK_STATE)
        )
    text = (
        f"result_too_large: the answer of {name[:100]} would be {size} bytes on the wire; "
        f"the limit is {MAX_MESSAGE_BYTES}, kept below the size at which a client drops the "
        f"connection. "
        f"Nothing of the answer was sent. {advice}"
    )
    return types.ServerResult(
        types.CallToolResult(content=[types.TextContent(type="text", text=text)], isError=True)
    )
