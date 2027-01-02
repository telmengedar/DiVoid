"""
divoid_edit_content -- partial content editor over PATCH /api/nodes/{id}/content.

Sends an ordered list of ergonomic edits as a single atomic PATCH to the backend
endpoint introduced in DiVoid PR #159 (design: #6284). The backend applies all edits
against the content as it was read (original-frame addressing) and either commits the
full batch or rejects it entirely (all-or-nothing).

Wire format: PATCH /api/nodes/{id}/content, body = JSON array of
  {"unit": "line"|"char", "start": int, "length": int, "value": string, "expected": string?}
The backend is 0-based and half-open [start, start+length). Each edit here translates
from human-readable 1-based inclusive ranges to that wire shape internally.

Supported ergonomic verbs:
  replace_lines       -- replace a range of lines (1-based inclusive) with whole lines
  replace_chars       -- replace a range of Unicode code points (1-based inclusive)
  insert_before_line  -- insert one or more whole lines immediately before a line (1-based)
  delete_lines        -- delete a range of lines (1-based inclusive)
  append              -- append text after the last character (triggers one GET pre-read)

replace_lines and insert_before_line are line-oriented: a non-empty value is terminated
with its own newline when it does not already end in one, so it never merges with the
line that follows. An empty value is left empty (replace_lines with an empty value
deletes the addressed lines instead of blanking them). The added terminator is \\r\\n
when value's own internal lines are all CRLF, otherwise \\n; a single-line value on a
CRLF document therefore still ends up with mixed line endings, the same class of
trade-off as replacing the terminal line of a document with no trailing newline.

The "append" verb requires knowing the current length of the content in code points.
If any append op is present, the tool fetches the node content once before the PATCH
to compute that count. If no append is present, no GET is issued — pure arithmetic.

Dependency: PATCH /api/nodes/{id}/content is live only after PR #159 merges + deploys.
Unit tests mock the HTTP layer; the live smoke test tolerates a 404/405 gracefully.

Architecture reference: DiVoid task #6285, design #6284.
API wire contract: ContentEdit.cs on branch feat/partial-content-editing.
"""

from __future__ import annotations

import logging
from typing import Any

import mcp.server.fastmcp as fastmcp

from .. import http_client
from ..config import DivoidConfig
from ..errors import (
    READ_BACK,
    InvariantViolation,
    backend_error_text,
    make_error_content,
    map_http_error,
    map_unreachable,
    map_unreadable,
)

logger = logging.getLogger(__name__)


def _no_content_explanation(status: int, body: bytes, node_id: int) -> str | None:
    """The 404 explanation for a node that exists but has no body, else None."""
    if status == 404 and "has no content" in backend_error_text(body):
        return (
            f"Node #{node_id} exists but has no content, and divoid_edit_content only edits "
            "an existing body. Use divoid_set_content to write the first body."
        )
    return None


_TOOL_DESCRIPTION = """\
Apply one or more partial edits to a DiVoid node's text content in a single atomic \
request. Edits use 1-based inclusive line/char ranges (human-readable), translated \
to the backend's 0-based half-open format internally. All edits are addressed against \
the content as it was at call time and applied atomically — if any edit fails, none \
are applied. Each edit dict accepts only the keys listed for its op below; unknown \
keys raise an error.

State the text you address. Every verb except append takes an optional "expected": the \
text you believe stands at the addressed lines or characters. Give it whenever you replace or \
delete existing text. If the stored text differs, nothing of the whole batch is written. Copy \
it from divoid_get_content with with_line_numbers=True, without the line number and the tab; \
for lines, line endings do not matter, for characters it must be exact. For \
insert_before_line it is the line now at that number (empty at the end of the content). On a \
refusal read the node again and decide anew; do not just repeat the call with other text.

Supported verbs (each edit dict must have an "op" key):

  replace_lines     Replace lines start_line through end_line (1-based inclusive) with \
value, treated as whole lines: a non-empty value is terminated with \\n if it lacks one, \
or \\r\\n if value's own line breaks are all \\r\\n (supply \\r\\n inside value to keep a \
CRLF document consistent). Example: {"op": "replace_lines", "start_line": 3, "end_line": 4, \
"value": "new", "expected": "old line 3\\nold line 4"}

  replace_chars     Replace Unicode code points start through end (1-based inclusive) \
with value. Example: {"op": "replace_chars", "start": 10, "end": 12, "value": "new", \
"expected": "old"}

  insert_before_line  Insert value immediately before line N (1-based), treated as a \
whole line: a non-empty value is terminated with \\n if it lacks one, or \\r\\n if value's \
own line breaks are all \\r\\n (supply \\r\\n inside value to keep a CRLF document \
consistent). Example: {"op": "insert_before_line", "line": 3, "value": "inserted line"}

  delete_lines      Delete lines start_line through end_line (1-based inclusive). \
Example: {"op": "delete_lines", "start_line": 3, "end_line": 3, "expected": "old line 3"}

  append            Append value after the last character of the content. Fetches the \
node content once to determine current length; all appends in a batch share that one \
pre-read. Example: {"op": "append", "value": "\\n## New Section\\n"}

Returns the updated NodeDetails on success. 400 from the server means bad addressing \
(overlap, out-of-bounds, non-text content, empty batch, or stored text differing from \
"expected"); 404 means missing node, \
no write access to it (with "expected": no read or no write access), or a node with no content to edit (use divoid_set_content to \
write the first body).\
"""

