"""Writes the package of `divoid-mcp export`, format version 1, into a folder."""

from __future__ import annotations

import hashlib
import json
import os
from collections import Counter
from collections.abc import Iterable
from pathlib import Path
from typing import Any, Final

from .export_error import ExportError
from .export_reading import NODE_FIELDS

FORMAT_VERSION: Final[int] = 1
_CONTENT: Final[str] = "content"


class ExportPackage:
    """A package under construction. It is valid once the manifest has been written."""

    def __init__(self, target: Path) -> None:
        target = target.absolute()
        if any(os.path.islink(part) for part in (target, *target.parents)):
            raise ExportError("the target path goes through a link")
        if target.exists() and (not target.is_dir() or any(target.iterdir())):
            raise ExportError("the target must be a new or an empty folder")
        self._target = target
        self._contents: dict[int, tuple[int, str]] = {}

    def create(self) -> None:
        """Creates the folders, readable by the user only."""
        self._target.mkdir(mode=0o700, parents=True, exist_ok=True)
        self._target.chmod(0o700)
        (self._target / _CONTENT).mkdir(mode=0o700)

    def put_content(self, node_id: int, content: bytes | None) -> None:
        """Stores the content of a node as it is, replacing an earlier one; None is no content."""
        self.drop_content(node_id)
        if content is not None:
            self._write(f"{_CONTENT}/{node_id}", content)
            self._contents[node_id] = (len(content), hashlib.sha256(content).hexdigest())

    def drop_content(self, node_id: int) -> None:
        if self._contents.pop(node_id, None) is not None:
            (self._target / _CONTENT / str(node_id)).unlink()

    def finish(self, nodes: dict[int, dict[str, Any]], manifest: dict[str, Any]) -> dict[str, Any]:
        """Writes the three lists and then the manifest, and returns the manifest."""
        inside, border = split_links(nodes)
        lists = {
            "nodes.jsonl": [self._record(nodes[i]) for i in sorted(nodes)],
            "links.jsonl": inside,
            "border.jsonl": border,
        }
        checksums = {}
        for name, records in lists.items():
            data = "".join(_json(record) + "\n" for record in records).encode("utf-8")
            self._write(name, data)
            checksums[name] = hashlib.sha256(data).hexdigest()

        manifest = {
            "formatVersion": FORMAT_VERSION,
            **manifest,
            "counts": {
                "nodes": len(nodes),
                "contents": len(self._contents),
                "links": len(inside),
                "borderLinks": len(border),
                "private": count_private(nodes),
                "byType": _tally("type", (n["type"] for n in nodes.values())),
                "byRoot": _tally("rootNodeId", (n["rootNodeId"] for n in nodes.values())),
                "byOwner": _tally("ownerId", (n["ownerId"] for n in nodes.values())),
            },
            "rootsOutsidePackage": sorted(
                {n["rootNodeId"] for n in nodes.values() if n["rootNodeId"] is not None}
                - nodes.keys()
            ),
            "checksums": checksums,
        }
        self._write("manifest.tmp", (_json(manifest) + "\n").encode("utf-8"))
        os.replace(self._target / "manifest.tmp", self._target / "manifest.json")
        return manifest

    def _record(self, node: dict[str, Any]) -> dict[str, Any]:
        length, digest = self._contents.get(node["id"], (None, None))
        return {
            **{field: node[field] for field in NODE_FIELDS},
            "contentLength": length,
            "contentSha256": digest,
            "contentFile": None if length is None else f"{_CONTENT}/{node['id']}",
        }

    def _write(self, name: str, data: bytes) -> None:
        flags = os.O_WRONLY | os.O_CREAT | os.O_EXCL | getattr(os, "O_NOFOLLOW", 0)
        descriptor = os.open(self._target / name, flags | getattr(os, "O_BINARY", 0), 0o600)
        with os.fdopen(descriptor, "wb") as handle:
            handle.write(data)


def split_links(
    nodes: dict[int, dict[str, Any]],
) -> tuple[list[dict[str, Any]], list[dict[str, Any]]]:
    """Returns the links with both ends among the nodes, and those with one end outside."""
    edges = {link for node in nodes.values() for link in node["links"]}
    inside: list[dict[str, Any]] = []
    border: list[dict[str, Any]] = []
    for source, target, kind, context in sorted(
        edges, key=lambda l: (l[0], l[1], l[2] or "", l[3] or "")
    ):
        record = {"sourceId": source, "targetId": target, "linkType": kind, "context": context}
        if source in nodes and target in nodes:
            inside.append(record)
        else:
            border.append({**record, "inside": source if source in nodes else target})
    return inside, border


def count_private(nodes: dict[int, dict[str, Any]]) -> int:
    return sum(node["access"] == "None" for node in nodes.values())


def _tally(key: str, values: Iterable[Any]) -> list[dict[str, Any]]:
    counts = Counter(values)
    ordered = sorted(counts, key=lambda v: (v is not None, v if v is not None else 0))
    return [{key: value, "count": counts[value]} for value in ordered]


def _json(value: dict[str, Any]) -> str:
    return json.dumps(value, ensure_ascii=False, sort_keys=True, separators=(",", ":"))
