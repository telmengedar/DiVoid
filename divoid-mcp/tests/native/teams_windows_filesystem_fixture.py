"""Run offline native Teams filesystem qualification against disposable synthetic files."""

from __future__ import annotations

import argparse
import asyncio
import contextlib
import ctypes as ct
import hashlib
import importlib.util
import json
import logging
import os
from pathlib import Path
import platform
import shutil
import stat
import struct
import subprocess
import sys
import tempfile
from types import ModuleType
import unittest
import unittest.mock
import warnings

_PACKAGE = Path(__file__).resolve().parents[2]
_ARTIFACT_FILES = (
    "tests/native/teams_windows_filesystem_fixture.py",
    "src/divoid_mcp/errors.py",
    "src/divoid_mcp/paths.py",
    "src/divoid_mcp/contained_files.py",
    "src/divoid_mcp/config.py",
    "src/divoid_mcp/inbox_event_error.py",
    "src/divoid_mcp/inbox_sse.py",
    "src/divoid_mcp/http_client.py",
    "src/divoid_mcp/tools/_content.py",
    "src/divoid_mcp/tools/download_content.py",
    "src/divoid_mcp/tools/teams_download_attachment.py",
    "src/divoid_mcp/tools/teams_stage_file.py",
    "src/divoid_mcp/tools/teams_send.py",
    "src/divoid_mcp/tools/message_reply.py",
    "tests/native/teams_windows_stage_fixture.py",
)

_SCRATCH: Path
paths: ModuleType
filesystem: ModuleType
downloads: ModuleType
generic_download: ModuleType
generic_read: ModuleType
http_client: ModuleType
configuration: ModuleType
_WRITER_PROBE = (
    "import ctypes as c,json,sys\n"
    "k=c.WinDLL('kernel32',use_last_error=True)\n"
    "create=k.CreateFileW;create.argtypes=[c.c_wchar_p,c.c_uint32,c.c_uint32,c.c_void_p,c.c_uint32,c.c_uint32,c.c_void_p];create.restype=c.c_void_p\n"
    "close=k.CloseHandle;close.argtypes=[c.c_void_p];close.restype=c.c_int\n"
    "handle=create(sys.argv[1],0x40000000,7,None,3,0,None)\n"
    "if handle in (None,c.c_void_p(-1).value):\n"
    " print(json.dumps({'succeeded':False,'winerror':c.get_last_error()}))\n"
    "else:\n"
    " result=close(handle);print(json.dumps({'succeeded':True,'winerror':None,'closed':bool(result)}))\n"
)
_PARENT_PROBE = (
    "import ctypes as c,json,os,struct,subprocess,sys\n"
    "result={}\n"
    "try:\n os.rename(sys.argv[1],sys.argv[1]+'-moved');result['rename_succeeded']=True\n"
    "except OSError as error:\n result.update(rename_succeeded=False,rename_error=getattr(error,'winerror',None))\n"
    "k=c.WinDLL('kernel32',use_last_error=True)\n"
    "create=k.CreateFileW;create.argtypes=[c.c_wchar_p,c.c_uint32,c.c_uint32,c.c_void_p,c.c_uint32,c.c_uint32,c.c_void_p];create.restype=c.c_void_p\n"
    "close=k.CloseHandle;close.argtypes=[c.c_void_p];close.restype=c.c_int\n"
    "invalid=c.c_void_p(-1).value\n"
    "writer=create(sys.argv[1],0x40000000,7,None,3,0x2200000,None)\n"
    "if writer in (None,invalid): result['writer_error']=c.get_last_error()\n"
    "else: result['writer_error']=None;close(writer)\n"
    "reader=create(sys.argv[1],0,1,None,3,0x2200000,None)\n"
    "if reader in (None,invalid):\n result.update(ioctl_attempted=False,open_error=c.get_last_error())\n"
    "else:\n"
    " substitute=('\\\\??\\\\'+sys.argv[2]).encode('utf-16-le');printable=sys.argv[2].encode('utf-16-le')\n"
    " names=substitute+b'\\x00\\x00'+printable+b'\\x00\\x00'\n"
    " data=struct.pack('<HHHH',0,len(substitute),len(substitute)+2,len(printable))+names\n"
    " buffer=c.create_string_buffer(struct.pack('<IHH',0xA0000003,len(data),0)+data)\n"
    " ioctl=k.DeviceIoControl;ioctl.argtypes=[c.c_void_p,c.c_uint32,c.c_void_p,c.c_uint32,c.c_void_p,c.c_uint32,c.POINTER(c.c_uint32),c.c_void_p];ioctl.restype=c.c_int\n"
    " returned=c.c_uint32();success=ioctl(reader,0x900A4,buffer,len(buffer)-1,None,0,c.byref(returned),None)\n"
    " result.update(ioctl_attempted=True,ioctl_succeeded=bool(success),ioctl_error=None if success else c.get_last_error());close(reader)\n"
    "print(json.dumps(result))\n"
)


def configured_root_volumes() -> list[dict]:
    """Report the volume of every root the host's MCP would be configured with."""
    kernel = ct.WinDLL("kernel32", use_last_error=True)
    kernel.GetVolumeInformationW.argtypes = [ct.c_wchar_p, ct.c_wchar_p, ct.c_uint32,
        ct.c_void_p, ct.c_void_p, ct.c_void_p, ct.c_wchar_p, ct.c_uint32]
    kernel.GetDriveTypeW.argtypes = [ct.c_wchar_p]
    kernel.GetDriveTypeW.restype = ct.c_uint32
    configured = os.environ.get("DIVOID_MCP_FILE_ROOT")
    roots = [root for root in configured.split(os.pathsep) if root] if configured else [os.getcwd()]
    report = []
    for root in roots:
        anchor = os.path.splitdrive(os.path.realpath(root))[0] + "\\"
        name = ct.create_unicode_buffer(64)
        known = kernel.GetVolumeInformationW(anchor, None, 0, None, None, None, name, len(name))
        report.append({"root_source": "env" if configured else "cwd", "volume_anchor": anchor,
                       "filesystem": name.value if known else None,
                       "drive_type": kernel.GetDriveTypeW(anchor)})
    return report


