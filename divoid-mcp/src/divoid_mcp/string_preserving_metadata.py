"""Native argument metadata that keeps nullable text inputs verbatim."""

from __future__ import annotations

from typing import Any

from mcp.server.fastmcp.utilities.func_metadata import FuncMetadata


class StringPreservingMetadata(FuncMetadata):
    """Preserves declared nullable strings while retaining native parsing for other fields."""

    def pre_parse_json(self, data: dict[str, Any]) -> dict[str, Any]:
        parsed = super().pre_parse_json(data)
        for name, field in self.arg_model.model_fields.items():
            if name in data and field.annotation == str | None:
                parsed[name] = data[name]
        return parsed
