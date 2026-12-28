"""The `divoid-mcp onboard` command: design DiVoid #45729, section 7."""

from __future__ import annotations

import os
import secrets
import shlex
import stat
import string
import subprocess
import sys
import tempfile
from pathlib import Path
from typing import Any, Final
from urllib.parse import urlsplit

import httpx

from .config import (
    DEFAULT_HOME_NODE_TYPE,
    ENV_API_KEY,
    ENV_CREDENTIALS,
    ENV_HOME_NODE_TYPE,
    ENV_URL,
    format_credentials,
    parse_credentials,
)
from .paths import credentials_path

USAGE: Final[str] = "usage: divoid-mcp onboard <address> <token> [--replace]"

_KEY_ALPHABET: Final[str] = string.ascii_uppercase + string.digits
_TIMEOUT: Final[httpx.Timeout] = httpx.Timeout(30.0, connect=10.0)
_DEAD_TOKEN: Final[str] = (
    "This token does not work any more. If you did not use it yourself, tell your admin now."
)


class OnboardError(Exception):
    """A refusal or failure whose message is safe to show: it never holds a key or token."""


def main(arguments: list[str]) -> int:
    """Runs the command for the arguments after `onboard` and returns the exit code:
    0 ready, 1 failed, 2 wrong usage. No output ever holds the key or the token."""
    if arguments in (["--help"], ["-h"]):
        print(USAGE)
        return 0
    replace = "--replace" in arguments
    positional = [a for a in arguments if a != "--replace"]
    if len(positional) != 2 or any(a.startswith("-") for a in positional):
        print(USAGE, file=sys.stderr)
        return 2

    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(errors="backslashreplace")
    try:
        _onboard(_api_address(positional[0]), positional[1], replace)
    except OnboardError as exc:
        print(f"onboard failed: {exc}", file=sys.stderr)
        return 1
    except OSError as exc:
        print(
            f"onboard failed: {type(exc).__name__}: {exc.strerror} ({exc.filename}). "
            "Correct this and run the same command again.",
            file=sys.stderr,
        )
        return 1
    except Exception as exc:
        print(f"onboard failed: unexpected {type(exc).__name__}", file=sys.stderr)
        return 1
    return 0


def _api_address(address: str) -> str:
    """Returns the API base URL for an API address or an onboarding page address."""
    cleaned = address.strip().rstrip("/").removesuffix("/onboarding")
    parts = urlsplit(cleaned)
    if parts.scheme not in ("http", "https") or not parts.netloc or any(
        c.isspace() for c in cleaned
    ):
        raise OnboardError(
            "the address must be an http or https URL ending in /api, for example "
            f"https://your-instance/api. {USAGE}"
        )
    return cleaned


def _onboard(address: str, token: str, replace: bool) -> None:
    target = credentials_path(os.environ)
    pending = target.with_name(target.name + ".pending")

    with httpx.Client(timeout=_TIMEOUT, follow_redirects=False) as client:
        _require_service(client, address)
        saved = _saved_key(pending, address)
        if target.exists() and not replace and (saved is None or _read(target) != (address, saved)):
            raise _occupied(target, pending, saved)

        key = saved or _new_key()
        me = _login(client, address, key) if saved else None
        token_used = me is None
        if me is None:
            if not saved:
                _write(pending, format_credentials(address, key), overwrite=False)
            _redeem(client, address, token, key, pending, fresh=not saved)
        _write(target, format_credentials(address, key))

        me = me or _login(client, address, key)
        if me is None:
            raise OnboardError(
                "the service accepted the token but not the new key. Run the same command again."
            )
        home_node = _ensure_home_node(client, address, key, me)

    if _report(me, home_node, target, token_used):
        pending.unlink(missing_ok=True)


def _saved_key(pending: Path, address: str) -> str | None:
    """Returns the key an earlier run saved for this address, or None if there is no pending
    file. Refuses a pending file that somebody else may have written, or that holds anything
    else and must not be overwritten."""
    content = _private_content(pending)
    if content is None:
        return None
    saved = _credentials(content)
    if saved is None:
        raise OnboardError(
            f"{pending} exists but holds no usable key. Nothing was changed. Remove it if no "
            "earlier run still waits to be finished, then run the command again."
        )
    if saved[0] != address:
        raise OnboardError(
            f"{pending} holds a key saved for {saved[0]}, which may already work. It was not "
            "changed or sent. Run the command with that address. Only if that address was "
            "wrong or is gone, ask your admin for a new token and remove the file first."
        )
    return saved[1]


def _private_content(path: Path) -> bytes | None:
    """Returns the bytes of a regular file that only this user can read and write, or None if
    there is nothing at `path`. Refuses a link and every other file. Owner and mode are
    checked on POSIX only."""
    refusal = OnboardError(
        f"{path} is not a file of your own that only you can read and write. Somebody else may "
        "have put it there, so it was not read or changed and nothing was sent. Do not delete it "
        "yet: after an unanswered run it can hold the only working key. Find out who made it. If "
        "a run of yours did, run the command again as the user who owns the file, after chmod "
        "600. Remove it only if no run of yours made it, or your key works without it."
    )
    try:
        if not stat.S_ISREG(path.lstat().st_mode):
            raise refusal
        descriptor = os.open(path, os.O_RDONLY | getattr(os, "O_NOFOLLOW", 0))
    except FileNotFoundError:
        return None
    with os.fdopen(descriptor, "rb") as handle:
        status = os.fstat(handle.fileno())
        if os.name == "posix" and (status.st_uid != os.geteuid() or status.st_mode & 0o077):
            raise refusal
        return handle.read()


