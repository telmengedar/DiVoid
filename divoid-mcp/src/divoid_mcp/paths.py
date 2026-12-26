"""Filesystem-path containment gate: validates a caller-supplied path against a frozen root list."""

from __future__ import annotations

import fnmatch
import logging
import os
import re
import unicodedata
from pathlib import Path
from typing import Final

from .errors import InvariantViolation

logger = logging.getLogger(__name__)

ENV_VAR: Final[str] = "DIVOID_MCP_FILE_ROOT"
ENV_CREDENTIALS: Final[str] = "DIVOID_MCP_CREDENTIALS"
LEGACY_SECRET_FILE_PATH = Path.home() / ".claude" / "secrets" / ".divoid-online"

_NAMESPACE_PREFIX: Final[re.Pattern[str]] = re.compile(r"[\\/]{2,}[?.][\\/]")

_SENSITIVE_NAME_PATTERNS: Final[tuple[str, ...]] = (
    ".git",
    ".env*",
    ".npmrc",
    ".pypirc",
    ".netrc",
    "pip.conf",
    "pip.ini",
    "*.pem",
    "*.key",
    "*.pfx",
    "*.p12",
    "id_rsa",
    "id_dsa",
    "id_ecdsa",
    "id_ed25519",
    ".mcp.json",
    "settings.json",
    "settings.local.json",
)

_roots: tuple[str, ...] = ()
_credential_files: tuple[Path, ...] = ()


def credentials_path(env: "os._Environ[str] | dict[str, str]") -> Path:
    """Returns the absolute path of the credentials file `onboard` writes for this
    environment: the file DIVOID_MCP_CREDENTIALS names, else the default one."""
    named = env.get(ENV_CREDENTIALS, "").strip()
    path = Path(named).expanduser() if named else Path.home() / ".divoid-mcp" / "credentials"
    return path.absolute()


def init(env: "os._Environ[str] | dict[str, str] | None" = None) -> None:
    """Establishes the frozen root list for the process lifetime from DIVOID_MCP_FILE_ROOT,
    or the cwd, and the credential files no file tool may touch. Raises only when
    DIVOID_MCP_FILE_ROOT is unset or empty and the cwd cannot be resolved."""
    global _roots, _credential_files

    if env is None:
        env = os.environ

    _credential_files = (credentials_path(env), credentials_path({}), LEGACY_SECRET_FILE_PATH)

    raw = env.get(ENV_VAR)
    candidates = [p for p in raw.split(os.pathsep) if p] if raw else [os.getcwd()]

    resolved: list[str] = []
    for candidate in candidates:
        try:
            real = os.path.realpath(candidate)
        except Exception as exc:
            logger.warning(
                "%s: root candidate %r could not be resolved (%s) -- discarded.",
                ENV_VAR, candidate, exc,
            )
            continue
        if not _is_usable_root(real):
            logger.warning(
                "%s: root candidate %r resolved to %r, which is a filesystem/drive root "
                "or the user's home directory -- discarded as too broad to be a safe "
                "containment boundary.",
                ENV_VAR, candidate, real,
            )
            continue
        resolved.append(real)

    _roots = tuple(resolved)

    if not _roots:
        logger.warning(
            "No usable filesystem root configured. divoid_download_content and "
            "divoid_set_content(path=...) will return file_root_unusable for every "
            "call until %s is set to a valid %s-separated directory list. "
            "See divoid-mcp/README.md.",
            ENV_VAR, os.pathsep,
        )
    else:
        logger.info("Filesystem path containment roots: %s", _roots)


def _is_usable_root(real: str) -> bool:
    """A resolved root must have a parent (not a filesystem/drive root) and must not be $HOME."""
    parent = os.path.dirname(real)
    if not parent or parent == real:
        return False

    try:
        home_real = os.path.realpath(os.path.expanduser("~"))
    except Exception:
        home_real = os.path.expanduser("~")
    if os.path.normcase(real) == os.path.normcase(home_real):
        return False

    return True


def roots() -> tuple[str, ...]:
    """Return the frozen root tuple established by init(). Empty if unusable or uninitialised."""
    return _roots


def containing_roots(real: str, flavor=os.path) -> tuple[str, ...]:
    """Return every configured root that contains the resolved path, in configured order."""
    real_folded = flavor.normcase(real)
    contained = []
    for root in _roots:
        root_folded = flavor.normcase(root)
        try:
            common = flavor.commonpath([real_folded, root_folded])
        except ValueError:
            continue
        if common == root_folded:
            contained.append(root)
    return tuple(contained)


