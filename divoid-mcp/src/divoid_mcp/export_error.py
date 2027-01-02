"""The refusal or failure of `divoid-mcp export`."""

from __future__ import annotations


class ExportError(Exception):
    """A failure whose message holds only ids, numbers and what the caller typed."""
