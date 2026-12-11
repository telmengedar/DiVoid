"""Freeze a contained local file into a caller-owned logical Teams operation."""

from __future__ import annotations

import hashlib
import json
import mimetypes
import os
import secrets
import stat
from typing import Any

import httpx

from .. import http_client, paths
from ..errors import InvariantViolation, make_error_content

MAX_BYTES = 62_586_880


def _open_source(source: str) -> int:
    root = max((root for root in paths.roots() if os.path.commonpath((root, source)) == root), key=len)
    if source == root:
        raise ValueError("A source must be a regular file beneath the root")
    directory = os.open(root, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW)
    try:
        for part in os.path.relpath(os.path.dirname(source), root).split(os.sep):
            if part == ".":
                continue
            child = os.open(part, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW, dir_fd=directory)
            os.close(directory)
            directory = child
        return os.open(os.path.basename(source), os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK, dir_fd=directory)
    finally:
        os.close(directory)


async def stage(route: str, file_path: str, name: str | None, content_type: str | None) -> dict[str, Any]:
    """Use one no-follow opened file for both hashing and streaming; never return local paths or bytes."""
    if not hasattr(os, "O_NOFOLLOW") or not hasattr(os, "O_DIRECTORY") or os.open not in os.supports_dir_fd:
        return {"isError": True, "content": make_error_content("file-platform-unavailable", "This platform lacks the qualified no-follow directory-descriptor file input boundary.")}
    try:
        source = paths.gate(file_path)
        fd = _open_source(source)
    except InvariantViolation as exc:
        return {"isError": True, "content": make_error_content(exc.code, "The source path is refused by the configured containment or sensitive-file boundary. Do not retry by moving or respelling a refused source.")}
    except (OSError, ValueError, TypeError):
        return {"isError": True, "content": make_error_content("invalid-file", "The contained source file could not be opened.")}
    try:
        with os.fdopen(fd, "rb") as stream:
            info = os.fstat(stream.fileno())
            if not stat.S_ISREG(info.st_mode) or not 0 < info.st_size <= MAX_BYTES:
                raise ValueError("Invalid source size/type")
            filename = os.path.basename(source) if name is None else name
            mime = content_type or mimetypes.guess_type(filename)[0] or "application/octet-stream"
            if not isinstance(filename, str) or not filename.strip() or len(filename) > 200 or filename in (".", "..") \
                    or any(ord(c) < 32 or ord(c) == 127 or c in "/\\" for c in filename):
                raise ValueError("Invalid filename")
            digest = hashlib.sha256()
            measured = 0
            while chunk := stream.read(65_536):
                measured += len(chunk)
                if measured > MAX_BYTES or measured > info.st_size:
                    raise ValueError("Changing source")
                digest.update(chunk)
            if measured != info.st_size:
                raise ValueError("Changing source")
            descriptor = {"name": filename, "contentType": mime, "size": measured, "sha256": digest.hexdigest()}
            boundary = "divoid-" + secrets.token_hex(24)
            metadata = json.dumps(descriptor, ensure_ascii=False).encode("utf-8")
            prefix = (f"--{boundary}\r\nContent-Disposition: form-data; name=\"metadata\"\r\n"
                      "Content-Type: application/json\r\n\r\n").encode() + metadata + \
                     (f"\r\n--{boundary}\r\nContent-Disposition: form-data; name=\"file\"; filename=\"payload\"\r\n"
                      "Content-Type: application/octet-stream\r\n\r\n").encode()
            suffix = f"\r\n--{boundary}--\r\n".encode()
            stream.seek(0)

            async def parts():
                yield prefix
                while chunk := stream.read(65_536):
                    yield chunk
                yield suffix

            client = http_client._assert_ready()
            async with client.stream("PUT", f"{http_client._base_url}/{route}", content=parts(),
                                     headers={"Content-Type": f"multipart/form-data; boundary={boundary}",
                                              "Content-Length": str(len(prefix) + measured + len(suffix))},
                                     follow_redirects=False, timeout=httpx.Timeout(100.0, connect=5.0)) as response:
                body = bytearray()
                async for chunk in response.aiter_raw(8192):
                    if len(body) + len(chunk) > 65_536:
                        raise ValueError("Oversize stage response")
                    body.extend(chunk)
                if response.status_code != 200:
                    return {"isError": True, "http_status": response.status_code,
                            "content": make_error_content("file-stage-failed", "File staging was not accepted; no native send was requested.")}
                result = json.loads(body)
                if not isinstance(result, dict) or result.get("stage") == "staging" or \
                        any(result.get(key) != value for key, value in descriptor.items()):
                    return {"isError": True, "content": make_error_content("file-stage-exists", "Inspect the saved UUID receipt; the file workflow is already started or unavailable.")}
                return {"file": descriptor}
    except (OSError, ValueError, TypeError, httpx.HTTPError):
        return {"isError": True, "content": make_error_content("file-stage-failed", "File staging did not verify; inspect the saved UUID before retrying. No native send was requested.")}