def load_pinned_sources() -> dict[str, ModuleType]:
    """Load the closed source artifact under a private package identity."""
    namespace = "_divoid_teams_native_fixture"
    package = ModuleType(namespace)
    package.__path__ = []
    sys.modules[namespace] = package
    loaded = {}
    for relative in _ARTIFACT_FILES[1:]:
        source = _PACKAGE / relative
        name = (relative.removeprefix("src/divoid_mcp/").removesuffix(".py").replace("/", ".")
                if relative.startswith("src/divoid_mcp/") else "native_stage_fixture")
        if "." in name:
            parent_name = name.rsplit(".", 1)[0]
            parent_qualified = namespace + "." + parent_name
            if parent_qualified not in sys.modules:
                parent = ModuleType(parent_qualified)
                parent.__path__ = []
                sys.modules[parent_qualified] = parent
                setattr(package, parent_name, parent)
        qualified = namespace + "." + name
        specification = importlib.util.spec_from_file_location(qualified, source)
        module = importlib.util.module_from_spec(specification)
        sys.modules[qualified] = module
        specification.loader.exec_module(module)
        parent_qualified, attribute = qualified.rsplit(".", 1)
        setattr(sys.modules[parent_qualified], attribute, module)
        loaded[name] = module
    return loaded


class PrimitiveCases(unittest.TestCase):
    """Native primitive falsifiers before registered MCP integration."""

    def setUp(self):
        self.root = Path(tempfile.mkdtemp(prefix="teams-primitive-", dir=_SCRATCH))
        paths.init({"DIVOID_MCP_FILE_ROOT": str(self.root)})

    def tearDown(self):
        shutil.rmtree(self.root)
        self.assertFalse(self.root.exists())

    def parent(self, name="parent/output.bin", create=False):
        return filesystem.WindowsParent(str(self.root / name), create=create)

    def test_native_abi_and_volume(self):
        pointer = ct.sizeof(ct.c_void_p)
        self.assertEqual(ct.sizeof(filesystem._UnicodeString), 16 if pointer == 8 else 8)
        self.assertEqual(ct.sizeof(filesystem._ObjectAttributes), 48 if pointer == 8 else 24)
        self.assertEqual(ct.sizeof(filesystem._IoStatusBlock), pointer * 2)
        self.assertEqual(ct.sizeof(filesystem._FileInformation), 52)
        self.assertEqual(filesystem._RenameInformation.FileName.offset, 20 if pointer == 8 else 12)
        (self.root / "parent").mkdir()
        with self.parent() as parent:
            self.assertEqual(parent.api.filesystem(parent.handle), "NTFS")
            self.assertGreaterEqual(len(parent.handles), 3)
        print(json.dumps({"filesystem": "NTFS", "pointer_bytes": pointer}))

    def test_private_dacl_before_write_and_handle_relative_replace(self):
        parent_path = self.root / "parent"
        parent_path.mkdir()
        api = filesystem._WindowsApi()
        descriptor = ct.c_void_p()
        api.check(api.convert_sd("D:(A;OICI;FA;;;WD)", 1, ct.byref(descriptor), None))
        set_security = api._bind(api.security, "SetFileSecurityW",
            [ct.c_wchar_p, ct.c_uint32, ct.c_void_p], ct.c_int)
        try:
            api.check(set_security(str(parent_path), 4, descriptor))
        finally:
            api.free(descriptor)
        destination = parent_path / "output.bin"
        destination.write_bytes(b"old exact bytes")
        payload = b"\x00\xffnative exact bytes" * 103
        with self.parent() as parent:
            self.assertFalse(parent.api.private_dacl(parent.handle, parent.user))
            with filesystem.WindowsDestination(parent) as attempt:
                self.assertTrue(parent.api.private_dacl(attempt.handle, parent.user))
                self.assertEqual(attempt.stream.tell(), 0)
                attempt.stream.write(payload)
                attempt.commit()
                self.assertTrue(parent.api.private_dacl(attempt.handle, parent.user))
        self.assertEqual(destination.read_bytes(), payload)
        self.assertEqual(list(parent_path.iterdir()), [destination])
        with self.parent("parent/new.bin") as parent:
            with filesystem.WindowsDestination(parent) as attempt:
                attempt.stream.write(payload)
                attempt.commit()
        self.assertEqual((parent_path / "new.bin").read_bytes(), payload)

    def test_disposition_cleanup_on_baseexception(self):
        (self.root / "parent").mkdir()
        destination = self.root / "parent/output.bin"
        destination.write_bytes(b"preserve")
        unrelated = self.root / "parent/.divoid-attachment-unrelated"
        unrelated.write_bytes(b"unrelated")
        with self.assertRaises(KeyboardInterrupt):
            with self.parent() as parent:
                with filesystem.WindowsDestination(parent) as attempt:
                    attempt.stream.write(b"partial\x00\xff")
                    raise KeyboardInterrupt()
        self.assertEqual(destination.read_bytes(), b"preserve")
        self.assertEqual(set(destination.parent.iterdir()), {destination, unrelated})

    def test_ancestor_and_source_write_delete_locks(self):
        parent_path = self.root / "parent"
        parent_path.mkdir()
        source = parent_path / "source.bin"
        source.write_bytes(b"unchanged")
        probe = (
            "import json,os,sys\n"
            "results={}\n"
            "for key,operation in [('rename',lambda:os.rename(sys.argv[1],sys.argv[1]+'-moved')),"
            "('write',lambda:open(sys.argv[2],'r+b')),('delete',lambda:os.unlink(sys.argv[2]))]:\n"
            " try:\n  result=operation(); results[key]={'blocked':False,'succeeded':True,'errno':None,'winerror':None}\n"
            "  if hasattr(result,'close'): result.close()\n"
            " except OSError as error:\n"
            "  results[key]={'blocked':getattr(error,'winerror',None) in (5,32,33),'succeeded':False,"
            "'errno':error.errno,'winerror':getattr(error,'winerror',None)}\n"
            "print(json.dumps(results))\n"
        )
        def native_writer():
            result = subprocess.run([sys.executable, "-I", "-c", _WRITER_PROBE, str(source)],
                                    capture_output=True, timeout=15, check=True)
            return json.loads(result.stdout)

        before = native_writer()
        print(json.dumps({"native_writer_before": before}), flush=True)
        self.assertEqual(before, {"succeeded": True, "winerror": None, "closed": True})
        with self.parent() as parent:
            handle = parent.api.child(parent.handle, "source.bin", False)
            try:
                held = native_writer()
                print(json.dumps({"native_writer_held": held}), flush=True)
                self.assertEqual(held, {"succeeded": False, "winerror": 32})
                result = subprocess.run([sys.executable, "-I", "-c", probe,
                    str(parent_path), str(source)], capture_output=True, timeout=15, check=True)
                observed = json.loads(result.stdout)
                print(json.dumps({"lock_probe": observed}), flush=True)
                self.assertEqual(set(observed), {"rename", "write", "delete"})
                self.assertTrue(all(observed[name]["blocked"] for name in ("rename", "delete")))
                self.assertFalse(observed["write"]["succeeded"])
            finally:
                parent.api.close(handle)
        after = native_writer()
        print(json.dumps({"native_writer_after": after}), flush=True)
        self.assertEqual(after, {"succeeded": True, "winerror": None, "closed": True})
        self.assertEqual(source.read_bytes(), b"unchanged")
        parent_path.rename(self.root / "moved")
        (self.root / "moved").rename(parent_path)
        api = filesystem._WindowsApi()
        writer = api.create(str(source), 0x40000000, 7, None, 3, 0, None)
        if writer in (None, ct.c_void_p(-1).value):
            api.check(0, "CreateFileW.reverse_writer")
        try:
            with self.parent() as parent:
                with self.assertRaises(OSError) as refused:
                    handle = parent.api.child(parent.handle, "source.bin", False)
                    parent.api.close(handle)
                self.assertEqual(refused.exception.errno, 32)
                print(json.dumps({"reverse_writer_boundary": {"succeeded": False,
                                  "translated_error": refused.exception.errno}}), flush=True)
        finally:
            api.close(writer)
        with self.parent() as parent:
            handle = parent.api.child(parent.handle, "source.bin", False)
            parent.api.close(handle)
        self.assertEqual(source.read_bytes(), b"unchanged")

    def test_junction_refusal_and_outside_sentinel(self):
        (self.root / "parent").mkdir()
        outside = self.root / "outside"
        outside.mkdir()
        sentinel = outside / "sentinel.bin"
        sentinel.write_bytes(b"outside unchanged")
        junction = self.root / "parent/link"
        result = subprocess.run(["cmd.exe", "/d", "/c", "mklink", "/J",
            str(junction), str(outside)], capture_output=True, timeout=15)
        self.assertEqual(result.returncode, 0)
        try:
            with self.parent() as parent:
                with self.assertRaises((OSError, ValueError)):
                    handle = parent.api.child(parent.handle, "link", True)
                    parent.api.close(handle)
        finally:
            junction.rmdir()
        self.assertEqual(sentinel.read_bytes(), b"outside unchanged")

    def test_reparse_mutation_ioctl_denied_while_parent_held(self):
        (self.root / "parent").mkdir()
        outside = self.root / "outside"
        outside.mkdir()
        substitute = ("\\??\\" + str(outside)).encode("utf-16-le")
        printable = str(outside).encode("utf-16-le")
        names = substitute + b"\x00\x00" + printable + b"\x00\x00"
        data = struct.pack("<HHHH", 0, len(substitute), len(substitute) + 2, len(printable)) + names
        buffer = ct.create_string_buffer(struct.pack("<IHH", 0xA0000003, len(data), 0) + data)
        with self.parent() as parent:
            ioctl = parent.api._bind(parent.api.kernel, "DeviceIoControl", [ct.c_void_p,
                ct.c_uint32, ct.c_void_p, ct.c_uint32, ct.c_void_p, ct.c_uint32,
                ct.POINTER(ct.c_uint32), ct.c_void_p], ct.c_int)
            returned = ct.c_uint32()
            success = ioctl(parent.handle, 0x900A4, buffer, len(buffer) - 1,
                            None, 0, ct.byref(returned), None)
            self.assertFalse(success)
            self.assertIn(ct.get_last_error(), (5, 32, 33))
            parent.api.metadata(parent.handle, True)

    def test_private_missing_parent_and_unicode(self):
        with self.parent("nested/\u00dcber/output.bin", create=True) as parent:
            self.assertTrue(parent.api.private_dacl(parent.handle, parent.user))
            with filesystem.WindowsDestination(parent) as attempt:
                attempt.stream.write(b"\x00\xff")
                attempt.commit()
        self.assertEqual((self.root / "nested/\u00dcber/output.bin").read_bytes(), b"\x00\xff")


