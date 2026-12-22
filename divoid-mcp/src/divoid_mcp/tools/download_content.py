"""
divoid_download_content — fetch a node's content and write the raw bytes to disk.

Wraps GET /api/nodes/{id}/content, writes result.body verbatim (no decoding,
no transform) to the given path. Mimetype-agnostic: images, PDFs, binaries, and
text all round-trip byte-identical.

Parent directories are created automatically so callers can specify a target
path without pre-creating the directory tree.

`path` is validated against the frozen filesystem roots (paths.py) before
any HTTP call or disk touch.

Architecture reference: DiVoid task #6597.
"""

from __future__ import annotations

import logging
from typing import Any

import mcp.server.fastmcp as fastmcp

from .. import contained_files, http_client
from ..config import DivoidConfig
from ..errors import (
    InvariantViolation,
    backend_error_text,
    make_error_content,
    map_http_error,
    map_unreachable,
)

logger = logging.getLogger(__name__)

_TOOL_DESCRIPTION = """\
GET a node's content and write the raw bytes to a local file at `path`. \
Mimetype-agnostic: images, PDFs, and binary blobs round-trip byte-identical. \
Parent directories are created automatically. The file is published by \
atomic replace of a private temporary file: an existing file is replaced (not \
written in place, so hard links to it keep their old bytes), the published \
file and any new directories are owner-only, a read-only existing file is \
refused, and a failure leaves an existing file untouched. Requires secure \
POSIX directory descriptors or a local Windows NTFS volume; otherwise it is \
refused with file_platform_unsupported before any network call. \
`path` must resolve inside the \
server's configured workspace root(s); a path outside every root is rejected \
with path_outside_root before any network or disk activity -- this is an \
intentional containment boundary, not a tool fault, so do not retry or fall \
back to raw REST on that error. A path that IS inside a root but names a \
credential-bearing or host-config file (e.g. .git/**, .mcp.json, \
settings.json, settings.local.json) is separately rejected with \
path_denied_sensitive -- this is deliberate and has no remedy within this \
tool: do not retry, re-spell the path, fall back to raw REST, or copy the \
file to another name and write to the copy. Returns \
{success, path, bytes_written, content_type}; does NOT return the content itself. \
The returned `path` is the resolved absolute path the bytes were written to, \
which may differ from the path you supplied (e.g. a relative path is resolved \
against the server's working directory). \
Use divoid_get_content for text nodes where you want the body inline.\
"""


async def _execute(node_id: int, path: str, config: DivoidConfig) -> dict[str, Any]:
    """
    Core implementation — separated from the MCP decorator so smoke tests can call it directly.

    Returns a plain dict. On success: {success, path, bytes_written, content_type}.
    On failure: {isError, content}.
    """
    if node_id < 1:
        return {
            "isError": True,
            "content": make_error_content(
                "divoid_bad_request", "node_id must be a positive integer."
            ),
        }
    if not path or not path.strip():
        return {
            "isError": True,
            "content": make_error_content("divoid_bad_request", "path must be a non-empty string."),
        }

    logger.info("divoid_download_content node_id=%d path=%r", node_id, path)

    try:
        target = contained_files.prepare_destination(path)
    except InvariantViolation as exc:
        logger.info(
            "divoid_download_content node_id=%d path=%r -> %s", node_id, path, exc.code
        )
        return {"isError": True, "content": make_error_content(exc.code, exc.message)}
    except contained_files.UnsupportedFilesystem:
        logger.info(
            "divoid_download_content node_id=%d path=%r -> file_platform_unsupported",
            node_id, path,
        )
        return {
            "isError": True,
            "content": make_error_content(
                "file_platform_unsupported",
                "This runtime or volume lacks the secure no-follow directory descriptors "
                "or native local NTFS capabilities required for path downloads. No request "
                "was sent and no file was changed.",
            ),
        }
    except OSError as exc:
        logger.warning("divoid_download_content node_id=%d prepare failed: %s", node_id, exc)
        return {
            "isError": True,
            "content": make_error_content(
                "write_failed",
                f"Could not prepare {path!r} for writing: {exc}",
            ),
        }
    except ValueError:
        logger.info(
            "divoid_download_content node_id=%d path=%r -> path_outside_root", node_id, path
        )
        return {
            "isError": True,
            "content": make_error_content(
                "path_outside_root",
                f"Path {path!r} was refused as a file target: it is a configured root "
                "directory, or a link, an alias or an unsupported name form was met on the "
                "way to it. This is an intentional containment boundary, not a tool "
                "defect -- do not retry or fall back to raw REST.",
            ),
        }

    with target:
        return await _download(node_id, target, config)


async def _download(
    node_id: int, target: contained_files.WindowsParent | contained_files.PosixParent,
    config: DivoidConfig,
) -> dict[str, Any]:
    try:
        result = await http_client.get(f"nodes/{node_id}/content")
    except http_client.DiVoidUnreachable as exc:
        code, msg = map_unreachable(exc, config.api_key, "divoid_download_content")
        logger.warning("divoid_download_content node_id=%d err=%s", node_id, code)
        return {"isError": True, "content": make_error_content(code, msg)}

    if result.status == 404 and "has no content" in backend_error_text(result.body):
        logger.info("divoid_download_content node_id=%d -> node has no content", node_id)
        return {
            "isError": True,
            "content": make_error_content(
                "node_has_no_content",
                f"Node {node_id} exists but has no content to download.",
            ),
        }

    if not result.ok:
        code, msg = map_http_error(
            result.status, result.body, config.api_key, "divoid_download_content"
        )
        logger.info(
            "divoid_download_content node_id=%d err=%s status=%d", node_id, code, result.status
        )
        return {"isError": True, "content": make_error_content(code, msg)}

    raw_bytes = result.body
    content_type = result.headers.get("content-type", None)

    try:
        with target.writer() as output:
            output.stream.write(raw_bytes)
            output.commit()
    except (OSError, ValueError) as exc:
        logger.warning("divoid_download_content node_id=%d write failed: %s", node_id, exc)
        return {
            "isError": True,
            "content": make_error_content(
                "write_failed",
                f"Could not write to {target.destination!r}: {exc}",
            ),
        }

    bytes_written = len(raw_bytes)
    logger.info(
        "divoid_download_content node_id=%d ok bytes_written=%d path=%r content_type=%r",
        node_id, bytes_written, target.destination, content_type,
    )
    return {
        "success": True,
        "path": target.destination,
        "bytes_written": bytes_written,
        "content_type": content_type,
    }


def register(mcp_server: fastmcp.FastMCP) -> None:
    config: DivoidConfig = mcp_server.config  # type: ignore[attr-defined]

    @mcp_server.tool(description=_TOOL_DESCRIPTION)
    async def divoid_download_content(node_id: int, path: str) -> dict[str, Any]:
        """
        Fetch a node's content and write the raw bytes to a local file.

        Args:
            node_id: The node whose content to download. Must be a positive integer.
            path:    Absolute or relative path to write the file to. Parent directories
                     are created automatically. The file is written in binary mode;
                     no encoding or decoding is applied. Must resolve inside the
                     server's configured workspace root(s) -- a path outside every
                     root is rejected with path_outside_root before any I/O.
        """
        return await _execute(node_id=node_id, path=path, config=config)
