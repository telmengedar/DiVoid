"""Handle-relative contained file primitives: gated source open and atomic destination publication."""

from __future__ import annotations

import ctypes as ct
import ntpath
import os
import re
import secrets
import stat
from collections.abc import Iterator
from contextlib import contextmanager
from typing import BinaryIO

from . import paths

_DWORD = ct.c_uint32
_HANDLE = ct.c_void_p
_READ = 0x80000000
_WRITE = 0x40000000
_DELETE = 0x10000
_READ_CONTROL = 0x20000
_SYNCHRONIZE = 0x100000
_DIRECTORY = 0x10
_REPARSE = 0x400
_FULL_ACCESS = 0x1F01FF


class UnsupportedFilesystem(OSError):
    """The runtime or volume cannot supply the required contained byte operations."""


class _UnicodeString(ct.Structure):
    _fields_ = [("Length", ct.c_uint16), ("MaximumLength", ct.c_uint16),
                ("Buffer", ct.c_void_p)]


class _ObjectAttributes(ct.Structure):
    _fields_ = [("Length", _DWORD), ("RootDirectory", _HANDLE),
                ("ObjectName", ct.POINTER(_UnicodeString)), ("Attributes", _DWORD),
                ("SecurityDescriptor", ct.c_void_p), ("SecurityQualityOfService", ct.c_void_p)]


class _IoStatusBlock(ct.Structure):
    _fields_ = [("Status", ct.c_void_p), ("Information", ct.c_size_t)]


class _FileInformation(ct.Structure):
    _fields_ = [("Attributes", _DWORD), ("Creation", _DWORD * 2),
                ("Access", _DWORD * 2), ("Write", _DWORD * 2), ("Volume", _DWORD),
                ("SizeHigh", _DWORD), ("SizeLow", _DWORD), ("Links", _DWORD),
                ("IndexHigh", _DWORD), ("IndexLow", _DWORD)]


class _BasicInformation(ct.Structure):
    _fields_ = [("Creation", ct.c_int64), ("Access", ct.c_int64),
                ("Write", ct.c_int64), ("Change", ct.c_int64), ("Attributes", _DWORD)]


class _RenameInformation(ct.Structure):
    _fields_ = [("ReplaceIfExists", ct.c_ubyte), ("RootDirectory", _HANDLE),
                ("FileNameLength", _DWORD), ("FileName", ct.c_uint16 * 1)]


class _Acl(ct.Structure):
    _fields_ = [("Revision", ct.c_ubyte), ("Reserved", ct.c_ubyte),
                ("Size", ct.c_uint16), ("AceCount", ct.c_uint16),
                ("Reserved2", ct.c_uint16)]


class _AllowAce(ct.Structure):
    _fields_ = [("Type", ct.c_ubyte), ("Flags", ct.c_ubyte),
                ("Size", ct.c_uint16), ("Mask", _DWORD), ("SidStart", _DWORD)]


def _component(name: str) -> str:
    if (not name or name in (".", "..") or name[-1:] in (".", " ")
            or any(character in name for character in '\\/:\x00<>"|?*')
            or any(ord(character) < 32 for character in name)
            or re.fullmatch(r"(?:CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³])(?:\..*)?",
                            name, re.IGNORECASE)):
        raise ValueError("Unsupported Windows path component.")
    return name


def _local_path(path: str) -> tuple[str, list[str]]:
    path = path.replace("/", "\\")
    drive, tail = ntpath.splitdrive(path)
    if not re.fullmatch(r"[A-Za-z]:", drive) or not tail.startswith("\\"):
        raise UnsupportedFilesystem("A local Windows drive path is required.")
    return drive + "\\", [_component(part) for part in tail[1:].split("\\") if part]


