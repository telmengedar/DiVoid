"""
divoid_patch_node -- primitive JSON-Patch wrapper around PATCH /api/nodes/{id}.

Accepts the patchable properties (name, status, x, y, access, owner_id,
severity, root_node_id, substance) as explicit parameters and composes the
JSON-Patch array internally. The caller does not need to know the patch format.

Supported paths per DiVoid #8:
  /name       -- node name (string)
  /status     -- node status (string)
  /X          -- canvas X position (number)
  /Y          -- canvas Y position (number)
  /access     -- visibility flags: None=0, global Read=1/Write=2, OrgRead=4/OrgWrite=8.
                 Accepts integer bitmasks or names joined with commas or pipes.
                 Unknown integer bits are preserved; Read|Write=3 remains default.
                 Canonicalized to int before composing the patch op.
                 Owner-or-admin gated on the server.
  /ownerId    -- transfer ownership (admin-only on the server; 404 if unauthorized).
  /severity   -- node severity (positive integer); use clear_severity=True to set NULL.
  /refinement -- open-vocabulary maturity string (e.g. 'ready', 'draft'); no validation,
                 no allow-list; use clear_refinement=True to set NULL (unclassified).
  /rootNodeId -- structural group pointer (positive integer); use clear_root_node_id=True
                 to ungroup (set NULL).
  /substance  -- client-written condensed form of the content (string); use
                 clear_substance=True to set NULL.
  /skipEmbedding -- embedding opt-out (bool); True drops the node's embedding at once,
                 False re-embeds it within the call (as slow as a content write).

At least one of the supported fields must be provided — the invariant guard fires
before any HTTP call with code 'no_fields_to_patch'.

Note: divoid_set_status is a lighter-weight convenience for status-only changes
(one parameter instead of this tool's full signature) -- it is not a validation
path. Neither tool checks a status value against the type's lifecycle: both
issue the PATCH with whatever string is given, with no type fetch and no
allow-list (checked set_status.py's _execute end to end -- one unconditional
PATCH and nothing else). This holds only until one of the two gains a
type-fetch/allow-list step ahead of the PATCH call. Per-type status
vocabularies (e.g. type: task #32, type: bug #33) are documented on the
relevant type node in the graph, not enforced by either tool.

Architecture reference: DiVoid #695 §Tool 1 (patch_node primitive).
API reference: DiVoid #8 (PATCH /api/nodes/{id}).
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
    make_error_content,
    map_http_error,
    map_unreachable,
    map_unreadable,
)

logger = logging.getLogger(__name__)

_TOOL_DESCRIPTION = """\
Primitive JSON-Patch update for a DiVoid node. Accepts name, status, severity, \
root_node_id, x, y, access, and owner_id as explicit parameters and composes the \
PATCH /api/nodes/{id} call internally. At least one field must be provided \
(invariant guard: no_fields_to_patch). Returns the updated node on success. \
status accepts any string with no validation and no lifecycle check -- \
divoid_set_status is a lighter-weight alternative for status-only changes \
(same free-form PATCH under the hood, not a validation path); neither tool \
checks a status value against the type's lifecycle. access accepts integer bitmasks \
(unknown bits preserved) or names None=0, global Read=1/Write=2, \
OrgRead=4/OrgWrite=8 joined with commas or pipes, canonicalized to int. owner_id \
transfer is admin-only on the server (returns 404 if unauthorized — the MCP does \
not gate it). severity accepts a positive integer; to clear severity, pass \
clear_severity=True — the tool composes a replace /severity null op internally. \
refinement accepts an open-vocabulary string answering "how settled is what this \
node's content says?" (independent of status) — passed through verbatim with no \
validation, no allow-list, and no default (e.g. 'ready', 'needs-input', 'draft' are \
illustrative, not an enforced list); to clear it, pass clear_refinement=True — the \
tool composes a replace /refinement null op internally. \
root_node_id assigns a structural group pointer (set/reassign group); to ungroup \
(set to NULL), pass clear_root_node_id=True — the tool composes a replace \
/rootNodeId null op internally. substance is the client-written condensed form of \
the node's content, stored verbatim as an opaque string with no length or shape \
check; to clear it, pass clear_substance=True — the tool composes a replace \
/substance null op internally. skip_embedding is the embedding opt-out: True clears \
the node's embedding at once so it is no longer found by divoid_search (only by \
divoid_list, path and link walks); False opts back in and the server re-embeds the \
node within this call, which on a large node can take as long as a large content \
write. None (the default) leaves the flag untouched.\
"""