_ALLOWED_KEYS: dict[str, frozenset[str]] = {
    "replace_lines": frozenset(["op", "start_line", "end_line", "value", "expected"]),
    "replace_chars": frozenset(["op", "start", "end", "value", "expected"]),
    "insert_before_line": frozenset(["op", "line", "value", "expected"]),
    "delete_lines": frozenset(["op", "start_line", "end_line", "expected"]),
    "append": frozenset(["op", "value"]),
}

# All verbs accepted by _check_invariants and _execute.
_KNOWN_OPS = frozenset(_ALLOWED_KEYS)

_VALUE_REQUIRED_OPS = frozenset(["replace_lines", "replace_chars", "insert_before_line", "append"])


def _check_invariants(edits: list[dict[str, Any]]) -> None:
    """
    Guard structural invariants before any HTTP call.

    Raises InvariantViolation with a stable code on the first violation found.
    Only structural constraints are checked here (positivity, ordering, known op,
    known keys, presence/type of "value", type of a given "expected"). Content values
    themselves are never inspected — the backend is the authority on those.
    """
    if not edits:
        raise InvariantViolation(
            "empty_edits",
            "edits must contain at least one edit. An empty batch is always rejected by the backend.",
        )

    for i, edit in enumerate(edits):
        op = edit.get("op")
        if op not in _KNOWN_OPS:
            raise InvariantViolation(
                "unknown_op",
                f"edits[{i}].op={op!r} is not a recognized verb. "
                f"Valid ops: {', '.join(sorted(_KNOWN_OPS))}.",
            )

        allowed = _ALLOWED_KEYS[op]
        unknown = set(edit.keys()) - allowed
        if unknown:
            raise InvariantViolation(
                "unknown_field",
                f"edits[{i}] ({op}) has unrecognized key(s): {', '.join(sorted(unknown))}. "
                f"Accepted keys for {op}: {', '.join(sorted(allowed))}.",
            )

        if op == "replace_lines":
            sl = edit.get("start_line")
            el = edit.get("end_line")
            if sl is None or el is None:
                raise InvariantViolation(
                    "missing_field",
                    f"edits[{i}] (replace_lines) requires both start_line and end_line.",
                )
            if sl < 1 or el < 1:
                raise InvariantViolation(
                    "non_positive_index",
                    f"edits[{i}] (replace_lines): start_line and end_line must be >= 1, "
                    f"got start_line={sl}, end_line={el}.",
                )
            if el < sl:
                raise InvariantViolation(
                    "end_before_start",
                    f"edits[{i}] (replace_lines): end_line={el} must be >= start_line={sl}.",
                )

        elif op == "replace_chars":
            s = edit.get("start")
            e = edit.get("end")
            if s is None or e is None:
                raise InvariantViolation(
                    "missing_field",
                    f"edits[{i}] (replace_chars) requires both start and end.",
                )
            if s < 1 or e < 1:
                raise InvariantViolation(
                    "non_positive_index",
                    f"edits[{i}] (replace_chars): start and end must be >= 1, "
                    f"got start={s}, end={e}.",
                )
            if e < s:
                raise InvariantViolation(
                    "end_before_start",
                    f"edits[{i}] (replace_chars): end={e} must be >= start={s}.",
                )

        elif op == "insert_before_line":
            line = edit.get("line")
            if line is None:
                raise InvariantViolation(
                    "missing_field",
                    f"edits[{i}] (insert_before_line) requires line.",
                )
            if line < 1:
                raise InvariantViolation(
                    "non_positive_index",
                    f"edits[{i}] (insert_before_line): line must be >= 1, got line={line}.",
                )

        elif op == "delete_lines":
            sl = edit.get("start_line")
            el = edit.get("end_line")
            if sl is None or el is None:
                raise InvariantViolation(
                    "missing_field",
                    f"edits[{i}] (delete_lines) requires both start_line and end_line.",
                )
            if sl < 1 or el < 1:
                raise InvariantViolation(
                    "non_positive_index",
                    f"edits[{i}] (delete_lines): start_line and end_line must be >= 1, "
                    f"got start_line={sl}, end_line={el}.",
                )
            if el < sl:
                raise InvariantViolation(
                    "end_before_start",
                    f"edits[{i}] (delete_lines): end_line={el} must be >= start_line={sl}.",
                )

        if op in _VALUE_REQUIRED_OPS:
            if "value" not in edit:
                raise InvariantViolation(
                    "missing_field",
                    f"edits[{i}] ({op}) requires value.",
                )
            if not isinstance(edit["value"], str):
                raise InvariantViolation(
                    "invalid_field_type",
                    f"edits[{i}] ({op}): value must be a string, got {type(edit['value']).__name__}.",
                )

        if "expected" in edit and not isinstance(edit["expected"], str):
            raise InvariantViolation(
                "invalid_field_type",
                f"edits[{i}] ({op}): expected must be a string, "
                f"got {type(edit['expected']).__name__}.",
            )


