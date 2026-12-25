"""FastMCP dispatch that rejects unknown parameters, preserves nullable text, flags errors and
bounds answers."""

from __future__ import annotations

from collections.abc import Sequence
from typing import Any

from mcp.server.fastmcp import FastMCP
from mcp.server.fastmcp.exceptions import ToolError
from mcp.types import ContentBlock

from .error_flag import flag_tool_errors
from .message_limit import bound_tool_results
from .string_preserving_metadata import StringPreservingMetadata


class StrictFastMCP(FastMCP):
    """Validates tool parameter names, keeps nullable string arguments verbatim, sets the
    protocol's error flag on failures and never answers a tool call with a message too large
    for the client."""

    def __init__(self, *args: Any, **kwargs: Any) -> None:
        super().__init__(*args, **kwargs)
        flag_tool_errors(self._mcp_server)
        bound_tool_results(self._mcp_server)

    async def call_tool(
        self, name: str, arguments: dict[str, Any]
    ) -> Sequence[ContentBlock] | dict[str, Any]:
        for tool in await self.list_tools():
            if tool.name == name:
                accepted = set(tool.inputSchema.get("properties", {}))
                unknown = sorted(set(arguments) - accepted)
                if unknown:
                    raise ToolError(
                        f"Unknown parameter(s) for {name}: {', '.join(unknown)}. "
                        f"Accepted parameters: {', '.join(sorted(accepted)) or '(none)'}."
                    )
                registered = self._tool_manager.get_tool(name)
                if not isinstance(registered.fn_metadata, StringPreservingMetadata):
                    registered.fn_metadata = StringPreservingMetadata(
                        **registered.fn_metadata.model_dump()
                    )
                break
        return await super().call_tool(name, arguments)