class DownloadCases(unittest.IsolatedAsyncioTestCase):
    """Registered download qualification with synthetic offline HTTP and native files."""

    async def asyncSetUp(self):
        import httpx
        from mcp.server.fastmcp import FastMCP

        self.root = Path(tempfile.mkdtemp(prefix="teams-download-", dir=_SCRATCH))
        self.allowed, self.outside = self.root / "allowed", self.root / "outside"
        self.allowed.mkdir()
        self.outside.mkdir()
        paths.init({"DIVOID_MCP_FILE_ROOT": str(self.allowed)})
        self.requests = 0
        self.respond = lambda request: self.response(b"\x00\xffretained binary")

        async def handler(request):
            self.assertEqual(request.method, "GET")
            self.assertEqual(request.url.host, "offline.invalid")
            self.assertEqual(request.url.path, "/messages/7/teams/attachments/2/content")
            self.requests += 1
            return self.respond(request)

        http_client._base_url = "http://offline.invalid"
        http_client._client = httpx.AsyncClient(transport=httpx.MockTransport(handler))
        self.server = FastMCP("offline-native-download")
        self.server.config = configuration.DivoidConfig(base_url=http_client._base_url,
            api_key="synthetic-not-a-credential", source="fixture")
        downloads.register(self.server)

    async def asyncTearDown(self):
        await http_client.close()
        shutil.rmtree(self.root)
        self.assertFalse(self.root.exists())

    @staticmethod
    def response(payload, status=200, **headers):
        import httpx

        return httpx.Response(status, stream=httpx.ByteStream(payload), headers={
            "content-length": str(len(payload)), "x-content-sha256": hashlib.sha256(payload).hexdigest(),
            "content-type": "application/octet-stream", **headers})

    async def download(self, path):
        return await self.server._tool_manager.call_tool("divoid_teams_download_attachment",
            {"message_id": 7, "index": 2, "path": str(path)})

    def no_temporary(self):
        self.assertFalse(list(self.allowed.rglob(".divoid-attachment-*")))

    def junction(self, link, target):
        result = subprocess.run(["cmd.exe", "/d", "/c", "mklink", "/J", str(link), str(target)],
                                capture_output=True, timeout=15)
        self.assertEqual(result.returncode, 0)

    async def test_windows_download_success_and_existing_replace(self):
        payload = b"\x00\xffnot utf8 or text" * 10_000
        self.respond = lambda request: self.response(payload)
        destination = self.allowed / "binary.bin"
        for existing in (False, True):
            if existing:
                destination.write_bytes(b"old exact file")
            result = await self.download(destination)
            self.assertTrue(result["success"])
            self.assertEqual(result["bytes_written"], len(payload))
            self.assertEqual(result["sha256"], hashlib.sha256(payload).hexdigest())
            self.assertEqual(destination.read_bytes(), payload)
            self.no_temporary()
        self.assertEqual(self.requests, 2)

    async def test_windows_casefold_unicode_nested_roots(self):
        nested = self.allowed / "Nested"
        nested.mkdir()
        paths.init({"DIVOID_MCP_FILE_ROOT": str(self.allowed) + os.pathsep + str(nested)})
        destination = nested / "\u00dcber/missing/file.bin"
        result = await self.download(str(destination).swapcase())
        self.assertTrue(result["success"])
        self.assertEqual(destination.read_bytes(), b"\x00\xffretained binary")
        self.no_temporary()

    async def test_windows_pending_unavailable_and_http_errors_never_create_parents(self):
        for status in (202, 409, 301, 401, 403, 404, 500):
            self.respond = lambda request, code=status: self.response(
                b'{"availability":"pending"}', code, location="https://never-contact.invalid/private")
            result = await self.download(self.allowed / "missing/file.bin")
            if status in (202, 409):
                self.assertEqual(result["status"], status)
            else:
                self.assertTrue(result["isError"])
            self.assertFalse(list(self.allowed.iterdir()))
        self.assertEqual(self.requests, 7)

    async def test_windows_download_failure_cleanup(self):
        import httpx

        destination = self.allowed / "keep.bin"
        unrelated = self.allowed / ".divoid-attachment-unrelated"
        unrelated.write_bytes(b"unrelated")
        for scenario in ("short", "long", "hash", "oversize", "interrupt", "cancel"):
            destination.write_bytes(b"old exact bytes")
            payload = b"\x00\xff" * 65_536
            headers = {}
            if scenario == "short":
                headers["content-length"] = str(len(payload) + 1)
            elif scenario == "long":
                headers["content-length"] = "1"
            elif scenario == "hash":
                headers["x-content-sha256"] = "0" * 64
            elif scenario == "oversize":
                headers["content-length"] = "100000001"
            response = self.response(payload, **headers)
            if scenario in ("interrupt", "cancel"):
                class Interrupted(httpx.AsyncByteStream):
                    async def __aiter__(self):
                        yield payload[:65_536]
                        if scenario == "cancel":
                            raise asyncio.CancelledError()
                        raise httpx.ReadError("synthetic private URL must not escape")

                response.stream = Interrupted()
            self.respond = lambda request: response
            if scenario == "cancel":
                with self.assertRaises(asyncio.CancelledError):
                    await self.download(destination)
            else:
                result = await self.download(destination)
                self.assertTrue(result["isError"])
                self.assertNotIn("private URL", str(result))
            self.assertEqual(destination.read_bytes(), b"old exact bytes")
            self.assertEqual(unrelated.read_bytes(), b"unrelated")
            self.assertEqual(set(self.allowed.iterdir()), {destination, unrelated})

    async def test_windows_destination_reparse_and_lock(self):
        destination = self.allowed / "keep.bin"
        destination.write_bytes(b"old exact bytes")
        api = filesystem._WindowsApi()
        handle = api.create(str(destination), 0x80000000, 1, None, 3, 0, None)
        if handle in (None, ct.c_void_p(-1).value):
            api.check(0, "CreateFileW.locked_destination")
        try:
            self.assertTrue((await self.download(destination))["isError"])
        finally:
            api.close(handle)
        self.assertEqual(destination.read_bytes(), b"old exact bytes")
        os.chmod(destination, stat.S_IREAD)
        try:
            self.assertTrue((await self.download(destination))["isError"])
        finally:
            os.chmod(destination, stat.S_IWRITE | stat.S_IREAD)
        self.assertEqual(destination.read_bytes(), b"old exact bytes")
        link = self.allowed / "destination-link"
        sentinel = self.outside / "sentinel.bin"
        sentinel.write_bytes(b"outside exact bytes")
        self.junction(link, self.outside)
        try:
            self.assertTrue((await self.download(link))["isError"])
            self.assertEqual(sentinel.read_bytes(), b"outside exact bytes")
        finally:
            link.rmdir()
        self.no_temporary()

    async def test_windows_parent_reparse_refused(self):
        link = self.allowed / "link-outside"
        sentinel = self.outside / "sentinel.bin"
        sentinel.write_bytes(b"unchanged")
        self.junction(link, self.outside)
        try:
            before = self.requests
            self.assertTrue((await self.download(link / "output.bin"))["isError"])
            self.assertEqual(self.requests, before)
            self.assertEqual(sentinel.read_bytes(), b"unchanged")
            self.assertFalse((self.outside / "output.bin").exists())
        finally:
            link.rmdir()

    async def test_windows_dot_and_dotdot_components_accepted(self):
        before = self.requests
        spelling = str(self.allowed) + "\\.\\a\\..\\b.bin"
        self.assertFalse((self.allowed / "a").exists())
        result = await self.download(spelling)
        self.assertTrue(result["success"])
        self.assertEqual(self.requests, before + 1)
        self.assertEqual((self.allowed / "b.bin").read_bytes(), b"\x00\xffretained binary")
        self.assertFalse((self.allowed / "a").exists())
        (self.allowed / "a").mkdir()
        (self.allowed / "b.bin").unlink()
        self.assertTrue((await self.download(spelling))["success"])
        self.assertEqual((self.allowed / "b.bin").read_bytes(), b"\x00\xffretained binary")
        self.no_temporary()

    async def test_windows_in_root_junction_component_accepted_planted_after_gate_refused(self):
        real = self.allowed / "real"
        real.mkdir()
        link = self.allowed / "link"
        self.junction(link, real)
        try:
            before = self.requests
            self.assertTrue((await self.download(link / "out.bin"))["success"])
            self.assertEqual(self.requests, before + 1)
            self.assertEqual((real / "out.bin").read_bytes(), b"\x00\xffretained binary")
        finally:
            link.rmdir()
        swapped = self.allowed / "swapped"
        swapped.mkdir()
        sentinel = self.outside / "sentinel.bin"
        sentinel.write_bytes(b"outside unchanged")
        original_gate = paths.gate
        planted = []
        owner = self

        def gate_then_plant(path):
            gated = original_gate(path)
            if not planted:
                swapped.rmdir()
                owner.junction(swapped, owner.outside)
                planted.append(True)
            return gated

        before = self.requests
        try:
            with unittest.mock.patch.object(paths, "gate", gate_then_plant):
                refused = await self.download(swapped / "out.bin")
            self.assertEqual(planted, [True])
            self.assertTrue(swapped.is_junction())
            self.assertTrue(refused["isError"])
            self.assertEqual(self.requests, before)
            self.assertFalse((self.outside / "out.bin").exists())
            self.assertEqual(sentinel.read_bytes(), b"outside unchanged")
        finally:
            if swapped.is_junction():
                swapped.rmdir()
        self.no_temporary()

    async def test_windows_unicode_casefold_sensitive_names_refused(self):
        sensitive = self.allowed / "settings.json"
        sensitive.write_bytes(b"private sentinel")
        print(json.dumps({"ntfs_folds_long_s_onto_settings_json":
                          (self.allowed / "\u017fettings.json").exists()}), flush=True)
        for name in ("\u017fettings.json", "Settings.JSON", "x.\u212aey", "ID_RSA"):
            before = self.requests
            self.assertTrue((await self.download(self.allowed / name))["isError"])
            self.assertEqual(self.requests, before)
        self.assertEqual(sensitive.read_bytes(), b"private sentinel")
        self.assertEqual(sorted(entry.name for entry in self.allowed.iterdir()), ["settings.json"])

    async def test_windows_case_sensitive_directory_keeps_sensitive_and_junction_refusals(self):
        directory = self.allowed / "cs"
        directory.mkdir()
        enabled = subprocess.run(["fsutil.exe", "file", "setCaseSensitiveInfo", str(directory),
                                  "enable"], capture_output=True, timeout=15)
        if enabled.returncode != 0:
            self.skipTest("case_sensitive_directory_unavailable")
        (directory / "settings.json").write_bytes(b"private sentinel")
        for name in ("Settings.JSON", "settings.JSON", "ID_RSA", ".ENV"):
            before = self.requests
            self.assertTrue((await self.download(directory / name))["isError"])
            self.assertEqual(self.requests, before)
        self.assertEqual(sorted(entry.name for entry in directory.iterdir()), ["settings.json"])
        self.assertEqual((directory / "settings.json").read_bytes(), b"private sentinel")
        link = directory / "Link"
        sentinel = self.outside / "sentinel.bin"
        sentinel.write_bytes(b"outside unchanged")
        self.junction(link, self.outside)
        try:
            before = self.requests
            self.assertTrue((await self.download(link / "x.bin"))["isError"])
            self.assertEqual(self.requests, before)
        finally:
            link.rmdir()
        self.assertFalse((self.outside / "x.bin").exists())
        self.assertEqual(sentinel.read_bytes(), b"outside unchanged")

    async def test_windows_file_symlink_refused_when_privilege_available(self):
        sentinel = self.outside / "sentinel.bin"
        sentinel.write_bytes(b"unchanged")
        link = self.allowed / "file-link.bin"
        try:
            link.symlink_to(sentinel)
        except OSError as error:
            if error.winerror == 1314:
                self.skipTest("file_symlink_privilege_unverified")
            raise
        try:
            self.assertTrue((await self.download(link))["isError"])
            self.assertEqual(self.requests, 0)
            self.assertEqual(sentinel.read_bytes(), b"unchanged")
        finally:
            link.unlink()

    async def test_windows_sensitive_alias_ads_device_refused(self):
        sensitive = self.allowed / ".git"
        sensitive.mkdir()
        (sensitive / "guard.bin").write_bytes(b"private sentinel")
        denied = [self.allowed / ".env", sensitive / "guard.bin",
                  str(self.allowed / "file.bin") + ":stream", str(self.allowed / "CON"),
                  str(self.allowed / "trailing."), str(self.allowed / "trailing "),
                  "\\\\?\\" + str(self.allowed / "file.bin")]
        for path in denied:
            self.assertTrue((await self.download(path))["isError"])
        api = filesystem._WindowsApi()
        short_name = api._bind(api.kernel, "GetShortPathNameW",
                              [ct.c_wchar_p, ct.c_wchar_p, ct.c_uint32], ct.c_uint32)
        buffer = ct.create_unicode_buffer(32768)
        length = short_name(str(sensitive), buffer, len(buffer))
        available = bool(length and length < len(buffer) and buffer.value.casefold() != str(sensitive).casefold())
        print(json.dumps({"short_name_alias_available": available}), flush=True)
        if available:
            self.assertTrue((await self.download(Path(buffer.value) / "guard.bin"))["isError"])
        self.assertEqual(self.requests, 0)
        self.assertEqual((sensitive / "guard.bin").read_bytes(), b"private sentinel")

    async def test_windows_secure_source_same_handle_hash_rewind_and_fingerprint(self):
        source = self.allowed / "source.bin"
        payload = b"\x00\xffsource binary" * 1000
        source.write_bytes(payload)
        with filesystem.open_source(str(source)) as (stream, _):
            before = filesystem.fingerprint(stream)
            first = hashlib.sha256(stream.read()).hexdigest()
            stream.seek(0)
            second = hashlib.sha256(stream.read()).hexdigest()
            self.assertEqual(first, second)
            self.assertEqual(first, hashlib.sha256(payload).hexdigest())
            self.assertEqual(filesystem.fingerprint(stream), before)
            probe = subprocess.run([sys.executable, "-I", "-c", _WRITER_PROBE, str(source)],
                                   capture_output=True, timeout=15, check=True)
            self.assertEqual(json.loads(probe.stdout), {"succeeded": False, "winerror": 32})
        self.assertEqual(source.read_bytes(), payload)

    async def test_windows_competing_parent_swap_and_reparse_mutation_blocked(self):
        import httpx

        parent = self.allowed / "parent"
        parent.mkdir()
        destination = parent / "output.bin"
        sentinel = self.outside / "sentinel.bin"
        sentinel.write_bytes(b"outside unchanged")
        payload = b"\x00\xff" * 65_536
        owner = self

        class DuringWrite(httpx.AsyncByteStream):
            async def __aiter__(self):
                yield payload[:65_536]
                result = subprocess.run([sys.executable, "-I", "-c", _PARENT_PROBE,
                    str(parent), str(owner.outside)], capture_output=True, timeout=15, check=True)
                observed = json.loads(result.stdout)
                print(json.dumps({"competing_parent_probe": observed}), flush=True)
                owner.assertFalse(observed["rename_succeeded"])
                owner.assertEqual(observed["rename_error"], 32)
                owner.assertEqual(observed["writer_error"], 32)
                owner.assertTrue(observed["ioctl_attempted"])
                owner.assertFalse(observed["ioctl_succeeded"])
                owner.assertIn(observed["ioctl_error"], (5, 32, 33))
                yield payload[65_536:]

        response = self.response(payload)
        response.stream = DuringWrite()
        self.respond = lambda request: response
        self.assertTrue((await self.download(destination))["success"])
        self.assertEqual(destination.read_bytes(), payload)
        self.assertEqual(sentinel.read_bytes(), b"outside unchanged")
        self.no_temporary()
        parent.rename(self.allowed / "moved")
        (self.allowed / "moved").rename(parent)

    async def test_windows_preexisting_parent_writer_refused_before_http(self):
        parent = self.allowed / "parent"
        parent.mkdir()
        destination = parent / "output.bin"
        api = filesystem._WindowsApi()
        writer = api.create(str(parent), 0x40000000, 7, None, 3, 0x2200000, None)
        if writer in (None, ct.c_void_p(-1).value):
            api.check(0, "CreateFileW.parent_writer_control")
        try:
            self.assertTrue((await self.download(destination))["isError"])
            self.assertEqual(self.requests, 0)
            self.assertFalse(destination.exists())
        finally:
            api.close(writer)
        self.assertTrue((await self.download(destination))["success"])
        self.assertEqual(self.requests, 1)
        self.no_temporary()

    async def test_windows_configured_root_is_not_a_file_destination(self):
        sentinel = self.outside / "sentinel.bin"
        sentinel.write_bytes(b"outside unchanged")
        nested, other = self.allowed / "nested", self.root / "other"
        nested.mkdir()
        other.mkdir()
        for mode, roots, target in (
            ("sole", (self.allowed,), self.allowed),
            ("multiple", (self.allowed, other), self.allowed),
            ("nested", (self.allowed, nested), nested),
        ):
            paths.init({"DIVOID_MCP_FILE_ROOT": os.pathsep.join(map(str, roots))})
            alias = self.root / ("root-alias-" + mode)
            self.junction(alias, target)
            try:
                for spelling in (str(target), str(target).swapcase(),
                                 str(target) + "\\.", str(alias)):
                    before = self.requests
                    self.assertTrue((await self.download(spelling))["isError"])
                    self.assertEqual(self.requests, before)
                    self.assertTrue(target.is_dir())
                    self.assertEqual(sentinel.read_bytes(), b"outside unchanged")
                    self.assertFalse(list(self.root.glob(".divoid-attachment-*")))
                    self.no_temporary()
            finally:
                alias.rmdir()