def _terminate_line_value(value: str) -> str:
    """Line-oriented wire value: non-empty and not already newline-terminated gets one \\n,
    or \\r\\n when value's own internal line endings are all \\r\\n."""
    if not value or value.endswith("\n"):
        return value
    if "\r\n" in value and "\n" not in value.replace("\r\n", ""):
        return value + "\r\n"
    return value + "\n"


async def _execute(
    id: int,
    edits: list[dict[str, Any]],
    config: "DivoidConfig",
) -> dict[str, Any]:
    """
    Core implementation of divoid_edit_content.

    Extracted from register() so smoke tests can call it directly — if this
    function is deleted or broken, the smoke test will fail rather than pass
    vacuously.

    Callers must run _check_invariants() before calling this function.
    """
    # If any append op is present, fetch the node content once to learn the
    # current code-point count. All appends in the batch use this single count
    # (original-frame: all edits share the content snapshot at call time).
    char_count: int | None = None
    if any(e.get("op") == "append" for e in edits):
        logger.info("divoid_edit_content id=%d: append detected — fetching content for char_count", id)
        try:
            get_result = await http_client.get(f"nodes/{id}/content")
        except http_client.DiVoidUnreachable as exc:
            code, msg = map_unreachable(exc, config.api_key, f"GET content pre-read for append on node #{id}")
            logger.warning("divoid_edit_content id=%d append pre-read unreachable: %s", id, code)
            return {"isError": True, "content": make_error_content(code, msg)}

        if not get_result.ok:
            code, msg = map_http_error(
                get_result.status, get_result.body, config.api_key,
                f"GET content pre-read for append on node #{id}",
                _no_content_explanation(get_result.status, get_result.body, id),
            )
            logger.warning("divoid_edit_content id=%d append pre-read err=%s status=%d", id, code, get_result.status)
            return {"isError": True, "content": make_error_content(code, msg)}

        # Python str len() counts Unicode code points — exactly the unit the backend uses.
        char_count = len(get_result.body.decode("utf-8", errors="replace"))
        logger.info("divoid_edit_content id=%d char_count=%d for append", id, char_count)

    # Translate each ergonomic edit to the backend wire shape.
    # Conversion: 1-based inclusive [a, b] → 0-based half-open [a-1, b-a+1).
    backend_edits: list[dict[str, Any]] = []
    for edit in edits:
        op = edit["op"]

        if op == "replace_lines":
            sl, el = edit["start_line"], edit["end_line"]
            backend_edits.append({
                "unit": "line",
                "start": sl - 1,
                "length": el - sl + 1,
                "value": _terminate_line_value(edit["value"]),
            })

        elif op == "replace_chars":
            s, e = edit["start"], edit["end"]
            backend_edits.append({
                "unit": "char",
                "start": s - 1,
                "length": e - s + 1,
                "value": edit["value"],
            })

        elif op == "insert_before_line":
            line = edit["line"]
            backend_edits.append({
                "unit": "line",
                "start": line - 1,
                "length": 0,
                "value": _terminate_line_value(edit["value"]),
            })

        elif op == "delete_lines":
            sl, el = edit["start_line"], edit["end_line"]
            backend_edits.append({
                "unit": "line",
                "start": sl - 1,
                "length": el - sl + 1,
                "value": "",
            })

        elif op == "append":
            # char_count is guaranteed non-None here (invariant: append implies pre-read above).
            backend_edits.append({
                "unit": "char",
                "start": char_count,
                "length": 0,
                "value": edit["value"],
            })

        if "expected" in edit:
            backend_edits[-1]["expected"] = edit["expected"]

    logger.info("divoid_edit_content id=%d sending %d backend edit(s)", id, len(backend_edits))

    try:
        result = await http_client.patch_json(f"nodes/{id}/content", backend_edits)
    except http_client.DiVoidUnreachable as exc:
        code, msg = map_unreachable(exc, config.api_key, f"PATCH content on node #{id}")
        logger.warning("divoid_edit_content id=%d unreachable: %s", id, code)
        return {"isError": True, "content": make_error_content(code, msg)}

    if not result.ok:
        code, msg = map_http_error(
            result.status, result.body, config.api_key,
            f"PATCH content on node #{id}",
            _no_content_explanation(result.status, result.body, id),
            if_unknown=READ_BACK,
        )
        logger.info("divoid_edit_content id=%d err=%s status=%d", id, code, result.status)
        return {"isError": True, "content": make_error_content(code, msg)}

    try:
        node_data = result.json()
    except Exception as exc:
        code, msg = map_unreadable(exc, config.api_key, f"PATCH content node #{id}")
        return {"isError": True, "content": make_error_content(code, msg)}

    logger.info("divoid_edit_content id=%d ok", id)
    return node_data


