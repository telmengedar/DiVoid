"""FastMCP dispatch that rejects unknown parameters and preserves nullable text."""

from __future__ import annotations

from collections.abc import Sequence
from typing import Any

from mcp.server.fastmcp import FastMCP
from mcp.server.fastmcp.exceptions import ToolError
from mcp.types import ContentBlock

from .string_preserving_metadata import StringPreservingMetadata


class StrictFastMCP(FastMCP):
    """Validates tool parameter names and keeps nullable string arguments verbatim."""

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