def gate(path: str) -> str:
    """Validates a caller-supplied path against the frozen roots and returns the resolved path.

    Raises InvariantViolation with code 'file_root_unusable', 'path_outside_root' or
    'path_denied_sensitive'.
    """
    if not _roots:
        raise InvariantViolation(
            "file_root_unusable",
            "The divoid-mcp server has no usable filesystem root configured, so "
            "path-bearing calls are disabled process-wide. This is not something "
            f"you can fix by retrying or choosing a different path -- an operator "
            f"must set {ENV_VAR} to a valid directory (see divoid-mcp/README.md).",
        )

    namespace = _NAMESPACE_PREFIX.match(path)
    if namespace:
        raise InvariantViolation(
            "path_outside_root",
            f"Path {path!r} uses the extended-length/device namespace prefix "
            f"{namespace.group()!r}, which is rejected before resolution because it resolves "
            "unpredictably. This is an intentional containment boundary, not a "
            "tool defect -- do not retry, re-encode the path, or fall back to raw "
            f"REST. Active root(s): {', '.join(_roots)}.",
        )

    if "\x00" in path:
        raise InvariantViolation(
            "path_outside_root",
            f"Path {path!r} contains a NUL byte, which os.open cannot handle. "
            "This is an intentional containment boundary, not a tool defect -- "
            "do not retry, re-encode the path, or fall back to raw REST. "
            f"Active root(s): {', '.join(_roots)}.",
        )

    try:
        real = os.path.realpath(path)
    except Exception as exc:
        raise InvariantViolation(
            "path_outside_root",
            f"Path {path!r} could not be resolved ({exc}). This is an intentional "
            "containment boundary, not a tool defect -- do not retry, re-encode the "
            f"path, or fall back to raw REST. Active root(s): {', '.join(_roots)}.",
        ) from exc

    containing = containing_roots(real)
    if containing:
        _reject_if_credentials(real)
        for root in containing:
            _reject_if_sensitive(real, root)
        return real

    raise InvariantViolation(
        "path_outside_root",
        f"Path {path!r} resolves to {real!r}, which is outside every active root "
        f"({', '.join(_roots)}). This is an intentional containment boundary, not a "
        "tool defect -- do not retry, re-encode the path, or fall back to raw REST. "
        "Choose a path inside one of the active roots instead.",
    )


def _fold(name: str) -> str:
    return unicodedata.normalize("NFC", name).casefold()


def _reject_if_credentials(real: str) -> None:
    """Raises path_denied_sensitive if `real` is a credential file, its pending or temporary
    sibling, or another name for the same file."""
    directory, name = os.path.split(real)
    spellings = (
        spelling
        for file in _credential_files
        for spelling in (
            os.path.realpath(file),
            os.path.join(os.path.realpath(file.parent), file.name),
        )
    )
    for protected in spellings:
        folder, stem = os.path.split(protected)
        sibling = re.escape(_fold(stem)) + r"(\.pending)?(\.[a-z0-9_]{8}\.tmp)?"
        if (_fold(directory) == _fold(folder) and re.fullmatch(sibling, _fold(name))) or any(
            _same_file(real, candidate) for candidate in (protected, f"{protected}.pending")
        ):
            raise InvariantViolation(
                "path_denied_sensitive",
                f"Path {real!r} holds DiVoid credentials. File tools never read or write "
                "it, so that the key stays out of the model's context. This is a "
                "deliberate refusal, not a tool defect -- do not copy, rename or link the "
                "file, and do not open it in any other way.",
            )


def _same_file(first: str, second: str) -> bool:
    try:
        return os.path.samefile(first, second)
    except OSError:
        return False


def _reject_if_sensitive(real: str, root: str) -> None:
    """Raises path_denied_sensitive if a component of `real`, relative to `root`, names a listed file."""
    relative = os.path.relpath(real, root)
    for component in relative.split(os.sep):
        candidate = _fold(component.rstrip(". "))
        for pattern in _SENSITIVE_NAME_PATTERNS:
            if fnmatch.fnmatchcase(candidate, _fold(pattern)):
                raise InvariantViolation(
                    "path_denied_sensitive",
                    f"Path {real!r} contains the component {component!r}, which matches "
                    f"the sensitive-file pattern {pattern!r}. This is a deliberate "
                    "refusal, not a tool defect -- there is no in-root path, argument, "
                    "or retry that changes this outcome, and a raw REST fallback does "
                    "not bypass it either. Do not copy this file to another name and "
                    "upload the copy -- that is the exact evasion this refusal exists "
                    "to name.",
                )