_ACCESS_STRING_MAP: dict[str, int] = {
    "None": 0,
    "Read": 1,
    "Write": 2,
    "OrgRead": 4,
    "OrgWrite": 8,
}


def _canonicalize_access(access: int | str) -> int:
    if isinstance(access, int):
        return access
    value = 0
    for token in access.replace("|", ",").split(","):
        mapped = _ACCESS_STRING_MAP.get(token.strip())
        if mapped is None:
            raise InvariantViolation(
                "access_invalid_value",
                f"access string {access!r} is not recognized. "
                f"Valid flag names: {', '.join(_ACCESS_STRING_MAP)}; "
                "combine with commas or pipes, or pass an integer bitmask directly.",
            )
        value |= mapped
    return value


def _check_invariants(
    name: str | None,
    status: str | None,
    x: float | None,
    y: float | None,
    access: int | str | None,
    owner_id: int | None,
    severity: int | None = None,
    clear_severity: bool = False,
    refinement: str | None = None,
    clear_refinement: bool = False,
    root_node_id: int | None = None,
    clear_root_node_id: bool = False,
    substance: str | None = None,
    clear_substance: bool = False,
    skip_embedding: bool | None = None,
) -> None:
    """
    Check runtime invariants before making any HTTP call.

    Raises InvariantViolation with a stable code if any invariant is broken.
    The invariant guard is the sole enforcement layer — FastMCP exposes
    parameters as plain {"type": "string"} / {"type": "number"} without
    cross-parameter constraints; enforcement is entirely here.
    """
    has_severity_op = severity is not None or clear_severity
    has_refinement_op = refinement is not None or clear_refinement
    has_root_node_id_op = root_node_id is not None or clear_root_node_id
    has_substance_op = substance is not None or clear_substance
    if (name is None and status is None and x is None and y is None
            and access is None and owner_id is None and not has_severity_op
            and not has_refinement_op and not has_root_node_id_op and not has_substance_op
            and skip_embedding is None):
        raise InvariantViolation(
            "no_fields_to_patch",
            "At least one of name, status, severity, refinement, root_node_id, substance, "
            "skip_embedding, x, y, access, or owner_id must be provided. "
            "A PATCH with no fields is a no-op.",
        )
    if access is not None:
        _canonicalize_access(access)


