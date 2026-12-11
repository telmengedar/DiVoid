"""Stream retained private Teams bytes to one authorized atomic destination."""

from __future__ import annotations

import hashlib
import json
import os
import secrets
from typing import Any

import httpx
import mcp.server.fastmcp as fastmcp

from .. import http_client, paths
from ..config import DivoidConfig
from ..errors import InvariantViolation, make_error_content, map_http_error

_MAX_BYTES = 100_000_000


def _secure_filesystem_supported() -> bool:
    """Check flags and descriptor-relative traversal, cleanup and rename support."""
    return (
        all(getattr(os, flag, 0) != 0 for flag in ("O_DIRECTORY", "O_NOFOLLOW"))
        and {os.open, os.mkdir, os.unlink, os.rename} <= getattr(os, "supports_dir_fd", set())
    )


def _parent_fd(destination: str) -> int:
    """Walk from the frozen authorized root without following replaceable symlinks."""
    root = max(
        (root for root in paths.roots() if os.path.commonpath((root, destination)) == root),
        key=len,
    )
    relative = os.path.relpath(os.path.dirname(destination), root)
    directory = os.open(root, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW)
    try:
        for part in (() if relative == "." else relative.split(os.sep)):
            try:
                os.mkdir(part, dir_fd=directory)
            except FileExistsError:
                pass
            child = os.open(part, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW, dir_fd=directory)
            os.close(directory)
            directory = child
        return directory
    except BaseException:
        os.close(directory)
        raise


async def _bounded_body(response: httpx.Response) -> bytes:
    body = bytearray()
    async for chunk in response.aiter_raw(65_536):
        if len(body) + len(chunk) > 65_536:
            raise ValueError("Invalid capture status response.")
        body.extend(chunk)
    return bytes(body)


async def _execute(message_id: int, index: int, path: str, config: DivoidConfig) -> dict[str, Any]:
    if isinstance(message_id, bool) or not isinstance(message_id, int) or message_id <= 0:
        return {"isError": True, "content": make_error_content("invalid_message_id", "message_id must be a positive integer.")}
    if isinstance(index, bool) or not isinstance(index, int) or index < 0:
        return {"isError": True, "content": make_error_content("invalid_attachment_index", "index must be a non-negative integer.")}
    if not isinstance(path, str) or not path.strip():
        return {"isError": True, "content": make_error_content("divoid_bad_request", "path must be a non-empty string.")}
    try:
        destination = paths.gate(path)
    except InvariantViolation as exc:
        return {"isError": True, "content": make_error_content(exc.code, exc.message)}
    if not _secure_filesystem_supported():
        return {"isError": True, "content": make_error_content(
            "attachment_download_unsupported_platform",
            "This runtime lacks the no-follow flags and directory descriptors required for secure atomic attachment downloads. "
            "No request was sent and no file was changed. Use a runtime with these filesystem capabilities.",
        )}

    directory: int | None = None
    temporary: str | None = None
    try:
        url = f"{http_client._base_url}/messages/{message_id}/teams/attachments/{index}/content"
        async with http_client._assert_ready().stream("GET", url, follow_redirects=False) as response:
            if response.status_code in (202, 409):
                body = await _bounded_body(response)
                return {"status": response.status_code, "attachment": json.loads(body)}
            if response.status_code != 200:
                body = await _bounded_body(response)
                code, message = map_http_error(response.status_code, body[:65_536], config.api_key, "download Teams attachment")
                return {"isError": True, "content": make_error_content(code, message)}
            declared = int(response.headers.get("content-length", "-1"))
            digest = response.headers.get("x-content-sha256", "")
            if declared < 0 or declared > _MAX_BYTES or len(digest) != 64 or any(character not in "0123456789abcdefABCDEF" for character in digest):
                raise ValueError("Missing or invalid captured length/hash.")
            if response.headers.get("content-encoding", "identity").lower() != "identity":
                raise ValueError("Unsupported captured content encoding.")
            directory = _parent_fd(destination)
            temporary = ".divoid-attachment-" + secrets.token_hex(16)
            fd = os.open(temporary, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW, 0o600, dir_fd=directory)
            measured = 0
            actual = hashlib.sha256()
            with os.fdopen(fd, "wb") as output:
                async for chunk in response.aiter_raw(65_536):
                    measured += len(chunk)
                    if measured > declared or measured > _MAX_BYTES:
                        raise ValueError("Captured attachment length mismatch.")
                    actual.update(chunk)
                    output.write(chunk)
                if measured != declared or actual.hexdigest() != digest.lower():
                    raise ValueError("Captured attachment length/hash mismatch.")
                output.flush()
                os.fsync(output.fileno())
            os.replace(temporary, os.path.basename(destination), src_dir_fd=directory, dst_dir_fd=directory)
            temporary = None
            return {"success": True, "path": destination, "bytes_written": measured,
                    "sha256": actual.hexdigest(), "content_type": response.headers.get("content-type", "application/octet-stream")}
    except (OSError, ValueError, httpx.HTTPError):
        return {"isError": True, "content": make_error_content("attachment_download_failed", "Attachment download did not complete; destination was not published.")}
    finally:
        if directory is not None:
            if temporary is not None:
                try:
                    os.unlink(temporary, dir_fd=directory)
                except FileNotFoundError:
                    pass
            os.close(directory)


def register(mcp_server: fastmcp.FastMCP) -> None:
    """Register the explicit contained binary download operation."""
    config: DivoidConfig = mcp_server.config  # type: ignore[attr-defined]

    @mcp_server.tool(description=(
        "Download one retained Teams attachment by saved message_id and original zero-based index to path. "
        "Original recipient/current enabled bot/tenant/user/expiry rules apply, including 30 days after consumption. "
        "Streams UNTRUSTED bytes without executing, unpacking or converting them; maximum local file size 100000000 bytes. "
        "Path must pass configured filesystem containment and sensitive-path refusal. "
        "Requires no-follow flags and directory descriptors; unsupported runtimes return attachment_download_unsupported_platform before HTTP. "
        "Atomic publication follows complete length/SHA256 verification; failure preserves an existing destination and removes only this attempt's temporary file. "
        "Pending/capturing returns HTTP202 status metadata; unavailable returns409 metadata. No provider URLs or binary tool text."
    ))
    async def divoid_teams_download_attachment(message_id: int, index: int, path: str) -> dict[str, Any]:
        return await _execute(message_id, index, path, config)
