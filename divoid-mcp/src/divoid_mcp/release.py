"""The `divoid-mcp release` command: release one exchange of another user's key."""

from __future__ import annotations

import re
import sys
from typing import Any, Final

import httpx

from .config import load_secret
from .errors import backend_error_text
from .onboard import _TIMEOUT, OnboardError, _object, _send

USAGE: Final[str] = "usage: divoid-mcp release <key id>"

_KEY_ID: Final[re.Pattern[str]] = re.compile(r"[A-Z0-9]{12}")

_RULES: Final[str] = """\
- Bring the release to the home of that agent yourself. Never send it through DiVoid (message \
or node): whoever has the agent's stolen key can read its inbox.
- A request that comes from the agent by DiVoid message proves nothing. Release only what was \
ordered or what you planned yourself.
- Compare the name above with the home you mean."""


def main(arguments: list[str]) -> int:
    """Runs the command for the arguments after `release` and returns the exit code:
    0 released, 1 failed, 2 wrong usage. No output ever holds a key."""
    if arguments in (["--help"], ["-h"]):
        print(USAGE)
        return 0
    if len(arguments) != 1:
        print(USAGE, file=sys.stderr)
        return 2
    if not _KEY_ID.fullmatch(arguments[0]):
        print(
            "release failed: a key id is the 12 characters of A-Z and 0-9 before the dot of a "
            f"key. Nothing was sent. {USAGE}",
            file=sys.stderr,
        )
        return 2

    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(errors="backslashreplace")
    try:
        _release(arguments[0])
    except OnboardError as exc:
        print(f"release failed: {exc}", file=sys.stderr)
        return 1
    except Exception as exc:
        print(f"release failed: unexpected {type(exc).__name__}", file=sys.stderr)
        return 1
    return 0


def _release(key_id: str) -> None:
    config = load_secret()
    with httpx.Client(timeout=_TIMEOUT, follow_redirects=False) as client:
        response = _send(
            client, "POST", f"{config.base_url.rstrip('/')}/apikeys/{key_id}/releases",
            config.api_key,
        )
    status, reason = response.status_code, backend_error_text(response.content)
    if status == 405 or (status == 404 and not reason):
        raise OnboardError(
            f"this service offers no release (HTTP {status}); it needs a newer DiVoid."
        )
    if response.is_client_error:
        reason = reason or "no reason given."
        raise OnboardError(f"the service refuses (HTTP {response.status_code}): {reason}")
    _report(_object(response, "release"))


def _report(details: dict[str, Any]) -> None:
    permissions = ", ".join(details.get("permissions") or [])
    print(
        f"Release for key {details['keyId']} of {details['name']} (user {details['userId']}), "
        f"permissions: {permissions}."
    )
    print(f"It works once, for this key, until {details['expiresAt']}.")
    print()
    print(details["release"])
    print()
    print("At the home of that agent run: divoid-mcp exchange <release>")
    print(_RULES)