def _occupied(target: Path, pending: Path, saved: str | None) -> OnboardError:
    advice = (
        f"An unfinished run saved a key in {pending}: to finish it, run its command again "
        "with --replace."
        if saved else
        "If an earlier run of this command reported Ready, nothing is left to do. For a "
        f"second agent on this machine, set {ENV_CREDENTIALS} to another file. To replace "
        "the credentials with the identity of this token, add --replace."
    )
    return OnboardError(
        f"{target} already holds credentials. This run did not use the token. {advice}"
    )


def _read(path: Path) -> tuple[str, str] | None:
    """Returns (address, key) from a credentials file, or None if it is missing or unusable."""
    try:
        return _credentials(path.read_bytes())
    except FileNotFoundError:
        return None


def _credentials(content: bytes) -> tuple[str, str] | None:
    """Returns (address, key) from the bytes of a credentials file, or None if unusable."""
    try:
        url, key = parse_credentials(content.decode("utf-8"))
    except UnicodeDecodeError:
        return None
    if not url or not key or not key.isascii() or not key.isprintable():
        return None
    return url, key


def _write(path: Path, content: str, *, overwrite: bool = True) -> None:
    """Puts a durable file that only this user can read at `path`, atomically. With
    `overwrite=False` an existing file is kept and refused, where the file system can."""
    path.parent.mkdir(mode=0o700, parents=True, exist_ok=True)
    descriptor, temporary = tempfile.mkstemp(prefix=f"{path.name}.", suffix=".tmp", dir=path.parent)
    try:
        with os.fdopen(descriptor, "w", encoding="utf-8", newline="\n") as handle:
            handle.write(content)
            handle.flush()
            os.fsync(handle.fileno())
        if overwrite:
            os.replace(temporary, path)
        else:
            _create(temporary, path)
    finally:
        Path(temporary).unlink(missing_ok=True)
    if os.name == "posix":
        directory = os.open(path.parent, os.O_RDONLY)
        try:
            os.fsync(directory)
        finally:
            os.close(directory)


def _create(source: str, path: Path) -> None:
    """Moves `source` to `path`, refusing an existing `path` where hard links are supported."""
    try:
        os.link(source, path)
    except FileExistsError:
        raise OnboardError(
            f"{path} appeared during this run: another run is using it. Nothing was sent."
        ) from None
    except OSError:
        os.replace(source, path)


def _new_key() -> str:
    def part(length: int) -> str:
        return "".join(secrets.choice(_KEY_ALPHABET) for _ in range(length))

    return f"{part(12)}.{part(24)}"


def _send(
    client: httpx.Client, method: str, url: str, key: str | None = None, **request: Any
) -> httpx.Response:
    headers = {"Authorization": f"Bearer {key}"} if key else {}
    try:
        return client.request(method, url, headers=headers, **request)
    except httpx.HTTPError as exc:
        raise OnboardError(
            f"no answer from {url} ({type(exc).__name__}). If the address is right, run the "
            "same command again."
        ) from None


def _object(response: httpx.Response, field: str) -> dict[str, Any]:
    """Returns the JSON object of a successful response that carries `field`."""
    if response.is_success:
        try:
            value = response.json()
        except ValueError:
            value = None
        if isinstance(value, dict) and field in value:
            return value
    raise OnboardError(
        f"{response.request.method} {response.request.url} answered HTTP "
        f"{response.status_code} without what DiVoid sends (redirects are not followed). "
        "Run the same command again."
    )


def _require_service(client: httpx.Client, address: str) -> None:
    """Refuses an address at which no DiVoid API answers, before anything is saved or sent."""
    response = _send(client, "GET", f"{address}/health")
    if not response.is_success or "html" in response.headers.get("content-type", ""):
        raise OnboardError(
            f"no DiVoid API answers at {address} (HTTP {response.status_code}). The address "
            "ends in /api. This run sent no key and no token."
        )


def _login(client: httpx.Client, address: str, key: str) -> dict[str, Any] | None:
    """Returns the key's own user, or None if the service does not accept the key."""
    response = _send(client, "GET", f"{address}/users/me", key)
    if response.status_code == 401:
        return None
    return _object(response, "id")