def _file_root(destination: str, windows: bool = False) -> str:
    flavor = ntpath if windows else os.path
    normalize = lambda path: flavor.normcase(flavor.normpath(path))
    roots = paths.roots()
    target = normalize(destination)
    if any(target == normalize(root) for root in roots):
        raise ValueError("A configured filesystem root is a directory, not a file target.")
    candidates = paths.containing_roots(destination, flavor)
    if not candidates:
        raise ValueError("No authorized filesystem file parent.")
    return max(candidates, key=len)


class _WindowsApi:
    """Explicit native ABI and owned process-user security descriptor."""

    def __init__(self) -> None:
        if os.name != "nt":
            raise UnsupportedFilesystem("Native Windows filesystem is unavailable.")
        self.kernel = ct.WinDLL("kernel32", use_last_error=True)
        self.security = ct.WinDLL("advapi32", use_last_error=True)
        self.native = ct.WinDLL("ntdll", use_last_error=True)
        self.close = self._bind(self.kernel, "CloseHandle", [_HANDLE], ct.c_int)
        self.free = self._bind(self.kernel, "LocalFree", [ct.c_void_p], ct.c_void_p)
        self.create = self._bind(self.kernel, "CreateFileW", [ct.c_wchar_p, _DWORD,
            _DWORD, ct.c_void_p, _DWORD, _DWORD, _HANDLE], _HANDLE)
        self.information = self._bind(self.kernel, "GetFileInformationByHandle",
            [_HANDLE, ct.POINTER(_FileInformation)], ct.c_int)
        self.information_ex = self._bind(self.kernel, "GetFileInformationByHandleEx",
            [_HANDLE, ct.c_int, ct.c_void_p, _DWORD], ct.c_int)
        self.file_type = self._bind(self.kernel, "GetFileType", [_HANDLE], _DWORD)
        self.final_name = self._bind(self.kernel, "GetFinalPathNameByHandleW",
            [_HANDLE, ct.c_wchar_p, _DWORD, _DWORD], _DWORD)
        self.volume = self._bind(self.kernel, "GetVolumeInformationByHandleW",
            [_HANDLE, ct.c_wchar_p, _DWORD, ct.POINTER(_DWORD), ct.POINTER(_DWORD),
             ct.POINTER(_DWORD), ct.c_wchar_p, _DWORD], ct.c_int)
        self.drive_type = self._bind(self.kernel, "GetDriveTypeW", [ct.c_wchar_p], _DWORD)
        self.set_information = self._bind(self.kernel, "SetFileInformationByHandle",
            [_HANDLE, ct.c_int, ct.c_void_p, _DWORD], ct.c_int)
        self.flush = self._bind(self.kernel, "FlushFileBuffers", [_HANDLE], ct.c_int)
        self.wait = self._bind(self.kernel, "WaitForSingleObject", [_HANDLE, _DWORD], _DWORD)
        self.nt_create = self._bind(self.native, "NtCreateFile", [ct.POINTER(_HANDLE),
            _DWORD, ct.POINTER(_ObjectAttributes), ct.POINTER(_IoStatusBlock),
            ct.c_void_p, _DWORD, _DWORD, _DWORD, _DWORD, ct.c_void_p, _DWORD], ct.c_int32)
        self.nt_error = self._bind(self.native, "RtlNtStatusToDosError", [ct.c_int32], _DWORD)
        self.nt_set = self._bind(self.native, "NtSetInformationFile", [_HANDLE,
            ct.POINTER(_IoStatusBlock), ct.c_void_p, _DWORD, ct.c_int], ct.c_int32)
        self.get_process = self._bind(self.kernel, "GetCurrentProcess", [], _HANDLE)
        self.open_token = self._bind(self.security, "OpenProcessToken",
            [_HANDLE, _DWORD, ct.POINTER(_HANDLE)], ct.c_int)
        self.token_information = self._bind(self.security, "GetTokenInformation",
            [_HANDLE, ct.c_int, ct.c_void_p, _DWORD, ct.POINTER(_DWORD)], ct.c_int)
        self.sid_string = self._bind(self.security, "ConvertSidToStringSidW",
            [ct.c_void_p, ct.POINTER(ct.c_void_p)], ct.c_int)
        self.convert_sd = self._bind(self.security, "ConvertStringSecurityDescriptorToSecurityDescriptorW",
            [ct.c_wchar_p, _DWORD, ct.POINTER(ct.c_void_p), ct.POINTER(_DWORD)], ct.c_int)
        self.get_security = self._bind(self.security, "GetSecurityInfo", [_HANDLE,
            ct.c_int, _DWORD, ct.c_void_p, ct.c_void_p, ct.POINTER(ct.c_void_p),
            ct.c_void_p, ct.POINTER(ct.c_void_p)], _DWORD)
        self.control = self._bind(self.security, "GetSecurityDescriptorControl",
            [ct.c_void_p, ct.POINTER(ct.c_uint16), ct.POINTER(_DWORD)], ct.c_int)
        self.get_ace = self._bind(self.security, "GetAce",
            [ct.c_void_p, _DWORD, ct.POINTER(ct.c_void_p)], ct.c_int)
        self.equal_sid = self._bind(self.security, "EqualSid",
            [ct.c_void_p, ct.c_void_p], ct.c_int)

    @staticmethod
    def _bind(library, name, arguments, result):
        try:
            function = getattr(library, name)
        except AttributeError as exc:
            raise UnsupportedFilesystem("A required native filesystem API is unavailable.") from exc
        function.argtypes = arguments
        function.restype = result
        return function

    @staticmethod
    def check(success: int, operation: str = "Win32") -> None:
        if not success:
            error = ct.get_last_error()
            failure = OSError(error, "Windows filesystem operation failed.")
            failure.operation = operation
            raise failure

    def metadata(self, handle: int, directory: bool) -> _FileInformation:
        info = _FileInformation()
        self.check(self.information(handle, ct.byref(info)), "GetFileInformationByHandle")
        if (self.file_type(handle) != 1 or bool(info.Attributes & _DIRECTORY) != directory
                or info.Attributes & _REPARSE):
            raise ValueError("Windows object is not an ordinary non-reparse disk object.")
        return info

    def name(self, handle: int) -> str:
        length = self.final_name(handle, None, 0, 0)
        self.check(length, "GetFinalPathNameByHandleW.length")
        buffer = ct.create_unicode_buffer(length + 1)
        result = self.final_name(handle, buffer, len(buffer), 0)
        self.check(result and result < len(buffer), "GetFinalPathNameByHandleW.name")
        if not buffer.value.startswith("\\\\?\\"):
            raise ValueError("Unsupported final Windows namespace.")
        ordinary = buffer.value[4:]
        _local_path(ordinary)
        return ordinary

    def filesystem(self, handle: int) -> str:
        filesystem = ct.create_unicode_buffer(64)
        flags = _DWORD()
        self.check(self.volume(handle, None, 0, None, None, ct.byref(flags),
                               filesystem, len(filesystem)), "GetVolumeInformationByHandleW")
        if filesystem.value != "NTFS" or not flags.value & 8:
            raise UnsupportedFilesystem("A local NTFS volume with persistent ACLs is required.")
        return filesystem.value

    def private_descriptor(self) -> tuple[int, ct.Array]:
        token = _HANDLE()
        self.check(self.open_token(self.get_process(), 8, ct.byref(token)), "OpenProcessToken")
        try:
            length = _DWORD()
            self.token_information(token, 1, None, 0, ct.byref(length))
            buffer = ct.create_string_buffer(length.value)
            self.check(self.token_information(token, 1, buffer, len(buffer), ct.byref(length)),
                       "GetTokenInformation")
            sid = ct.cast(buffer, ct.POINTER(ct.c_void_p)).contents.value
            text = ct.c_void_p()
            self.check(self.sid_string(sid, ct.byref(text)), "ConvertSidToStringSidW")
            try:
                sddl = "D:P(A;;FA;;;" + ct.wstring_at(text) + ")"
                descriptor = ct.c_void_p()
                self.check(self.convert_sd(sddl, 1, ct.byref(descriptor), None),
                           "ConvertStringSecurityDescriptorToSecurityDescriptorW")
                return descriptor.value, buffer
            finally:
                self.free(text)
        finally:
            self.close(token)

    def private_dacl(self, handle: int, user: ct.Array) -> bool:
        descriptor = ct.c_void_p()
        acl = ct.c_void_p()
        error = self.get_security(handle, 1, 4, None, None, ct.byref(acl),
                                  None, ct.byref(descriptor))
        if error:
            raise OSError(error, "Windows security query failed.")
        try:
            control, revision = ct.c_uint16(), _DWORD()
            self.check(self.control(descriptor, ct.byref(control), ct.byref(revision)),
                       "GetSecurityDescriptorControl")
            if not (control.value & 0x1000 and control.value & 4 and acl.value):
                return False
            if ct.cast(acl, ct.POINTER(_Acl)).contents.AceCount != 1:
                return False
            ace = ct.c_void_p()
            self.check(self.get_ace(acl, 0, ct.byref(ace)), "GetAce")
            entry = ct.cast(ace, ct.POINTER(_AllowAce)).contents
            sid = ct.cast(user, ct.POINTER(ct.c_void_p)).contents.value
            return bool(entry.Type == 0 and entry.Flags == 0 and entry.Mask == _FULL_ACCESS
                        and self.equal_sid(ace.value + _AllowAce.SidStart.offset, sid))
        finally:
            self.free(descriptor)

    def child(self, parent: int, name: str, directory: bool, create: bool = False,
              private: int | None = None, writable: bool = False) -> int:
        encoded = _component(name).encode("utf-16-le")
        if len(encoded) > 65532:
            raise ValueError("Windows path component is too long.")
        buffer = ct.create_string_buffer(encoded + b"\x00\x00")
        string = _UnicodeString(len(encoded), len(encoded) + 2, ct.addressof(buffer))
        attributes = _ObjectAttributes(ct.sizeof(_ObjectAttributes), parent,
            ct.pointer(string), 0x40, private, None)
        handle, status = _HANDLE(), _IoStatusBlock()
        access = _READ_CONTROL | _SYNCHRONIZE | (0x81 if directory else _READ)
        if writable:
            access |= _WRITE | _DELETE
        options = 0x200000 | 0x20 | (1 if directory else 0x40)
        result = self.nt_create(ct.byref(handle), access, ct.byref(attributes),
            ct.byref(status), None, 0, 0 if writable else 1, 2 if create else 1,
            options, None, 0)
        if result < 0:
            raise OSError(self.nt_error(result), "Windows relative open failed.")
        try:
            self.metadata(handle.value, directory)
            return handle.value
        except BaseException:
            self.close(handle)
            raise

    def rename(self, handle: int, name: str) -> None:
        encoded = _component(name).encode("utf-16-le")
        size = ct.sizeof(_RenameInformation) + len(encoded) + 2
        buffer = ct.create_string_buffer(size)
        info = ct.cast(buffer, ct.POINTER(_RenameInformation)).contents
        info.ReplaceIfExists, info.RootDirectory, info.FileNameLength = 1, None, len(encoded)
        ct.memmove(ct.addressof(buffer) + _RenameInformation.FileName.offset, encoded, len(encoded))
        status = _IoStatusBlock()
        result = self.nt_set(handle, ct.byref(status), buffer, size, 10)
        if result == 0x103:
            self.check(self.wait(handle, 0xFFFFFFFF) == 0,
                       "WaitForSingleObject.NtSetInformationFile")
            result = ct.c_int32(status.Status or 0).value
        if result != 0:
            failure = OSError(self.nt_error(result), "Windows same-directory rename failed.")
            failure.operation = "NtSetInformationFile.FileRenameInformation"
            failure.ntstatus = result & 0xFFFFFFFF
            raise failure

    def discard(self, handle: int) -> None:
        disposition = ct.c_ubyte(1)
        self.check(self.set_information(handle, 4, ct.byref(disposition), 1),
                   "SetFileInformationByHandle.FileDispositionInfo")


