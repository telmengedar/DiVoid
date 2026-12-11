"""Offline registered staging cases using only the common harness's pinned source modules."""

from __future__ import annotations

import asyncio
from contextlib import contextmanager
from email import policy
from email.parser import BytesParser
import hashlib
import json
import os
from pathlib import Path
import shutil
import tempfile
from types import ModuleType
import unittest
from unittest.mock import patch
from uuid import uuid4

_REQUIRED_MODULES = (
    "errors", "paths", "teams_filesystem", "config", "http_client",
    "tools.teams_stage_file", "tools.teams_send", "tools.message_reply",
)


def install_stage_cases(loaded: dict[str, ModuleType], scratch: Path) -> type[unittest.TestCase]:
    """Install cases over actual pinned modules; no application or filesystem fallback is allowed."""
    import httpx
    from mcp.server.fastmcp import FastMCP

    for name in _REQUIRED_MODULES:
        if name not in loaded:
            raise ValueError("Pinned staging module is missing.")
    filesystem = loaded["teams_filesystem"]
    if not callable(getattr(filesystem, "open_source", None)) or not callable(getattr(filesystem, "fingerprint", None)):
        raise ValueError("Pinned staging filesystem interface is incomplete.")
    paths = loaded["paths"]
    http = loaded["http_client"]

    class ResponseBytes(httpx.AsyncByteStream):
        """Leave the synthetic response unread until the production streaming consumer reads it."""

        def __init__(self, value):
            self.value = json.dumps(value).encode()

        async def __aiter__(self):
            yield self.value


    class WindowsStageCases(unittest.IsolatedAsyncioTestCase):
        """Registered native operations with synthetic local files and an in-memory HTTP transport."""

        async def asyncSetUp(self):
            self.root = Path(tempfile.mkdtemp(prefix="teams-stage-", dir=scratch))
            paths.init({"DIVOID_MCP_FILE_ROOT": str(self.root)})
            self.requests = []
            self.expected = b"%PDF-1.7\x00\xff\xfe exact Markdown\n"
            self.source = self.root / "nested" / "\u00dcber" / "sample.md"
            self.source.parent.mkdir(parents=True)
            self.source.write_bytes(self.expected)
            self.on_put = None
            self.descriptor = None
            self.key = str(uuid4())

            async def transport(request):
                self.assertEqual(request.url.host, "fixture.invalid")
                body = await request.aread()
                self.requests.append((request.method, request.url.path, body))
                if request.method == "PUT":
                    message = BytesParser(policy=policy.default).parsebytes(
                        ("Content-Type: " + request.headers["content-type"] + "\r\n\r\n").encode() + body)
                    parts = list(message.iter_parts())
                    self.assertEqual(len(parts), 2)
                    self.assertEqual(parts[0].get_param("name", header="content-disposition"), "metadata")
                    self.assertEqual(parts[1].get_param("name", header="content-disposition"), "file")
                    descriptor = json.loads(parts[0].get_payload(decode=True))
                    payload = parts[1].get_payload(decode=True)
                    self.assertEqual(payload, self.expected)
                    self.assertEqual(descriptor["size"], len(payload))
                    self.assertEqual(descriptor["sha256"], hashlib.sha256(payload).hexdigest())
                    self.assertEqual(int(request.headers["content-length"]), len(body))
                    self.assertNotIn(str(self.source).encode(), body)
                    self.descriptor = descriptor
                    if self.on_put is not None:
                        await self.on_put()
                    return httpx.Response(200, stream=ResponseBytes({**descriptor, "stage": "ready"}),
                        headers={"Content-Type": "application/json"})
                self.assertEqual(request.method, "POST")
                payload = json.loads(body)
                self.assertEqual(payload["file"], self.descriptor)
                self.assertEqual(payload.get("sendId", payload.get("replyId")), self.key)
                return httpx.Response(200, json={"state": "pending", "file": {"stage": "consent-pending"}})

            http._base_url = "https://fixture.invalid/api"
            http._client = httpx.AsyncClient(transport=httpx.MockTransport(transport),
                headers={"Authorization": "Bearer offline-fixture"}, follow_redirects=False)
            self.server = FastMCP("offline-native-staging")
            self.server.config = loaded["config"].DivoidConfig(
                base_url=http._base_url, api_key="offline-fixture", source="env")
            loaded["tools.teams_send"].register(self.server)
            loaded["tools.message_reply"].register(self.server)

        async def asyncTearDown(self):
            await http.close()
            shutil.rmtree(self.root)
            self.assertFalse(self.root.exists())

        async def call(self, *, reply=False, source=None):
            arguments = {"format": "file", "file_path": str(source or self.source)}
            if reply:
                arguments.update(message_id=7, reply_id=self.key)
            else:
                arguments.update(send_id=self.key, target={"conversationId": "personal-fixture"})
            return await self.server._tool_manager.call_tool(
                "divoid_reply_message" if reply else "divoid_teams_send", arguments)

        async def test_windows_stage_same_handle_hash_rewind(self):
            original_open = filesystem.open_source
            original_fingerprint = filesystem.fingerprint
            opened = []
            fingerprints = []

            @contextmanager
            def observed_open(path, roots, gate):
                with original_open(path, roots, gate) as stream:
                    opened.append(stream)
                    yield stream

            def observed_fingerprint(stream):
                fingerprints.append(stream)
                return original_fingerprint(stream)

            with patch.object(filesystem, "open_source", observed_open), patch.object(filesystem, "fingerprint", observed_fingerprint):
                result = await self.call()
            self.assertEqual(result["state"], "pending")
            self.assertEqual([request[0] for request in self.requests], ["PUT", "POST"])
            self.assertEqual(len(opened), 1)
            self.assertGreaterEqual(len(fingerprints), 4)
            self.assertTrue(all(stream is opened[0] for stream in fingerprints))
            self.assertTrue(opened[0].closed)
            self.assertNotIn(str(self.source), str(result))

        async def test_windows_stage_reply_preserves_saved_uuid(self):
            result = await self.call(reply=True)
            self.assertEqual(result["state"], "pending")
            self.assertEqual([row[1] for row in self.requests],
                [f"/api/messages/7/replies/{self.key}/file", "/api/messages/7/replies"])

        async def test_windows_stage_writer_delete_denied(self):
            self.assertEqual(os.name, "nt", "This case requires actual Windows sharing semantics.")
            with self.source.open("r+b"):
                result = await self.call()
            self.assertTrue(result["isError"])
            self.assertEqual(self.requests, [])

            async def probe():
                with self.assertRaises(OSError):
                    with self.source.open("r+b"):
                        pass
                with self.assertRaises(OSError):
                    self.source.unlink()

            self.on_put = probe
            result = await self.call()
            self.assertEqual(result["state"], "pending")
            self.assertEqual(self.source.read_bytes(), self.expected)
            with self.source.open("r+b") as writer:
                writer.write(self.expected)

        async def test_windows_stage_mutation_fingerprint(self):
            original = filesystem.fingerprint
            changed = False

            def fingerprint(stream):
                return (*original(stream), int(changed))

            async def accepted_then_changed():
                nonlocal changed
                changed = True

            self.on_put = accepted_then_changed
            with patch.object(filesystem, "fingerprint", fingerprint):
                result = await self.call()
            self.assertTrue(changed)
            self.assertTrue(result["isError"])
            self.assertEqual([request[0] for request in self.requests], ["PUT"])

        async def test_windows_stage_sensitive_and_outside_refused(self):
            sensitive = self.root / ".env.native-fixture"
            sensitive.write_bytes(b"synthetic-private")
            outside = Path(tempfile.mkdtemp(prefix="teams-stage-outside-", dir=scratch))
            sentinel = outside / "sentinel.md"
            sentinel.write_bytes(b"outside-unchanged")
            try:
                for source in (sensitive, sentinel, Path(str(self.source) + ":ads")):
                    result = await self.call(source=source)
                    self.assertTrue(result["isError"])
                    self.assertNotIn(str(source), str(result))
                self.assertEqual(self.requests, [])
                self.assertEqual(sentinel.read_bytes(), b"outside-unchanged")
            finally:
                shutil.rmtree(outside)

        async def test_windows_stage_cancellation_releases_source_and_ancestors(self):
            async def cancel_after_bytes():
                raise asyncio.CancelledError()

            self.on_put = cancel_after_bytes
            with self.assertRaises(asyncio.CancelledError):
                await self.call()
            self.assertEqual([request[0] for request in self.requests], ["PUT"])
            with self.source.open("r+b") as writer:
                writer.write(self.expected)
            moved = self.root / "moved"
            self.source.parent.rename(moved)
            moved.rename(self.source.parent)

    return WindowsStageCases
