"""
Tool registry for divoid-mcp.

Importing this module registers all tools with the MCP server instance.
Call register_tools(mcp_server) from server.py bootstrap.
"""

from __future__ import annotations

import logging

import mcp.server.fastmcp as fastmcp

logger = logging.getLogger(__name__)


def register_tools(mcp_server: fastmcp.FastMCP) -> None:
    """Register all tools with the MCP server."""
    from .node_hooks import register as register_node_hooks
    from .message_reply import register as register_message_reply
    from .teams import register as register_teams
    from .teams_send import register as register_teams_send
    from .teams_activity import register as register_teams_activity
    from .teams_download_attachment import register as register_teams_download_attachment
    from .slack_activity import register as register_slack_activity
    from .slack_directory import register as register_slack_directory
    from .slack_download_attachment import register as register_slack_download_attachment
    from .slack_send import register as register_slack_send
    from .search import register as register_search
    from .get_node import register as register_get_node
    from .get_content import register as register_get_content
    from .link_nodes import register as register_link_nodes
    from .create_task import register as register_create_task
    from .create_documentation import register as register_create_documentation
    from .create_session_log import register as register_create_session_log
    from .create_node import register as register_create_node
    from .resolve_user import register as register_resolve_user
    from .create_enrollment import register as register_create_enrollment
    from .send_message import register as register_send_message
    from .list_messages import register as register_list_messages
    from .list_nodes import register as register_list_nodes
    from .patch_node import register as register_patch_node
    from .patch_link import register as register_patch_link
    from .set_status import register as register_set_status
    from .set_content import register as register_set_content
    from .get_links import register as register_get_links
    from .delete_message import register as register_delete_message
    from .delete_node import register as register_delete_node
    from .unlink_nodes import register as register_unlink_nodes
    from .edit_content import register as register_edit_content
    from .download_content import register as register_download_content

    register_node_hooks(mcp_server)
    register_message_reply(mcp_server)
    register_teams(mcp_server)
    register_teams_send(mcp_server)
    register_teams_activity(mcp_server)
    register_teams_download_attachment(mcp_server)
    register_slack_activity(mcp_server)
    register_slack_directory(mcp_server)
    register_slack_download_attachment(mcp_server)
    register_slack_send(mcp_server)
    register_search(mcp_server)
    register_get_node(mcp_server)
    register_get_content(mcp_server)
    register_link_nodes(mcp_server)
    register_unlink_nodes(mcp_server)
    register_create_task(mcp_server)
    register_create_documentation(mcp_server)
    register_create_session_log(mcp_server)
    register_create_node(mcp_server)
    register_resolve_user(mcp_server)
    register_create_enrollment(mcp_server)
    register_send_message(mcp_server)
    register_list_messages(mcp_server)
    register_delete_message(mcp_server)
    register_delete_node(mcp_server)
    register_list_nodes(mcp_server)
    register_patch_node(mcp_server)
    register_patch_link(mcp_server)
    register_set_status(mcp_server)
    register_set_content(mcp_server)
    register_get_links(mcp_server)
    register_edit_content(mcp_server)
    register_download_content(mcp_server)

    logger.info("Registered MCP tools: read-side + link/unlink/patch-link + composite writes + messaging + list + primitives + content-edit + delete-node + download-content + node-hooks.")
