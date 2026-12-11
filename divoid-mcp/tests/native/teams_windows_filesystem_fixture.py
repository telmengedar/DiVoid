"""Run offline native Teams filesystem qualification against disposable synthetic files."""

from __future__ import annotations

import argparse
import ctypes as ct
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import platform
import shutil
import struct
import subprocess
import sys
import tempfile
from types import ModuleType
import unittest

_PACKAGE = Path(__file__).resolve().parents[2]
_ARTIFACT_FILES = (
    "tests/native/teams_windows_filesystem_fixture.py",
    "src/divoid_mcp/errors.py",
    "src/divoid_mcp/paths.py",
    "src/divoid_mcp/teams_filesystem.py",
)

_SCRATCH: Path
paths: ModuleType
filesystem: ModuleType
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


def load_pinned_sources() -> dict[str, ModuleType]:
    """Load the closed source artifact under a private package identity."""
    namespace = "_divoid_teams_native_fixture"
    package = ModuleType(namespace)
    package.__path__ = []
    sys.modules[namespace] = package
    loaded = {}
    for relative in _ARTIFACT_FILES[1:]:
        source = _PACKAGE / relative
        name = source.stem
        qualified = namespace + "." + name
        specification = importlib.util.spec_from_file_location(qualified, source)
        module = importlib.util.module_from_spec(specification)
        sys.modules[qualified] = module
        specification.loader.exec_module(module)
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
        return filesystem.WindowsParent(str(self.root / name), paths.roots(), paths.gate,
                                        create=create)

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
    arguments = parser.parse_args()
    for relative in _ARTIFACT_FILES:
        if not (_PACKAGE / relative).is_file():
            print(json.dumps({"result": "UNVERIFIED", "reason": "pinned_artifact_incomplete",
                              "missing": relative}))
            return 2
    global paths, filesystem
    try:
        loaded = load_pinned_sources()
    except Exception as error:
        print(json.dumps({"result": "UNVERIFIED", "reason": "pinned_artifact_load_failed",
                          "exception_type": type(error).__name__}))
        return 2
    paths, filesystem = loaded["paths"], loaded["teams_filesystem"]
    print(json.dumps({"os": platform.system(), "release": platform.release(),
        "python": platform.python_version(), "primitive_only": True,
        "artifact_sha256": {relative: hashlib.sha256((_PACKAGE / relative).read_bytes()).hexdigest()
                            for relative in _ARTIFACT_FILES},
        "module_sha256": hashlib.sha256(Path(filesystem.__file__).read_bytes()).hexdigest(),
        "fixture_sha256": hashlib.sha256(Path(__file__).read_bytes()).hexdigest()}))
    if arguments.check_artifact:
        print(json.dumps({"result": "PASS", "artifact_only": True, "native_cases_executed": 0}))
        return 0
    if not arguments.scratch:
        parser.error("--scratch is required unless --check-artifact is used")
    if os.name != "nt":
        print(json.dumps({"result": "UNVERIFIED", "reason": "native Windows required"}))
        return 2
    global _SCRATCH
    _SCRATCH = Path(arguments.scratch).resolve()
    existed = _SCRATCH.exists()
    _SCRATCH.mkdir(parents=False, exist_ok=True)
    result = SafeResult()
    try:
        unittest.defaultTestLoader.loadTestsFromTestCase(PrimitiveCases).run(result)
    finally:
        if not existed:
            _SCRATCH.rmdir()
    print(json.dumps({"executed": result.testsRun, "failures": len(result.failures),
        "errors": len(result.errors), "skips": len(result.skipped)}))
    return 0 if result.wasSuccessful() else 1


if __name__ == "__main__":
    raise SystemExit(main())
