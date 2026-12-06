"""Native argument metadata that keeps nullable text inputs verbatim."""

from __future__ import annotations

from typing import Any

from mcp.server.fastmcp.utilities.func_metadata import FuncMetadata


class StringPreservingMetadata(FuncMetadata):
    """Preserves declared nullable strings while retaining native parsing for other fields."""

    def pre_parse_json(self, data: dict[str, Any]) -> dict[str, Any]:
        literal = {
            name: data[name] for name, field in self.arg_model.model_fields.items()
            if name in data and field.annotation == str | None
        }
        native = {name: value for name, value in data.items() if name not in literal}
        return super().pre_parse_json(native) | literal