class GenericDownloadCases(unittest.IsolatedAsyncioTestCase):
    """Registered generic download qualification with synthetic offline HTTP and native files."""

    async def asyncSetUp(self):
        import httpx
        from mcp.server.fastmcp import FastMCP

        self.root = Path(tempfile.mkdtemp(prefix="generic-download-", dir=_SCRATCH))
        self.allowed, self.outside = self.root / "allowed", self.root / "outside"
        self.allowed.mkdir()
        self.outside.mkdir()
        paths.init({"DIVOID_MCP_FILE_ROOT": str(self.allowed)})
        self.payload = b"\x00\xffgeneric graph bytes" * 1000

        async def handler(request):
            self.assertEqual(request.method, "GET")
            self.assertEqual(request.url.host, "offline.invalid")
            self.assertEqual(request.url.path, "/nodes/7/content")
            return httpx.Response(200, content=self.payload,
                                  headers={"content-type": "application/octet-stream"})

        http_client._base_url = "http://offline.invalid"
        http_client._client = httpx.AsyncClient(transport=httpx.MockTransport(handler))
        self.server = FastMCP("offline-native-generic-download")
        self.server.config = configuration.DivoidConfig(base_url=http_client._base_url,
            api_key="synthetic-not-a-credential", source="fixture")
        generic_download.register(self.server)

    async def asyncTearDown(self):
        await http_client.close()
        shutil.rmtree(self.root)
        self.assertFalse(self.root.exists())

    async def download(self, path):
        return await self.server._tool_manager.call_tool("divoid_download_content",
            {"node_id": 7, "path": str(path)})

    def no_temporary(self):
        self.assertFalse(list(self.allowed.rglob(".divoid-attachment-*")))

    async def test_windows_generic_download_success_private_replace(self):
        destination = self.allowed / "nested" / "binary.bin"
        for existing in (False, True):
            if existing:
                destination.write_bytes(b"old exact file")
            result = await self.download(destination)
            self.assertTrue(result["success"])
            self.assertEqual(result["bytes_written"], len(self.payload))
            self.assertEqual(destination.read_bytes(), self.payload)
            self.no_temporary()
        with filesystem.WindowsParent(str(destination)) as parent:
            handle = parent.api.child(parent.handle, destination.name, False)
            try:
                self.assertTrue(parent.api.private_dacl(handle, parent.user))
            finally:
                parent.api.close(handle)
            self.assertTrue(parent.api.private_dacl(parent.handle, parent.user))

    async def test_windows_generic_download_hardlink_destination_preserved(self):
        victim = self.outside / "victim.bin"
        victim.write_bytes(b"ORIGINAL-OUTSIDE")
        linked = self.allowed / "linked.bin"
        os.link(victim, linked)
        self.assertEqual(os.stat(victim).st_nlink, 2)
        result = await self.download(linked)
        self.assertTrue(result["success"])
        self.assertEqual(victim.read_bytes(), b"ORIGINAL-OUTSIDE")
        self.assertEqual(os.stat(victim).st_nlink, 1)
        self.assertEqual(linked.read_bytes(), self.payload)
        self.no_temporary()


