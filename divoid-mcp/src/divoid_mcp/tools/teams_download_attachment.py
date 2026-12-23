"""Stream the private bytes of a Teams or Slack attachment to one authorized atomic destination."""

from __future__ import annotations

import hashlib
import json
from typing import Any

import httpx
import mcp.server.fastmcp as fastmcp

from .. import contained_files, http_client
from ..config import DivoidConfig
from ..errors import InvariantViolation, make_error_content, map_http_error

_MAX_BYTES = 100_000_000


async def _bounded_body(response: httpx.Response) -> bytes:
    body = bytearray()
    async for chunk in response.aiter_raw(65_536):
        if len(body) + len(chunk) > 65_536:
            raise ValueError("Invalid capture status response.")
        body.extend(chunk)
    return bytes(body)


async def _execute(message_id: int, index: int, path: str, config: DivoidConfig,
                   transport: str = "teams") -> dict[str, Any]:
    if isinstance(message_id, bool) or not isinstance(message_id, int) or message_id <= 0:
        return {"isError": True, "content": make_error_content("invalid_message_id", "message_id must be a positive integer.")}
    if isinstance(index, bool) or not isinstance(index, int) or index < 0:
        return {"isError": True, "content": make_error_content("invalid_attachment_index", "index must be a non-negative integer.")}
    if not isinstance(path, str) or not path.strip():
        return {"isError": True, "content": make_error_content("divoid_bad_request", "path must be a non-empty string.")}
    target = None
    try:
        target = contained_files.prepare_destination(path)
        with target:
            return await _download(message_id, index, target, config, transport)
    except InvariantViolation as exc:
        return {"isError": True, "content": make_error_content(exc.code, exc.message)}
    except contained_files.UnsupportedFilesystem:
        if target is not None:
            return {"isError": True, "content": make_error_content("attachment_download_failed", "Attachment download did not complete.")}
        return {"isError": True, "content": make_error_content(
            "attachment_download_unsupported_platform",
            "This runtime or volume lacks the secure no-follow directory descriptors or native local NTFS capabilities "
            "required for attachment downloads. No request was sent and no file was changed.",
        )}
    except (OSError, ValueError, httpx.HTTPError):
        return {"isError": True, "content": make_error_content("attachment_download_failed", "Attachment download did not complete.")}


async def _download(message_id: int, index: int, target: Any, config: DivoidConfig,
                    transport: str) -> dict[str, Any]:
    url = f"{http_client._base_url}/messages/{message_id}/{transport}/attachments/{index}/content"
    async with http_client._assert_ready().stream("GET", url, follow_redirects=False) as response:
        if transport == "teams" and response.status_code in (202, 409):
            body = await _bounded_body(response)
            return {"status": response.status_code, "attachment": json.loads(body)}
        if response.status_code != 200:
            body = await _bounded_body(response)
            code, message = map_http_error(response.status_code, body[:65_536], config.api_key, f"download {transport.title()} attachment")
            return {"isError": True, "content": make_error_content(code, message)}
        declared = int(response.headers.get("content-length", "-1"))
        digest = response.headers.get("x-content-sha256", "")
        if declared < 0 or declared > _MAX_BYTES or len(digest) != 64 or any(character not in "0123456789abcdefABCDEF" for character in digest):
            raise ValueError("Missing or invalid captured length/hash.")
        if response.headers.get("content-encoding", "identity").lower() != "identity":
            raise ValueError("Unsupported captured content encoding.")
        measured = 0
        actual = hashlib.sha256()
        with target.writer() as output:
            async for chunk in response.aiter_raw(65_536):
                measured += len(chunk)
                if measured > declared or measured > _MAX_BYTES:
                    raise ValueError("Captured attachment length mismatch.")
                actual.update(chunk)
                output.stream.write(chunk)
            if measured != declared or actual.hexdigest() != digest.lower():
                raise ValueError("Captured attachment length/hash mismatch.")
            output.commit()
        return {"success": True, "path": target.destination, "bytes_written": measured,
                "sha256": actual.hexdigest(), "content_type": response.headers.get("content-type", "application/octet-stream")}


def register(mcp_server: fastmcp.FastMCP) -> None:
    """Register the explicit contained binary download operation."""
    config: DivoidConfig = mcp_server.config  # type: ignore[attr-defined]

    @mcp_server.tool(description=(
        "Download one retained Teams attachment by saved message_id and original zero-based index to path. "
        "Original recipient/current enabled bot/tenant/user/expiry rules apply, including 30 days after consumption. "
        "Streams UNTRUSTED bytes without executing, unpacking or converting them; maximum local file size 100000000 bytes. "
        "Path must pass configured filesystem containment and sensitive-path refusal. "
        "Requires secure POSIX directory descriptors or local Windows NTFS native handles; unsupported runtimes/volumes are refused before HTTP. "
        "Atomic publication follows complete length/SHA256 verification; pre-publication failure preserves an existing destination and removes only this attempt's temporary file. "
        "Pending/capturing returns HTTP202 status metadata; unavailable returns409 metadata. No provider URLs or binary tool text."
    ))
    async def divoid_teams_download_attachment(message_id: int, index: int, path: str) -> dict[str, Any]:
        return await _execute(message_id, index, path, config)
