"""
divoid_get_node — fetch a single node's properties by id.

Wraps GET /api/nodes/{id}. Returns id, type, name, status, contentType,
substance, x, y, access, ownerId, organizationId, created, lastUpdate, skipEmbedding.
Does NOT return the content body — use divoid_get_content for that.

Architecture reference: §8.2
"""

from __future__ import annotations

import logging
from typing import Any

import mcp.server.fastmcp as fastmcp

from .. import http_client
from ..config import DivoidConfig
from ..errors import make_error_content, map_http_error, map_unreachable
from ._node_status import add_incoming_edges, is_left_out

logger = logging.getLogger(__name__)

_TOOL_DESCRIPTION = """\
Fetch a single node's properties (id, type, name, status, severity, refinement, \
rootNodeId, contentType, substance, position, access, ownerId, organizationId, \
created, lastUpdate, skipEmbedding). Use this \
when you have a node id (from search results, a link, a memory pointer) and need \
its metadata. For the content body, use divoid_get_content separately — properties \
and content are intentionally split because content can be large and is not \
always needed. substance is the client-written condensed form of the node's \
content, returned as null when no client has written one. organizationId is the \
nullable server-owned organization, also null when an older backend omits it. When \
status is one of those divoid_search leaves out by default (setting \
DIVOID_MCP_EXCLUDED_STATUSES), link_details lists the labelled edges pointing at this \
node: a supersedes edge names in source_id the node to read instead.\
"""


def register(mcp_server: fastmcp.FastMCP) -> None:
    config: DivoidConfig = mcp_server.config  # type: ignore[attr-defined]

    @mcp_server.tool(description=_TOOL_DESCRIPTION)
    async def divoid_get_node(id: int) -> dict[str, Any]:
        """
        Fetch a single node's properties by id.

        Args:
            id: The node id. Must be a positive integer. Returns id, type, name,
                status, severity, refinement, rootNodeId, contentType, substance, x, y, access,
                ownerId, organizationId, created, lastUpdate, skipEmbedding. rootNodeId
                is null for ungrouped nodes. organizationId is the nullable server-owned
                organization, also null when an older backend does not report it.
                substance is null when no client has written one.
                skipEmbedding is true when the node is opted out of semantic search,
                and null when the backend does not report it.
                For a left-out status, link_details holds the labelled edges pointing
                at the node, when there are any.
        """
        if id < 1:
            return {
                "isError": True,
                "content": make_error_content("divoid_bad_request", "id must be a positive integer."),
            }

        logger.info("divoid_get_node id=%d", id)

        try:
            result = await http_client.get(f"nodes/{id}")
        except http_client.DiVoidUnreachable as exc:
            code, msg = map_unreachable(exc, config.api_key, "divoid_get_node")
            logger.warning("divoid_get_node id=%d err=%s", id, code)
            return {"isError": True, "content": make_error_content(code, msg)}

        if not result.ok:
            code, msg = map_http_error(result.status, result.body, config.api_key, "divoid_get_node")
            logger.info("divoid_get_node id=%d err=%s status=%d", id, code, result.status)
            return {"isError": True, "content": make_error_content(code, msg)}

        data = result.json()
        logger.info("divoid_get_node id=%d ok type=%s name=%r", id, data.get("type"), data.get("name"))

        response = {
            "id": data.get("id"),
            "type": data.get("type"),
            "name": data.get("name"),
            "status": data.get("status"),
            "severity": data.get("severity"),
            "refinement": data.get("refinement"),
            "rootNodeId": data.get("rootNodeId"),
            "contentType": data.get("contentType"),
            "substance": data.get("substance"),
            "x": data.get("x"),
            "y": data.get("y"),
            "access": data.get("access"),
            "ownerId": data.get("ownerId"),
            "organizationId": data.get("organizationId"),
            "created": data.get("created"),
            "lastUpdate": data.get("lastUpdate"),
            "skipEmbedding": data.get("skipEmbedding"),
        }
        if is_left_out(response["status"], config.excluded_statuses):
            return await add_incoming_edges(response, id, config, "divoid_get_node")
        return response