class WindowsParent:
    """Retain verified non-reparse ancestors through a local NTFS parent directory."""

    def __init__(self, path: str, create: bool = False, missing_ok: bool = False) -> None:
        gated = paths.gate(path)
        root = _file_root(gated, True)
        self.api = _WindowsApi()
        self.destination = gated
        self.handles: list[int] = []
        self.pending: list[str] = []
        drive, components = _local_path(gated)
        raw_drive, raw_tail = ntpath.splitdrive(path.replace("/", "\\"))
        if raw_drive and not raw_tail.startswith("\\"):
            raise UnsupportedFilesystem("Drive-relative Windows paths are unsupported.")
        for component in raw_tail.split("\\"):
            if component and component not in (".", ".."):
                _component(component)
        if not components:
            raise ValueError("No authorized Windows file parent.")
        root_drive, root_parts = _local_path(root)
        if root_drive.casefold() != drive.casefold() or self.api.drive_type(drive) != 3:
            raise UnsupportedFilesystem("A local fixed drive is required.")
        self.leaf = components[-1]
        self.descriptor, self.user = self.api.private_descriptor()
        try:
            anchor = self.api.create(drive, 0x81 | _READ_CONTROL | _SYNCHRONIZE,
                1, None, 3, 0x2000000 | 0x200000, None)
            if anchor in (None, ct.c_void_p(-1).value):
                self.api.check(0, "CreateFileW.volume_anchor")
            self.handles.append(anchor)
            volume = self.api.metadata(anchor, True).Volume
            self.api.filesystem(anchor)
            if self.api.name(anchor).casefold() != drive.casefold():
                raise ValueError("Windows volume anchor changed.")
            for index, part in enumerate(components[:-1]):
                try:
                    child = self.api.child(self.handles[-1], part, True)
                except OSError as exc:
                    if missing_ok and index >= len(root_parts) and exc.errno in (2, 3):
                        self.pending = components[index:-1]
                        break
                    if not create or index < len(root_parts) or exc.errno not in (2, 3):
                        raise
                    child = self.api.child(self.handles[-1], part, True, True, self.descriptor)
                    self.handles.append(child)
                    if not self.api.private_dacl(child, self.user):
                        raise ValueError("Private directory DACL was not established.")
                    child = None
                if child is not None:
                    self.handles.append(child)
                if self.api.metadata(self.handles[-1], True).Volume != volume:
                    raise ValueError("Windows volume changed.")
                actual = self.api.name(self.handles[-1])
                expected = ntpath.join(drive, *components[:index + 1])
                if ntpath.normcase(actual) != ntpath.normcase(expected):
                    if index < len(root_parts) - 1:
                        raise ValueError("Windows ancestor alias changed.")
                if index >= len(root_parts) - 1:
                    paths.gate(actual)
        except BaseException:
            self.close()
            raise

    @property
    def handle(self) -> int:
        """The retained final parent handle."""
        return self.handles[-1]

    def close(self) -> None:
        """Release all retained handles and the private descriptor."""
        for handle in reversed(self.handles):
            self.api.close(handle)
        self.handles.clear()
        if self.descriptor:
            self.api.free(self.descriptor)
            self.descriptor = None

    def writer(self) -> WindowsDestination:
        """Create missing private parents and one owned atomic destination attempt."""
        while self.pending:
            name = self.pending[0]
            created = True
            try:
                child = self.api.child(self.handle, name, True, True, self.descriptor)
            except OSError as exc:
                if exc.errno != 183:
                    raise
                child = self.api.child(self.handle, name, True)
                created = False
            self.handles.append(child)
            if created and not self.api.private_dacl(child, self.user):
                raise ValueError("Private directory DACL was not established.")
            paths.gate(self.api.name(child))
            self.pending.pop(0)
        return WindowsDestination(self)

    def __enter__(self) -> WindowsParent:
        return self

    def __exit__(self, *exception) -> None:
        self.close()