def _redeem(
    client: httpx.Client, address: str, token: str, key: str, pending: Path, *, fresh: bool
) -> None:
    """Sends token and key. A `fresh` key, one that no earlier run can have activated, is
    discarded if the service rejects it; any other stays in `pending`."""
    response = _send(
        client, "POST", f"{address}/apikeys/enrollments/redemptions",
        json={"token": token, "key": key},
    )
    if response.status_code == 401:
        raise OnboardError(_DEAD_TOKEN)
    if response.status_code == 400 and not fresh:
        raise OnboardError(
            f"the service rejected the key saved in {pending} (HTTP 400) and did not use up "
            "the token. The key is kept. Ask your admin whether it was switched off; to go "
            "on with a new key, remove the file and run the command again."
        )
    if response.status_code == 400:
        pending.unlink(missing_ok=True)
        raise OnboardError(
            "the service rejected the request (HTTP 400) and did not use up the token. Run "
            "the same command again; it makes a new key."
        )
    _object(response, "userId")


def _ensure_home_node(
    client: httpx.Client, address: str, key: str, me: dict[str, Any]
) -> int | None:
    """Returns the user's home node id, creating or reusing an own node of the user's name
    and setting it if there is none. None if the key may not write."""
    if me.get("homeNodeId"):
        return me["homeNodeId"]
    if "write" not in (me.get("permissions") or []):
        return None

    node_type = os.environ.get(ENV_HOME_NODE_TYPE, "").strip() or DEFAULT_HOME_NODE_TYPE
    name = me["name"]
    found = _object(
        _send(
            client, "GET", f"{address}/nodes", key,
            params={"type": [node_type] * 2, "name": [name] * 2,
                    "fields": ["id", "name", "ownerId"], "count": 500},
        ),
        "result",
    )["result"]
    own = [n["id"] for n in found if n.get("name") == name and n.get("ownerId") == me["id"]]
    node_id = own[0] if own else _object(
        _send(client, "POST", f"{address}/nodes", key, json={"type": node_type, "name": name}),
        "id",
    )["id"]
    _object(
        _send(
            client, "PATCH", f"{address}/users/me", key,
            json=[{"op": "replace", "path": "/homeNodeId", "value": node_id}],
        ),
        "id",
    )
    return node_id


def _command_line() -> list[str]:
    script = Path(sys.argv[0])
    if script.name.startswith("divoid-mcp"):
        return [str(script.absolute())]
    return [sys.executable, "-m", "divoid_mcp"]


def _quote(arguments: list[str]) -> str:
    return subprocess.list2cmdline(arguments) if os.name == "nt" else shlex.join(arguments)


def _memory_line(target: Path) -> str:
    """The line a later session reads: it has to work without the MCP tools and keep the key
    out of that session. For the default file it is the text of the getting-started guide."""
    own = target == Path.home() / ".divoid-mcp" / "credentials"
    fallback = ""
    if os.name != "nt":
        dv = "~/.divoid-mcp/dv"
        if not own:
            dv = f"{ENV_CREDENTIALS}={_quote([str(target)])} {dv}"
        fallback = (
            ' Without them, read the node "DiVoid guide: MCP tools": '
            f'{dv} nodes -G --data-urlencode "name=DiVoid guide: MCP tools" gives its id, '
            f"{dv} nodes/<id>/content its text."
        )
    shown = "~/.divoid-mcp/credentials" if own else target
    return (
        f"DiVoid is your memory. Use the divoid_* tools. Keep a started task in-progress until it is done."
        f"{fallback} Never open, print or copy {shown}: it holds your key."
    )


def _report(me: dict[str, Any], home_node: int | None, target: Path, token_used: bool) -> bool:
    """Prints the result. Returns False if the console cannot show the paths, which are then
    left out, so the run has to be repeated to see them."""
    command = _command_line()
    setting = f"{ENV_CREDENTIALS}={target}"
    registration = _quote(
        ["claude", "mcp", "add", "--transport", "stdio", "--scope", "user", "divoid",
         "-e", setting, "--", *command]
    )
    permissions = ", ".join(me.get("permissions") or [])
    home = home_node if home_node else "none, this key may not write"
    print(f"Ready. You are {me['name']} (user {me['id']}), permissions: {permissions}.")
    if not token_used:
        print("The token was not needed: the key saved by an earlier run already works.")
    print(f"Home node: {home}")
    encoding = sys.stdout.encoding or "utf-8"
    try:
        registration.encode(encoding)
    except UnicodeEncodeError:
        print(
            f"This console ({encoding}) cannot show the path of the credentials file or the "
            "registration line. Set PYTHONIOENCODING=utf-8 and run the same command again.",
            flush=True,
        )
        return False
    print(f"Credentials file: {target} (never open or print it)")
    print()
    print("Now do these three things.")
    print('1. Register the MCP server "divoid" in the configuration of your harness (stdio):')
    print(f"     command: {_quote(command)}")
    print(f"     environment: {setting}")
    print(f"   In Claude Code: {registration}")
    print(
        f"   Remove an existing divoid entry first. Do not set {ENV_URL} or {ENV_API_KEY} in "
        "it: they win over the file."
    )
    print("2. Write this into the instruction file your harness reads at every session start:")
    print(f"     {_memory_line(target)}")
    print(
        "3. The divoid_* tools appear only in a new session. Do not wait for them: go on now "
        'over HTTP, as step 5 of "DiVoid guide: Getting started" shows, and look into your '
        "inbox.",
        flush=True,
    )
    return True