class GenericReadCases(unittest.TestCase):
    """Generic path reads through resolve_body against native files."""

    def setUp(self):
        self.root = Path(tempfile.mkdtemp(prefix="generic-read-", dir=_SCRATCH))
        self.allowed, self.outside = self.root / "allowed", self.root / "outside"
        self.allowed.mkdir()
        self.outside.mkdir()
        paths.init({"DIVOID_MCP_FILE_ROOT": str(self.allowed)})
        self.payload = b"\x00\xffgeneric read bytes" * 1000

    def tearDown(self):
        shutil.rmtree(self.root)
        self.assertFalse(self.root.exists())

    def read(self, path):
        return generic_read.resolve_body(None, str(path), "native-generic-read")

    def test_windows_generic_read_parent_swap_blocked(self):
        parent = self.allowed / "parent"
        parent.mkdir()
        source = parent / "source.bin"
        source.write_bytes(self.payload)
        probed = []
        real_open_source = filesystem.open_source

        @contextlib.contextmanager
        def probing_open_source(path):
            with real_open_source(path) as opened:
                result = subprocess.run([sys.executable, "-I", "-c", _PARENT_PROBE,
                    str(parent), str(self.outside)], capture_output=True, timeout=15, check=True)
                probed.append(json.loads(result.stdout))
                yield opened

        with unittest.mock.patch.object(filesystem, "open_source", probing_open_source):
            content, error = self.read(source)
        print(json.dumps({"generic_read_parent_probe": probed}), flush=True)
        self.assertEqual(len(probed), 1)
        self.assertFalse(probed[0]["rename_succeeded"])
        self.assertEqual(probed[0]["rename_error"], 32)
        self.assertEqual(probed[0]["writer_error"], 32)
        self.assertTrue(probed[0]["ioctl_attempted"])
        self.assertFalse(probed[0]["ioctl_succeeded"])
        self.assertIn(probed[0]["ioctl_error"], (5, 32, 33))
        self.assertIsNone(error)
        self.assertEqual(content, self.payload)
        parent.rename(self.allowed / "moved")
        (self.allowed / "moved").rename(parent)

    def test_windows_generic_read_writer_held_refused(self):
        source = self.allowed / "source.bin"
        source.write_bytes(self.payload)
        api = filesystem._WindowsApi()
        writer = api.create(str(source), 0x40000000, 7, None, 3, 0, None)
        if writer in (None, ct.c_void_p(-1).value):
            api.check(0, "CreateFileW.generic_read_writer")
        try:
            content, error = self.read(source)
            self.assertIsNone(content)
            self.assertTrue(error["isError"])
            self.assertTrue(error["content"][0]["text"].startswith("file_read_failed:"))
        finally:
            api.close(writer)
        content, error = self.read(source)
        self.assertIsNone(error)
        self.assertEqual(content, self.payload)