async def _execute(
    id: int,
    config: "DivoidConfig",
    name: str | None = None,
    status: str | None = None,
    x: float | None = None,
    y: float | None = None,
    access: int | str | None = None,
    owner_id: int | None = None,
    severity: int | None = None,
    clear_severity: bool = False,
    refinement: str | None = None,
    clear_refinement: bool = False,
    root_node_id: int | None = None,
    clear_root_node_id: bool = False,
    substance: str | None = None,
    clear_substance: bool = False,
    skip_embedding: bool | None = None,
) -> dict[str, Any]:
    """
    Core implementation of divoid_patch_node.

    Extracted from register() so smoke tests can call it directly — if this
    function is deleted or broken, the smoke test will fail rather than pass
    vacuously.

    Callers must run _check_invariants() before calling this function.
    """
    ops: list[dict[str, Any]] = []
    if name is not None:
        ops.append({"op": "replace", "path": "/name", "value": name})
    if status is not None:
        ops.append({"op": "replace", "path": "/status", "value": status})
    if x is not None:
        ops.append({"op": "replace", "path": "/X", "value": x})
    if y is not None:
        ops.append({"op": "replace", "path": "/Y", "value": y})
    if access is not None:
        ops.append({"op": "replace", "path": "/access", "value": _canonicalize_access(access)})
    if owner_id is not None:
        ops.append({"op": "replace", "path": "/ownerId", "value": owner_id})
    if severity is not None:
        ops.append({"op": "replace", "path": "/severity", "value": severity})
    elif clear_severity:
        ops.append({"op": "replace", "path": "/severity", "value": None})
    if refinement is not None:
        ops.append({"op": "replace", "path": "/refinement", "value": refinement})
    elif clear_refinement:
        ops.append({"op": "replace", "path": "/refinement", "value": None})
    if root_node_id is not None:
        ops.append({"op": "replace", "path": "/rootNodeId", "value": root_node_id})
    elif clear_root_node_id:
        ops.append({"op": "replace", "path": "/rootNodeId", "value": None})
    if substance is not None:
        ops.append({"op": "replace", "path": "/substance", "value": substance})
    elif clear_substance:
        ops.append({"op": "replace", "path": "/substance", "value": None})
    if skip_embedding is not None:
        ops.append({"op": "replace", "path": "/skipEmbedding", "value": skip_embedding})

    logger.info(
        "divoid_patch_node id=%d ops=%s",
        id, [op["path"] for op in ops],
    )

    try:
        result = await http_client.patch_json(f"nodes/{id}", ops)
    except http_client.DiVoidUnreachable as exc:
        code, msg = map_unreachable(exc, config.api_key, f"PATCH node #{id}")
        logger.warning("divoid_patch_node id=%d err=%s", id, code)
        return {"isError": True, "content": make_error_content(code, msg)}

    if not result.ok:
        code, msg = map_http_error(
            result.status, result.body, config.api_key, f"PATCH node #{id}", if_unknown=READ_BACK,
        )
        logger.info("divoid_patch_node id=%d err=%s status=%d", id, code, result.status)
        return {"isError": True, "content": make_error_content(code, msg)}

    # The PATCH endpoint returns the updated node.
    try:
        node_data = result.json()
    except Exception as exc:
        code, msg = map_unreadable(exc, config.api_key, f"PATCH node #{id}")
        return {"isError": True, "content": make_error_content(code, msg)}

    logger.info("divoid_patch_node id=%d ok", id)
    return node_data


