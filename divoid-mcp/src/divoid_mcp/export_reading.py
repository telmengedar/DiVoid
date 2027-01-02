"""Reads the nodes which the selection of `divoid-mcp export` names."""

from __future__ import annotations

import argparse
from collections.abc import Iterator
from datetime import datetime, timezone
from typing import Any, Final

from .export_error import ExportError
from .export_source import ExportSource

NODE_FIELDS: Final[tuple[str, ...]] = (
    "id",
    "type",
    "name",
    "status",
    "severity",
    "refinement",
    "substance",
    "rootNodeId",
    "x",
    "y",
    "access",
    "skipEmbedding",
    "ownerId",
    "organizationId",
    "created",
    "lastUpdate",
    "contentType",
)
_PAGE: Final[int] = 500
_IDS_PER_REQUEST: Final[int] = 200


def parse_time(value: str) -> datetime:
    """Returns the time of an ISO 8601 text; a time without an offset is UTC."""
    parsed = datetime.fromisoformat(value)
    return parsed if parsed.tzinfo else parsed.replace(tzinfo=timezone.utc)


def read_nodes(
    source: ExportSource, selection: argparse.Namespace
) -> tuple[dict[int, dict[str, Any]], list[int]]:
    """Returns the selected nodes by id, and the numbers of the paths (1 for the first)
    which matched none. Each node carries NODE_FIELDS and `links`, the set of its edges as
    (sourceId, targetId, linkType, context)."""
    _require_requested(source, [*selection.root, *selection.id])

    exclusions = {
        key: _unsplit(values)
        for key, values in (
            ("excludeStatus", selection.exclude_status),
            ("excludeName", selection.exclude_name),
        )
        if values
    }
    found: dict[int, dict[str, Any]] = {}
    unmatched: list[int] = []

    def collect(query: dict[str, Any]) -> int:
        count = 0
        for row in _rows(source, {**query, **exclusions}, (*NODE_FIELDS, "linkDetails")):
            found[row["id"]] = _node(row)
            count += 1
        return count

    for root in selection.root:
        collect({"rootNodeId": root})
    for number, path in enumerate(selection.path, start=1):
        if not collect({"path": path}):
            unmatched.append(number)
    for chunk in _chunks([*selection.root, *selection.id]):
        collect({"id": chunk})

    return {i: node for i, node in found.items() if _kept(node, selection)}, unmatched


def _require_requested(source: ExportSource, requested: list[int]) -> None:
    found = {
        row["id"]
        for chunk in _chunks(requested)
        for row in _rows(source, {"id": chunk}, ("id",))
    }
    missing = sorted(set(requested) - found)
    if missing:
        listed = ", ".join(str(i) for i in missing)
        raise ExportError(f"requested ids which do not exist or cannot be read: {listed}")


def _chunks(ids: list[int]) -> Iterator[list[int]]:
    unique = sorted(set(ids))
    for start in range(0, len(unique), _IDS_PER_REQUEST):
        yield unique[start : start + _IDS_PER_REQUEST]


def _unsplit(values: list[str]) -> list[str]:
    """Returns the values so that the service does not split a single one at its commas."""
    return values * 2 if len(values) == 1 else values


def _rows(
    source: ExportSource, query: dict[str, Any], fields: tuple[str, ...]
) -> Iterator[dict[str, Any]]:
    offset = 0
    while True:
        params = {**query, "fields": list(fields), "sort": "id", "count": _PAGE}
        if offset:
            params["continue"] = offset
        rows = source.get("nodes", params).json()["result"]
        if not rows:
            return
        yield from rows
        offset += len(rows)


def _node(row: dict[str, Any]) -> dict[str, Any]:
    node = {field: row.get(field) for field in NODE_FIELDS}
    node["links"] = {
        (link["sourceId"], link["targetId"], link.get("linkType"), link.get("context"))
        for link in row["linkDetails"]
    }
    return node


def _kept(node: dict[str, Any], selection: argparse.Namespace) -> bool:
    if node["id"] in selection.exclude_id or node["type"] in selection.exclude_type:
        return False
    since = selection.changed_since
    return since is None or parse_time(node["lastUpdate"]) >= parse_time(since)
