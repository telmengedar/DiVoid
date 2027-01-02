"""The read-only connection of `divoid-mcp export` to DiVoid."""

from __future__ import annotations

import time
from typing import Any, Final

import httpx

from .export_error import ExportError

_TIMEOUT: Final[httpx.Timeout] = httpx.Timeout(60.0, connect=10.0)
_PAUSES: Final[tuple[float, ...]] = (1.0, 2.0, 4.0)


class ExportSource:
    """Sends GET requests to one DiVoid, and no other kind of request."""

    def __init__(self, base_url: str, api_key: str) -> None:
        self._base_url = base_url.rstrip("/")
        self._client = httpx.Client(
            headers={"Authorization": f"Bearer {api_key}"},
            timeout=_TIMEOUT,
            follow_redirects=False,
        )

    def __enter__(self) -> ExportSource:
        return self

    def __exit__(self, *exc_info: object) -> None:
        self._client.close()

    def get(
        self, path: str, params: dict[str, Any] | None = None, *, missing_ok: bool = False
    ) -> httpx.Response | None:
        """Returns the answer of a successful GET, or None for a 404 if `missing_ok`.
        A transport failure or a 5xx is repeated three times; everything else raises."""
        for pause in (*_PAUSES, None):
            try:
                response = self._client.get(f"{self._base_url}/{path}", params=params)
            except httpx.TransportError as exc:
                failure = type(exc).__name__
            else:
                if response.is_success:
                    return response
                if response.status_code == 404 and missing_ok:
                    return None
                failure = f"HTTP {response.status_code}"
                if not response.is_server_error:
                    break
            if pause is not None:
                time.sleep(pause)
        raise ExportError(f"GET {path} failed: {failure}")
