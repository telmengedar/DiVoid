"""Freeze a contained local file into a caller-owned logical Teams or Slack operation."""

from __future__ import annotations

import hashlib
import json
import mimetypes
import os
import secrets
import stat
from typing import Any

import httpx

from .. import contained_files, http_client
from ..errors import (
    InvariantViolation,
    disclosable_error_body,
    make_error_content,
    map_http_error,
)

MAX_BYTES = 62_586_880
_NOT_FOUND = "The message has no eligible reply route, or this server does not offer the channel."


def _code(body: bytearray) -> Any:
    try:
        return json.loads(body).get("code")
    except (ValueError, AttributeError):
        return None


async def stage(route: str, file_path: str, name: str | None, content_type: str | None,
                api_key: str) -> dict[str, Any]:
    """Use one no-follow opened file for both hashing and streaming; never return local paths or bytes."""
    try:
        with contained_files.open_source(file_path) as (stream, source):
            before = contained_files.fingerprint(stream)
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
            if measured != info.st_size or contained_files.fingerprint(stream) != before:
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
            streamed_complete = False

            async def parts():
                nonlocal streamed_complete
                if contained_files.fingerprint(stream) != before:
                    raise ValueError("Changing source")
                second = hashlib.sha256()
                transferred = 0
                yield prefix
                while chunk := stream.read(65_536):
                    transferred += len(chunk)
                    if transferred > measured or transferred > MAX_BYTES:
                        raise ValueError("Changing source")
                    second.update(chunk)
                    yield chunk
                if transferred != measured or second.hexdigest() != descriptor["sha256"] or contained_files.fingerprint(stream) != before:
                    raise ValueError("Changing source")
                streamed_complete = True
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
                if response.status_code == 409 and _code(body) == "file_claimed":
                    return {"file": descriptor}
                if response.status_code != 200:
                    message = "File staging was not accepted; no native send was requested."
                    if 400 <= response.status_code <= 500:
                        shown = disclosable_error_body(response.status_code, bytes(body))
                        reason = map_http_error(response.status_code, shown, api_key,
                                                not_found_explanation=_NOT_FOUND)[1]
                        message = f"{message} {reason}"
                    return {"isError": True, "http_status": response.status_code,
                            "content": make_error_content("file-stage-failed", message)}
                if not streamed_complete or contained_files.fingerprint(stream) != before:
                    raise ValueError("Source stream was not completely verified")
                result = json.loads(body)
                if not isinstance(result, dict) or result.get("stage") == "staging" or \
                        any(result.get(key) != value for key, value in descriptor.items()):
                    return {"isError": True, "content": make_error_content("file-stage-exists", "Inspect the saved UUID receipt; the file workflow is already started or unavailable.")}
                return {"file": descriptor}
    except InvariantViolation as exc:
        return {"isError": True, "content": make_error_content(exc.code, "The source path is refused by the configured containment or sensitive-file boundary. Do not retry by moving or respelling a refused source.")}
    except (OSError, ValueError, TypeError, httpx.HTTPError) as exc:
        if isinstance(exc, contained_files.UnsupportedFilesystem):
            return {"isError": True, "content": make_error_content("file-platform-unavailable", "This filesystem does not support the qualified file input boundary.")}
        return {"isError": True, "content": make_error_content("file-stage-failed", "File staging did not verify; inspect the saved UUID before retrying. No native send was requested.")}
