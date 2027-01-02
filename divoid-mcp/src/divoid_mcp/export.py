"""The `divoid-mcp export` command: write a part of a DiVoid into a folder, reading only."""

from __future__ import annotations

import argparse
import sys
from collections import Counter
from datetime import datetime, timezone
from pathlib import Path
from typing import Any, Final

from .config import load_secret
from .export_error import ExportError
from .export_package import ExportPackage, count_private, split_links
from .export_reading import parse_time, read_nodes
from .export_source import ExportSource
from .version import __version__

_ROUNDS: Final[int] = 3

_DESCRIPTION: Final[str] = (
    "Writes the selected nodes, their contents and links into a folder. It only reads. The "
    "selection is the union of --root, --path and --id; the --exclude options and "
    "--changed-since apply to that union."
)
_LIMITS: Final[str] = (
    "Nodes which the key cannot read are missing, and their number is unknown.",
    "A change which only adds, removes or relabels a link does not change the date of a node, "
    "so --changed-since does not find it. Run a full export for that.",
)


def main(arguments: list[str]) -> int:
    """Runs the command for the arguments after `export` and returns the exit code:
    0 complete, 2 wrong call, 1 everything else. Output holds ids and numbers, no node
    names, no content, no address and no key."""
    try:
        options = _options(arguments)
    except SystemExit as exc:
        return exc.code

    try:
        _export(options)
    except ExportError as exc:
        print(f"export failed: {exc}", file=sys.stderr)
        return 1
    except OSError as exc:
        print(
            f"export failed: {type(exc).__name__}: {exc.strerror} ({exc.filename})",
            file=sys.stderr,
        )
        return 1
    except KeyboardInterrupt:
        print("export failed: interrupted", file=sys.stderr)
        return 1
    except Exception as exc:
        print(f"export failed: unexpected {type(exc).__name__}", file=sys.stderr)
        return 1
    return 0


def _parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(
        prog="divoid-mcp export", description=_DESCRIPTION, allow_abbrev=False
    )
    select = parser.add_argument_group("selection (at least one, each repeatable)")
    select.add_argument(
        "--root", type=int, action="append", default=[], metavar="ID",
        help="the node and all nodes which have it as root",
    )
    select.add_argument(
        "--path", type=_text, action="append", default=[], metavar="PATTERN",
        help="a path query as the node list takes it; its last step counts",
    )
    select.add_argument(
        "--id", type=int, action="append", default=[], metavar="ID", help="exactly this node"
    )
    leave = parser.add_argument_group("leaving out (each repeatable)")
    leave.add_argument(
        "--exclude-status", type=_text, action="append", default=[], metavar="STATUS",
        help="%% and _ are wildcards; nodes without a status stay",
    )
    leave.add_argument(
        "--exclude-type", type=_text, action="append", default=[], metavar="TYPE",
        help="an exact type name",
    )
    leave.add_argument(
        "--exclude-name", type=_text, action="append", default=[], metavar="PATTERN",
        help="%% and _ are wildcards",
    )
    leave.add_argument("--exclude-id", type=int, action="append", default=[], metavar="ID")
    parser.add_argument(
        "--changed-since", type=_time, metavar="TIME",
        help="only nodes changed at or after this ISO 8601 time, UTC unless it says otherwise",
    )
    output = parser.add_mutually_exclusive_group(required=True)
    output.add_argument(
        "--target", type=_folder, metavar="FOLDER", help="a new or empty folder"
    )
    output.add_argument(
        "--count-only", action="store_true", help="print numbers and write nothing"
    )

    return parser


def _options(arguments: list[str]) -> argparse.Namespace:
    parser = _parser()
    options = parser.parse_args(arguments)
    if not (options.root or options.path or options.id):
        parser.error("give at least one of --root, --path and --id")
    return options


def _text(value: str) -> str:
    if not value.strip():
        raise argparse.ArgumentTypeError("must not be empty or blank")
    return value


def _folder(value: str) -> Path:
    return Path(_text(value))


def _time(value: str) -> str:
    try:
        return parse_time(value).astimezone(timezone.utc).isoformat()
    except (ValueError, OverflowError):
        raise argparse.ArgumentTypeError("not an ISO 8601 time") from None


def _now() -> str:
    return datetime.now(timezone.utc).isoformat()


def _export(options: argparse.Namespace) -> None:
    started = _now()
    package = None if options.count_only else ExportPackage(options.target)
    config = load_secret()
    with ExportSource(config.base_url, config.api_key) as source:
        if package is None:
            _count(source, options)
            return
        user = source.get("users/me").json()["id"]
        nodes, unmatched = _settled_nodes(source, options, package)

    manifest = package.finish(
        nodes,
        {
            "toolVersion": __version__,
            "started": started,
            "finished": _now(),
            "userId": user,
            "selection": {
                "roots": options.root,
                "paths": options.path,
                "ids": options.id,
                "excludeStatus": options.exclude_status,
                "excludeType": options.exclude_type,
                "excludeName": options.exclude_name,
                "excludeIds": options.exclude_id,
                "changedSince": options.changed_since,
            },
            "limits": list(_LIMITS),
        },
    )
    counts = manifest["counts"]
    _report_unmatched(unmatched)
    print(
        f"export complete: {counts['nodes']} nodes, {counts['contents']} contents, "
        f"{counts['links']} links, {counts['borderLinks']} border links, "
        f"{counts['private']} private nodes"
    )
    print(*_LIMITS, sep="\n")


def _settled_nodes(
    source: ExportSource, options: argparse.Namespace, package: ExportPackage
) -> tuple[dict[int, dict[str, Any]], list[str]]:
    """Reads nodes and contents until a further reading of the nodes shows no difference."""
    nodes, _ = read_nodes(source, options)
    package.create()
    pending = set(nodes)
    for round_number in range(_ROUNDS + 1):
        vanished = set()
        for node_id in sorted(pending):
            response = source.get(f"nodes/{node_id}/content", missing_ok=True)
            package.put_content(node_id, None if response is None else response.content)
            if response is None and nodes[node_id]["contentType"] is not None:
                vanished.add(node_id)

        current, unmatched = read_nodes(source, options)
        gone = nodes.keys() - current.keys()
        pending = {i for i, node in current.items() if node != nodes.get(i)}
        pending |= vanished & current.keys()
        if not pending and not gone:
            return current, unmatched
        if round_number < _ROUNDS:
            for node_id in gone:
                package.drop_content(node_id)
            nodes = current

    ids = ", ".join(str(i) for i in sorted(pending | gone))
    raise ExportError(f"these nodes still changed after {_ROUNDS} further rounds: {ids}")


def _count(source: ExportSource, options: argparse.Namespace) -> None:
    nodes, unmatched = read_nodes(source, options)
    inside, border = split_links(nodes)
    _report_unmatched(unmatched)
    print(
        f"selected: {len(nodes)} nodes, {len(inside)} links, {len(border)} border links, "
        f"{count_private(nodes)} private nodes"
    )
    roots = Counter(node["rootNodeId"] for node in nodes.values())
    for root, count in sorted(roots.items(), key=lambda item: item[0] or 0):
        print(f"root {'none' if root is None else root}: {count} nodes")
    print(_LIMITS[0])


def _report_unmatched(unmatched: list[str]) -> None:
    for option in unmatched:
        print(f"warning: {option} matched no node", file=sys.stderr)
