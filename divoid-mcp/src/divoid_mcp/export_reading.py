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
) -> tuple[dict[int, dict[str, Any]], list[str]]:
    """Returns the selected nodes by id, and the paths and exclusions which matched none, as
    option and number (1 for the first). Each node carries NODE_FIELDS and `links`, the set
    of its edges as (sourceId, targetId, linkType, context)."""
    _require_requested(source, [*selection.root, *selection.id])

    found: dict[int, dict[str, Any]] = {}
    unmatched: list[str] = []

    def collect(query: dict[str, Any]) -> int:
        count = 0
        for row in _rows(source, query, (*NODE_FIELDS, "linkDetails")):
            found[row["id"]] = _node(row)
            count += 1
        return count

    for root in selection.root:
        collect({"rootNodeId": root})
    for number, path in enumerate(selection.path, start=1):
        if not collect({"path": path}):
            unmatched.append(f"--path number {number}")
    for chunk in _chunks([*selection.root, *selection.id]):
        collect({"id": chunk})

    excluded: set[int] = set()
    for option, values, matching in (
        ("--exclude-status", selection.exclude_status,
         lambda value: _matching(source, "status", value, list(found))),
        ("--exclude-name", selection.exclude_name,
         lambda value: _matching(source, "name", value, list(found))),
        ("--exclude-type", selection.exclude_type,
         lambda value: {i for i, node in found.items() if node["type"] == value}),
        ("--exclude-id", selection.exclude_id, lambda value: {value} & found.keys()),
    ):
        for number, value in enumerate(values, start=1):
            matched = matching(value)
            if not matched:
                unmatched.append(f"{option} number {number}")
            excluded |= matched

    kept = {
        i: node
        for i, node in found.items()
        if i not in excluded and _changed(node, selection.changed_since)
    }
    return kept, unmatched


def _matching(source: ExportSource, key: str, value: str, ids: list[int]) -> set[int]:
    """Returns those of the ids whose `status` or `name` the service matches with the value.
    The value is sent twice, so that the service does not split it at its commas."""
    return {
        row["id"]
        for chunk in _chunks(ids)
        for row in _rows(source, {"id": chunk, key: [value, value]}, ("id",))
    }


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


def _changed(node: dict[str, Any], since: str | None) -> bool:
    return since is None or parse_time(node["lastUpdate"]) >= parse_time(since)