class SafeResult(unittest.TestResult):
    """Emit case outcomes without exception text or synthetic local paths."""

    def addSuccess(self, test):
        super().addSuccess(test)
        print(json.dumps({"case": test._testMethodName, "result": "PASS"}), flush=True)

    def addFailure(self, test, error):
        super().addFailure(test, error)
        self.report(test, "FAIL", error)

    def addError(self, test, error):
        super().addError(test, error)
        self.report(test, "ERROR", error)

    def addSkip(self, test, reason):
        super().addSkip(test, reason)
        print(json.dumps({"case": test._testMethodName, "result": "UNVERIFIED",
                          "reason": reason}), flush=True)

    @staticmethod
    def report(test, outcome, error):
        exception = error[1]
        trace = error[2]
        frames = []
        while trace and trace.tb_next:
            frames.append({"function": trace.tb_frame.f_code.co_name, "line": trace.tb_lineno})
            trace = trace.tb_next
        if trace:
            frames.append({"function": trace.tb_frame.f_code.co_name, "line": trace.tb_lineno})
        print(json.dumps({"case": test._testMethodName, "result": outcome,
            "exception_type": type(exception).__name__, "errno": getattr(exception, "errno", None),
            "winerror": getattr(exception, "winerror", None),
            "function": trace.tb_frame.f_code.co_name if trace else None,
            "line": trace.tb_lineno if trace else None,
            "operation": getattr(exception, "operation", None),
            "ntstatus": getattr(exception, "ntstatus", None), "frames": frames}), flush=True)