class WindowsDestination:
    """An exclusive private sibling file published through its pinned parent handle."""

    def __init__(self, parent: WindowsParent) -> None:
        import msvcrt

        self.parent = parent
        self.stream: BinaryIO | None = None
        self.committed = False
        name = ".divoid-attachment-" + secrets.token_hex(16)
        handle = parent.api.child(parent.handle, name, False, True, parent.descriptor, True)
        try:
            if not parent.api.private_dacl(handle, parent.user):
                raise ValueError("Private temporary DACL was not established.")
            paths.gate(parent.api.name(handle))
            fd = msvcrt.open_osfhandle(handle, os.O_BINARY | os.O_RDWR)
        except BaseException:
            try:
                parent.api.discard(handle)
            finally:
                parent.api.close(handle)
            raise
        try:
            self.stream = os.fdopen(fd, "w+b")
        except BaseException:
            try:
                parent.api.discard(handle)
            finally:
                os.close(fd)
            raise

    @property
    def handle(self) -> int:
        """The handle owned by the writable stream."""
        import msvcrt

        return msvcrt.get_osfhandle(self.stream.fileno())

    def commit(self) -> None:
        """Flush and atomically replace the final leaf through the retained parent."""
        self.stream.flush()
        self.parent.api.check(self.parent.api.flush(self.handle), "FlushFileBuffers")
        try:
            existing = self.parent.api.child(self.parent.handle, self.parent.leaf, False)
        except OSError as exc:
            if exc.errno not in (2, 3):
                raise
        else:
            try:
                paths.gate(self.parent.api.name(existing))
            finally:
                self.parent.api.close(existing)
        self.parent.api.rename(self.handle, self.parent.leaf)
        self.committed = True

    def __enter__(self) -> WindowsDestination:
        return self

    def __exit__(self, *exception) -> None:
        try:
            if not self.committed:
                self.parent.api.discard(self.handle)
        finally:
            self.stream.close()


