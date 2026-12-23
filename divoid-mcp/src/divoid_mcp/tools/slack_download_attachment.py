"""Fetch one file of a received Slack message to a local path."""

from __future__ import annotations

from typing import Any

import mcp.server.fastmcp as fastmcp

from ..config import DivoidConfig
from .teams_download_attachment import _execute


def register(mcp_server: fastmcp.FastMCP) -> None:
    """Register the contained Slack file download."""
    config: DivoidConfig = mcp_server.config  # type: ignore[attr-defined]

    @mcp_server.tool(description=(
        "Download one file of a received Slack message by saved message_id and its zero-based index "
        "in the attachments of divoid_slack_get_activity to path. Original recipient only. Streams "
        "UNTRUSTED bytes without executing, unpacking or converting them; files up to 62586880 bytes "
        "which Slack itself keeps. Path must pass configured filesystem containment and "
        "sensitive-path refusal. Requires secure POSIX directory descriptors or local Windows NTFS "
        "native handles; unsupported runtimes/volumes are refused before HTTP. The file is published "
        "only after complete length/SHA256 verification; a failure keeps an existing destination. "
        "No Slack URLs or binary tool text."
    ))
    async def divoid_slack_download_attachment(message_id: int, index: int, path: str) -> dict[str, Any]:
        return await _execute(message_id, index, path, config, "slack")