def main() -> int:
    """Run only synthetic offline primitive checks and remove owned scratch files."""
    parser = argparse.ArgumentParser()
    parser.add_argument("--scratch")
    parser.add_argument("--check-artifact", action="store_true")
    parser.add_argument("--portable-download-check", action="store_true")
    parser.add_argument("--portable-tools-check", action="store_true")
    arguments = parser.parse_args()
    for relative in _ARTIFACT_FILES:
        if not (_PACKAGE / relative).is_file():
            print(json.dumps({"result": "UNVERIFIED", "reason": "pinned_artifact_incomplete",
                              "missing": relative}))
            return 2
    global paths, filesystem, downloads, generic_download, generic_read, http_client, configuration
    try:
        loaded = load_pinned_sources()
    except Exception as error:
        print(json.dumps({"result": "UNVERIFIED", "reason": "pinned_artifact_load_failed",
                          "exception_type": type(error).__name__}))
        return 2
    paths, filesystem = loaded["paths"], loaded["contained_files"]
    downloads, http_client, configuration = (loaded["tools.teams_download_attachment"],
                                             loaded["http_client"], loaded["config"])
    generic_download = loaded["tools.download_content"]
    generic_read = loaded["tools._content"]
    print(json.dumps({"os": platform.system(), "release": platform.release(),
        "python": platform.python_version(), "includes_registered_download_cases": True,
        "includes_registered_stage_cases": True,
        "artifact_sha256": {relative: hashlib.sha256((_PACKAGE / relative).read_bytes()).hexdigest()
                            for relative in _ARTIFACT_FILES},
        "module_sha256": hashlib.sha256(Path(filesystem.__file__).read_bytes()).hexdigest(),
        "fixture_sha256": hashlib.sha256(Path(__file__).read_bytes()).hexdigest()}))
    if arguments.check_artifact:
        print(json.dumps({"result": "PASS", "artifact_only": True, "native_cases_executed": 0}))
        return 0
    if not arguments.scratch:
        parser.error("--scratch is required unless --check-artifact is used")
    if os.name != "nt" and not (arguments.portable_download_check or arguments.portable_tools_check):
        print(json.dumps({"result": "UNVERIFIED", "reason": "native Windows required"}))
        return 2
    if os.name == "nt":
        print(json.dumps({"configured_root_volumes": configured_root_volumes()}), flush=True)
    global _SCRATCH
    _SCRATCH = Path(arguments.scratch).resolve()
    existed = _SCRATCH.exists()
    _SCRATCH.mkdir(parents=False, exist_ok=True)
    result = SafeResult()
    previous_log_threshold = logging.root.manager.disable
    logging.disable(logging.CRITICAL)
    try:
        with warnings.catch_warnings(record=True) as captured:
            stage_cases = loaded["native_stage_fixture"].install_stage_cases(loaded, _SCRATCH)
            if arguments.portable_download_check or arguments.portable_tools_check:
                suite = unittest.TestSuite(DownloadCases(name) for name in (
                    "test_windows_download_success_and_existing_replace",
                    "test_windows_pending_unavailable_and_http_errors_never_create_parents",
                    "test_windows_download_failure_cleanup"))
                if arguments.portable_tools_check:
                    suite.addTests(stage_cases(name) for name in (
                        "test_windows_stage_same_handle_hash_rewind",
                        "test_windows_stage_reply_preserves_saved_uuid",
                        "test_windows_stage_mutation_fingerprint",
                        "test_windows_stage_sensitive_and_outside_refused",
                        "test_windows_stage_cancellation_releases_source_and_ancestors"))
            else:
                suite = unittest.TestSuite([
                    unittest.defaultTestLoader.loadTestsFromTestCase(PrimitiveCases),
                    unittest.defaultTestLoader.loadTestsFromTestCase(DownloadCases),
                    unittest.defaultTestLoader.loadTestsFromTestCase(GenericDownloadCases),
                    unittest.defaultTestLoader.loadTestsFromTestCase(GenericReadCases),
                    unittest.defaultTestLoader.loadTestsFromTestCase(stage_cases)])
            suite.run(result)
            print(json.dumps({"warning_categories": sorted({type(warning.message).__name__
                                                           for warning in captured})}))
    finally:
        logging.disable(previous_log_threshold)
        if not existed:
            _SCRATCH.rmdir()
    print(json.dumps({"executed": result.testsRun, "failures": len(result.failures),
        "errors": len(result.errors), "skips": len(result.skipped),
        "scope": "portable-tools" if arguments.portable_tools_check else "portable-download" if arguments.portable_download_check else "native-download-stage"}))
    return 0 if result.wasSuccessful() else 1


if __name__ == "__main__":
    raise SystemExit(main())
