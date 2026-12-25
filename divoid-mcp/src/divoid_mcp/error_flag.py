"""
Protocol error flag for tool failures.

Tools report a failure by returning a {"isError": True, "content": [...]} envelope as
ordinary data, which the SDK wraps into a successful result. This sets the result's own
flag and leaves what the caller reads untouched.
"""

from __future__ import annotations

from mcp import types
from mcp.server.lowlevel import Server


def flag_tool_errors(server: Server) -> None:
    """Wraps the server's tool-call handler so that a returned error envelope reaches the
    client with isError set."""
    handle = server.request_handlers[types.CallToolRequest]

    async def flagged(request: types.CallToolRequest) -> types.ServerResult:
        result = await handle(request)
        data = result.root.structuredContent
        if data is not None and data.get("isError") is True:
            result.root.isError = True
        return result

    server.request_handlers[types.CallToolRequest] = flagged
