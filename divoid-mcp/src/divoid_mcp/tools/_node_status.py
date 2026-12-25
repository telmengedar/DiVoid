"""Status of a directly read node: design DiVoid #45729 section 8.3."""

from __future__ import annotations

import logging
import re
from typing import Any

from .. import http_client
from ..config import DivoidConfig
from ..errors import make_error_content, map_http_error, map_unreachable
from ._link_details import normalize_labelled_link_details

logger = logging.getLogger(__name__)


def _like_pattern(value: str) -> str:
    """The regular expression for a SQL LIKE value, to be used with fullmatch and DOTALL."""
    wildcards = {"%": ".*", "_": "."}
    return "".join(wildcards.get(char, re.escape(char)) for char in value)


def is_left_out(status: str | None, excluded: tuple[str, ...]) -> bool:
    """Whether a node with this status is left out; no status and an empty one never are.
    With a wildcard anywhere in excluded every value is matched as LIKE, ignoring case;
    otherwise exactly."""
    if not status:
        return False
    if not any("%" in value or "_" in value for value in excluded):
        return status in excluded
    return any(
        re.fullmatch(_like_pattern(value), status, re.IGNORECASE | re.DOTALL)
        for value in excluded
    )


async def add_status(
    response: dict[str, Any], node_id: int, config: DivoidConfig, operation: str
) -> dict[str, Any]:
    """
    Return response extended by the node's status and, for a left-out status, by
    link_details, the labelled edges pointing at the node, when there are any. A failed
    read returns an error envelope instead.
    """
    row, error = await _read_row(node_id, "status", config, operation)
    if error:
        return error

    extended = {**response, "status": row.get("status")}
    if is_left_out(extended["status"], config.excluded_statuses):
        return await add_incoming_edges(extended, node_id, config, operation)
    return extended


async def add_incoming_edges(
    response: dict[str, Any], node_id: int, config: DivoidConfig, operation: str
) -> dict[str, Any]:
    """
    Return response extended by the labelled edges pointing at the node, when there are
    any. A failed read returns an error envelope instead.
    """
    row, error = await _read_row(node_id, "linkDetails", config, operation)
    if error:
        return error

    edges = [
        edge
        for edge in normalize_labelled_link_details(row.get("linkDetails", []))
        if edge["target_id"] == node_id
    ]
    return {**response, "link_details": edges} if edges else response


async def _read_row(
    node_id: int, field: str, config: DivoidConfig, operation: str
) -> tuple[dict[str, Any], dict[str, Any] | None]:
    """(row, None) with the node's list row holding the one named field, the row empty when
    the node is not listed; ({}, error envelope) when the read fails."""
    try:
        result = await http_client.get("nodes", params={"id": [node_id], "fields": ["id", field]})
    except http_client.DiVoidUnreachable as exc:
        code, msg = map_unreachable(exc, config.api_key, operation)
        logger.warning("%s id=%d err=%s", operation, node_id, code)
        return {}, {"isError": True, "content": make_error_content(code, msg)}

    if not result.ok:
        code, msg = map_http_error(result.status, result.body, config.api_key, operation)
        logger.info("%s id=%d err=%s status=%d", operation, node_id, code, result.status)
        return {}, {"isError": True, "content": make_error_content(code, msg)}

    return next(iter(result.json()["result"]), {}), None
