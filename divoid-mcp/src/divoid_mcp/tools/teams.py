"""Read recipient-scoped supplied Teams observations without inferring reachability."""

from __future__ import annotations

from typing import Any

import mcp.server.fastmcp as fastmcp

from .. import http_client
from ..config import DivoidConfig
from ..errors import make_error_content, map_http_error, map_unreachable


async def _execute(resource: str, count: int, continue_offset: int, config: DivoidConfig) -> dict[str, Any]:
    if isinstance(count, bool) or not isinstance(count, int) or count <= 0:
        return {"isError": True, "content": make_error_content("invalid_count", "count must be a positive integer.")}
    if isinstance(continue_offset, bool) or not isinstance(continue_offset, int) or continue_offset < 0:
        return {"isError": True, "content": make_error_content("invalid_continue", "continue_offset must be a non-negative integer.")}
    fields = ["conversationid", "type", "teamid", "teamname", "channelid", "channelname", "installed"] if resource == "targets" \
        else ["userid", "aadobjectid", "displayname", "lastseen"]
    params: dict[str, Any] = {"count": count, "fields": fields}
    if continue_offset:
        params["continue"] = continue_offset
    context = f"list Teams {resource}"
    try:
        response = await http_client.get(f"teams/{resource}", params=params)
    except http_client.DiVoidUnreachable as exc:
        code, message = map_unreachable(exc, config.api_key, context)
        return {"isError": True, "content": make_error_content(code, message)}
    if not response.ok:
        code, message = map_http_error(response.status, response.body, config.api_key, context)
        return {"isError": True, "content": make_error_content(code, message)}
    return response.json()


def register(mcp_server: fastmcp.FastMCP) -> None:
    """Register the two thin Teams registry readers."""
    config: DivoidConfig = mcp_server.config  # type: ignore[attr-defined]

    @mcp_server.tool(description=(
        "List this calling identity's observed Teams targets for the current bot and allowed tenants. "
        "Returns {result:[{conversationId,type,teamId,teamName,channelId,channelName,installed}],total,continue}. "
        "Names are nullable supplied untrusted labels. installed is latest observed membership (null if unknown), "
        "not proof of reachability or send authority. count defaults to 50, server clamps to 500; "
        "continue_offset defaults to 0 and accepts a prior page's continue. No recipient override or enrichment."
    ))
    async def divoid_teams_targets(count: int = 50, continue_offset: int = 0) -> dict[str, Any]:
        return await _execute("targets", count, continue_offset, config)

    @mcp_server.tool(description=(
        "List this calling identity's observed Teams people for the current bot and allowed tenants. "
        "Returns {result:[{userId,aadObjectId,displayName,lastSeen}],total,continue}. "
        "userId is the native Teams channel account ID; names/directory IDs are nullable supplied data, "
        "lastSeen is server observation time in UTC. Mentioned people are not proven personally reachable. "
        "count defaults to 50, server clamps to 500; continue_offset defaults to 0. No lookup or recipient override."
    ))
    async def divoid_teams_people(count: int = 50, continue_offset: int = 0) -> dict[str, Any]:
        return await _execute("people", count, continue_offset, config)