def _posix_supported() -> bool:
    required = {os.open, os.mkdir, os.unlink, os.rename, os.stat, os.access}
    return (
        all(getattr(os, flag, 0) != 0 for flag in ("O_DIRECTORY", "O_NOFOLLOW"))
        and required <= getattr(os, "supports_dir_fd", set())
    )


def _posix_parent(destination: str, create: bool) -> int:
    root = _file_root(destination)
    relative = os.path.relpath(os.path.dirname(destination), root)
    directory = os.open(root, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW)
    try:
        for part in (() if relative == "." else relative.split(os.sep)):
            if create:
                try:
                    os.mkdir(part, 0o700, dir_fd=directory)
                except FileExistsError:
                    pass
            child = os.open(part, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW, dir_fd=directory)
            os.close(directory)
            directory = child
        return directory
    except BaseException:
        os.close(directory)
        raise


class PosixDestination:
    """One exclusive POSIX sibling temporary file and atomic publication."""

    def __init__(self, target: PosixParent) -> None:
        self.target = target
        self.directory = _posix_parent(target.destination, True)
        self.temporary: str | None = None
        try:
            name = ".divoid-attachment-" + secrets.token_hex(16)
            fd = os.open(name, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW,
                         0o600, dir_fd=self.directory)
            self.temporary = name
            try:
                self.stream = os.fdopen(fd, "wb")
            except BaseException:
                os.close(fd)
                raise
        except BaseException:
            self.close()
            raise

    def commit(self) -> None:
        """Flush verified bytes and atomically replace the destination entry."""
        self.stream.flush()
        os.fsync(self.stream.fileno())
        self.stream.close()
        try:
            existing = os.stat(os.path.basename(self.target.destination),
                               dir_fd=self.directory, follow_symlinks=False)
        except FileNotFoundError:
            pass
        else:
            if not os.access(os.path.basename(self.target.destination), os.W_OK,
                             dir_fd=self.directory, follow_symlinks=False):
                raise PermissionError("Destination is not writable and is not replaced.")
        os.replace(self.temporary, os.path.basename(self.target.destination),
                   src_dir_fd=self.directory, dst_dir_fd=self.directory)
        self.temporary = None

    def close(self) -> None:
        """Remove only this attempt's unpublished temporary entry and release its parent."""
        try:
            if self.temporary is not None:
                try:
                    os.unlink(self.temporary, dir_fd=self.directory)
                except FileNotFoundError:
                    pass
        finally:
            os.close(self.directory)

    def __enter__(self) -> PosixDestination:
        return self

    def __exit__(self, *exception) -> None:
        try:
            self.stream.close()
        finally:
            self.close()