def register(mcp_server: fastmcp.FastMCP) -> None:
    config: DivoidConfig = mcp_server.config  # type: ignore[attr-defined]

    @mcp_server.tool(description=_TOOL_DESCRIPTION)
    async def divoid_edit_content(
        id: int,
        edits: list[dict[str, Any]],
    ) -> dict[str, Any]:
        """
        Apply partial edits to a DiVoid node's text content in one atomic PATCH.

        Args:
            id: The node id whose content to edit (required, positive integer).
            edits: Ordered list of edit dicts. Each dict must have an "op" key
                   selecting the verb, plus verb-specific fields. All line numbers
                   and character positions are 1-based and inclusive.

                   Every verb except append accepts an optional expected (str): the
                   text the caller believes stands at the addressed range (for
                   insert_before_line, the line now at that number). It is sent
                   unchanged; if the stored text differs, the backend writes nothing.

                   replace_lines: replace a line range with whole lines of new text.
                     Required fields: start_line (int >= 1), end_line (int >= start_line),
                                      value (str, the replacement text).
                     A non-empty value is terminated with \\n if it lacks one, or \\r\\n
                     if value's own line breaks are all \\r\\n (supply \\r\\n inside value
                     to keep a CRLF document consistent); an empty value deletes the range
                     instead of blanking it.
                     Example: {"op": "replace_lines", "start_line": 3, "end_line": 3,
                               "value": "replacement", "expected": "old line"}

                   replace_chars: replace a Unicode code-point range with new text.
                     Required fields: start (int >= 1), end (int >= start), value (str).
                     Example: {"op": "replace_chars", "start": 10, "end": 12,
                               "value": "new", "expected": "old"}

                   insert_before_line: insert a whole line before a given line (no deletion).
                     Required fields: line (int >= 1), value (str).
                     A non-empty value is terminated with \\n if it lacks one, or \\r\\n
                     if value's own line breaks are all \\r\\n (supply \\r\\n inside value
                     to keep a CRLF document consistent).
                     Example: {"op": "insert_before_line", "line": 3,
                               "value": "inserted line"}

                   delete_lines: delete a range of lines entirely.
                     Required fields: start_line (int >= 1), end_line (int >= start_line).
                     Example: {"op": "delete_lines", "start_line": 3, "end_line": 3,
                               "expected": "old line"}

                   append: append text after the very last character of the content.
                     Required fields: value (str).
                     Example: {"op": "append", "value": "\\n## New Section\\n"}
                     Note: triggers one GET pre-read to determine current content length;
                     all appends in a single call share that one pre-read.

                   Structural invariants checked before any HTTP call:
                   - edits must be non-empty
                   - op must be one of the five verbs above
                   - each edit dict may only contain the keys listed for its op
                   - line/char positions must be >= 1
                   - end must be >= start for range verbs
                   - value (str) is required for replace_lines, replace_chars,
                     insert_before_line, append (not delete_lines)
                   - expected, when the key is present, must be a str
        """
        try:
            _check_invariants(edits)
        except InvariantViolation as exc:
            logger.debug("divoid_edit_content invariant violation: %s", exc.code)
            return {"isError": True, "content": make_error_content(exc.code, exc.message)}

        return await _execute(id=id, edits=edits, config=config)
