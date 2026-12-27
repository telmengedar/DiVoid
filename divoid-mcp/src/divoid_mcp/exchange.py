"""The `divoid-mcp exchange` command: design DiVoid #46013, section 4.3."""

from __future__ import annotations

import os
import sys
from collections.abc import Iterator
from contextlib import contextmanager
from pathlib import Path
from typing import Any, Final

import httpx

from .config import format_credentials, parse_credentials
from .onboard import (
    _TIMEOUT,
    OnboardError,
    _login,
    _new_key,
    _object,
    _read,
    _saved_key,
    _send,
    _write,
)
from .paths import ENV_CREDENTIALS, credentials_path

if os.name == "nt":
    import msvcrt
else:
    import fcntl

USAGE: Final[str] = "usage: divoid-mcp exchange"

_REFUSALS: Final[dict[int, str]] = {
    400: "the service rejected the new key (HTTP 400).",
    403: (
        "the service refuses to exchange this key (HTTP 403); a key with admin permission "
        "cannot be exchanged."
    ),
    405: "this service offers no key exchange (HTTP 405); it needs a newer DiVoid.",
}


def main(arguments: list[str]) -> int:
    """Runs the command for the arguments after `exchange` and returns the exit code:
    0 exchanged, 1 failed, 2 wrong usage. No output ever holds a key."""
    if arguments in (["--help"], ["-h"]):
        print(USAGE)
        return 0
    if arguments:
        print(USAGE, file=sys.stderr)
        return 2

    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(errors="backslashreplace")
    try:
        _exchange()
    except OnboardError as exc:
        print(f"exchange failed: {exc}", file=sys.stderr)
        return 1
    except OSError as exc:
        print(
            f"exchange failed: {type(exc).__name__}: {exc.strerror} ({exc.filename}). "
            "Correct this and run the same command again.",
            file=sys.stderr,
        )
        return 1
    except Exception as exc:
        print(f"exchange failed: unexpected {type(exc).__name__}", file=sys.stderr)
        return 1
    return 0


def _exchange() -> None:
    target = credentials_path(os.environ).resolve()
    if not target.is_file():
        raise _unusable(target)
    with _single_run(target):
        _exchange_file(target)


def _unusable(target: Path) -> OnboardError:
    return OnboardError(
        f"{target} holds no usable address and key. Set {ENV_CREDENTIALS} to the "
        "credentials file. Nothing was changed."
    )


@contextmanager
def _single_run(target: Path) -> Iterator[None]:
    """Holds the lock of the credentials file, so that one run at a time works on it. The
    lock file is never removed."""
    descriptor = os.open(
        target.with_name(target.name + ".lock"),
        os.O_RDWR | os.O_CREAT | getattr(os, "O_NOFOLLOW", 0),
        0o600,
    )
    try:
        try:
            if os.name == "nt":
                msvcrt.locking(descriptor, msvcrt.LK_NBLCK, 1)
            else:
                fcntl.flock(descriptor, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except OSError:
            raise OnboardError(
                f"another exchange of {target} is running. Nothing was done; wait for it to "
                "end and run the command again."
            ) from None
        yield
    finally:
        os.close(descriptor)


def _exchange_file(target: Path) -> None:
    current = _read(target)
    if current is None:
        raise _unusable(target)
    url, old = current
    address = url.rstrip("/")
    pending = target.with_name(target.name + ".pending")
    saved = _saved_key(pending, address)
    if saved == old:
        pending.unlink()
        saved = None

    with httpx.Client(timeout=_TIMEOUT, follow_redirects=False) as client:
        key = saved or _new_key()
        me = _login(client, address, key) if saved else None
        if me is None:
            if not saved:
                _write(pending, format_credentials(address, key), overwrite=False)
            _swap(client, address, old, key, pending, fresh=not saved)
            me = _login(client, address, key)
        if me is None:
            raise OnboardError(
                f"neither the new nor the old key works: somebody else exchanged this key or it "
                f"was switched off. {target} was not changed. Ask your admin for a new token and "
                "run `divoid-mcp onboard <address> <token> --replace`."
            )
        if _login(client, address, old) is not None:
            raise OnboardError(
                f"the new key works, but the old one still does too. {target} was not changed "
                f"and {pending} keeps the new key. Tell your admin."
            )

    content = _with_key(target, old, key)
    if parse_credentials(content)[1] != key:
        raise OnboardError(
            f"the new key works, but the key line of {target} changed during this run. The file "
            f"was not changed and {pending} keeps the new key. Tell your admin."
        )
    _write(target, content)
    pending.unlink(missing_ok=True)
    _report(me, target)


def _swap(
    client: httpx.Client, address: str, old: str, key: str, pending: Path, *, fresh: bool
) -> None:
    """Asks the service to put `key` in the place of `old`. A 401 is left to the login checks.
    A `fresh` key, one that no earlier run can have activated, is discarded if refused."""
    response = _send(client, "POST", f"{address}/apikeys/exchanges", old, json={"key": key})
    if response.status_code == 401:
        return
    refusal = _REFUSALS.get(response.status_code)
    if refusal is None:
        _object(response, "userId")
        return
    if fresh:
        pending.unlink(missing_ok=True)
        advice = ""
    else:
        advice = f" The key in {pending} is kept; remove that file to go on with a new one."
    raise OnboardError(f"{refusal} The old key stays valid.{advice}")


def _with_key(target: Path, old: str, key: str) -> str:
    """Returns the text of the credentials file with only the key on its key line replaced."""
    lines = target.read_bytes().decode("utf-8").splitlines(keepends=True)
    return "".join(
        line.replace(old, key) if line.strip().startswith("ApiKey=") else line for line in lines
    )


def _report(me: dict[str, Any], target: Path) -> None:
    permissions = ", ".join(me.get("permissions") or [])
    print(f"Exchanged. You are {me['name']} (user {me['id']}), permissions: {permissions}.")
    print("New key: HTTP 200. Old key: HTTP 401.")
    print(f"Credentials file: {target} (never open or print it)")
    print("Restart every session that reads this file: it still holds the old key.")