class PosixParent:
    """A gated POSIX destination whose parent is acquired only when writing starts."""

    def __init__(self, destination: str) -> None:
        self.destination = destination

    def writer(self) -> PosixDestination:
        """Create the descriptor-relative atomic output attempt."""
        return PosixDestination(self)

    def __enter__(self) -> PosixParent:
        return self

    def __exit__(self, *exception) -> None:
        pass


def prepare_destination(path: str) -> WindowsParent | PosixParent:
    """Validate the destination and runtime before network or private filesystem mutation."""
    if os.name == "nt":
        return WindowsParent(path, missing_ok=True)
    destination = paths.gate(path)
    _file_root(destination)
    if not _posix_supported():
        raise UnsupportedFilesystem("No-follow flags and directory descriptors are required.")
    return PosixParent(destination)


@contextmanager
def open_source(path: str) -> Iterator[tuple[BinaryIO, str]]:
    """Yield one verified regular binary source and its gated path while retaining its parent boundary."""
    if os.name == "nt":
        import msvcrt

        with WindowsParent(path) as parent:
            handle = parent.api.child(parent.handle, parent.leaf, False)
            try:
                paths.gate(parent.api.name(handle))
                fd = msvcrt.open_osfhandle(handle, os.O_RDONLY | os.O_BINARY)
            except BaseException:
                parent.api.close(handle)
                raise
            try:
                stream = os.fdopen(fd, "rb")
            except BaseException:
                os.close(fd)
                raise
            with stream:
                yield stream, parent.destination
    else:
        destination = paths.gate(path)
        if not _posix_supported() or not hasattr(os, "O_NONBLOCK"):
            raise UnsupportedFilesystem("No-follow flags and directory descriptors are required.")
        directory = _posix_parent(destination, False)
        try:
            fd = os.open(os.path.basename(destination), os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK,
                         dir_fd=directory)
        finally:
            os.close(directory)
        try:
            if not stat.S_ISREG(os.fstat(fd).st_mode):
                raise ValueError("Source is not a regular file.")
            stream = os.fdopen(fd, "rb")
        except BaseException:
            os.close(fd)
            raise
        with stream:
            yield stream, destination


def fingerprint(stream: BinaryIO) -> tuple[int, ...]:
    """Return identity, size and mutation metadata for the retained source handle."""
    if os.name == "nt":
        import msvcrt

        api = _WindowsApi()
        handle = msvcrt.get_osfhandle(stream.fileno())
        info, basic = api.metadata(handle, False), _BasicInformation()
        api.check(api.information_ex(handle, 0, ct.byref(basic), ct.sizeof(basic)),
                  "GetFileInformationByHandleEx.FileBasicInfo")
        return (info.Volume, info.IndexHigh, info.IndexLow, info.SizeHigh, info.SizeLow,
                basic.Write, basic.Change)
    info = os.fstat(stream.fileno())
    return info.st_dev, info.st_ino, info.st_size, info.st_mtime_ns, info.st_ctime_ns