def register(mcp_server: fastmcp.FastMCP) -> None:
    config: DivoidConfig = mcp_server.config  # type: ignore[attr-defined]

    @mcp_server.tool(description=_TOOL_DESCRIPTION)
    async def divoid_patch_node(
        id: int,
        name: str | None = None,
        status: str | None = None,
        x: float | None = None,
        y: float | None = None,
        access: int | str | None = None,
        owner_id: int | None = None,
        severity: int | None = None,
        clear_severity: bool = False,
        refinement: str | None = None,
        clear_refinement: bool = False,
        root_node_id: int | None = None,
        clear_root_node_id: bool = False,
        substance: str | None = None,
        clear_substance: bool = False,
        skip_embedding: bool | None = None,
    ) -> dict[str, Any]:
        """
        Patch one or more properties of a DiVoid node.

        Args:
            id: The node id to patch (required).
            name: New name for the node. Optional.
            status: New status string. Optional. No lifecycle validation is
                    performed here, and divoid_set_status enforces none either --
                    it is a lighter-weight convenience for status-only changes,
                    not a validation path (its _execute issues one unconditional
                    PATCH: no type fetch, no allow-list). Per-type status
                    vocabularies (e.g. task, bug) are documented on the graph's
                    type nodes, not enforced by either tool. FastMCP exposes
                    status as a plain string with no schema-level constraint;
                    the invariant guard above covers only structural checks
                    (e.g. no_fields_to_patch), not status content.
            x: New canvas X position (world units). Optional.
            y: New canvas Y position (world units). Optional.
            access: Integer bitmask (unknown bits preserved), or names None,
                    Read, Write, OrgRead, OrgWrite joined with commas or pipes.
                    Read/Write are global; OrgRead/OrgWrite require matching organization.
                    Canonicalized to int before composing
                    the patch op. None=0, Read=1, Write=2, Read|Write=3 (default).
                    Owner-or-admin gated on the server.
            owner_id: Transfer ownership to this user id. Admin-only on the server —
                      returns 404 if the caller lacks permission.
            severity: New severity value (positive integer). Optional. To clear
                      severity (set to NULL), pass clear_severity=True instead —
                      that is the canonical clear verb per DiVoid #1609 design §13.
            clear_severity: If True, sets severity to NULL on the server. Mutually
                            implied exclusive with severity — if both are set, the
                            explicit severity value wins.
            refinement: Open-vocabulary string answering "how settled is what this
                        node's content says?" — independent of status, which answers
                        "where is this node in a workflow?". Passed through verbatim
                        with no validation and no allow-list (e.g. 'ready',
                        'needs-input', 'draft', 'proposal' are illustrative, not an
                        enforced list). To clear it (set to NULL, i.e. unclassified),
                        pass clear_refinement=True instead.
            clear_refinement: If True, sets refinement to NULL on the server. Mutually
                              implied exclusive with refinement — if both are set, the
                              explicit refinement value wins.
            root_node_id: Assign this node to a structural group by setting its
                          rootNodeId pointer (set/reassign group). Accepts a positive
                          integer (the id of the root/group node). Soft pointer — no
                          existence validation on the server. To ungroup (set to
                          NULL), pass clear_root_node_id=True instead.
            clear_root_node_id: If True, sets rootNodeId to NULL on the server,
                                removing the node from its current group (ungroup).
                                Mutually implied exclusive with root_node_id — if
                                both are set, the explicit root_node_id value wins.
            substance: The client-written condensed form of the node's content.
                       Stored verbatim — no length check, no shape check and no
                       normalisation; "" is stored as an empty string, not NULL.
                       To clear it (set to NULL), pass clear_substance=True instead.
            clear_substance: If True, sets substance to NULL on the server. Mutually
                             implied exclusive with substance — if both are set, the
                             explicit substance value wins.
            skip_embedding: Embedding opt-out. True clears the node's embedding at
                            once: it is no longer found by divoid_search, only by
                            divoid_list, path and link walks. False opts back in and
                            the server re-embeds the node within this call, so a large
                            node can take as long as a large content write. None (the
                            default) leaves the flag untouched. Requires a backend that
                            supports skipEmbedding.

        At least one of name, status, severity, clear_severity, refinement,
        clear_refinement, root_node_id, clear_root_node_id, substance, clear_substance,
        skip_embedding, x, y, access, or owner_id must be provided (invariant guard:
        no_fields_to_patch).
        """
        try:
            _check_invariants(
                name, status, x, y, access, owner_id, severity, clear_severity,
                refinement, clear_refinement,
                root_node_id, clear_root_node_id, substance, clear_substance,
                skip_embedding,
            )
        except InvariantViolation as exc:
            logger.debug("divoid_patch_node invariant violation: %s", exc.code)
            return {"isError": True, "content": make_error_content(exc.code, exc.message)}

        return await _execute(
            id=id,
            config=config,
            name=name,
            status=status,
            x=x,
            y=y,
            access=access,
            owner_id=owner_id,
            severity=severity,
            clear_severity=clear_severity,
            refinement=refinement,
            clear_refinement=clear_refinement,
            root_node_id=root_node_id,
            clear_root_node_id=clear_root_node_id,
            substance=substance,
            clear_substance=clear_substance,
            skip_embedding=skip_embedding,
        )
