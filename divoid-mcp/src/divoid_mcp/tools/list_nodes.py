"""
divoid_list -- structured listing with path-query traversal and all listing filters.

Wraps GET /api/nodes with the full filtering, paging, sorting, and path-query
surface. This is the structural retrieval tool — use it when you know the
topology (type, status, linkedto, path). Use divoid_search for semantic /
"is there anything about X" lookups.

Invariants enforced at runtime (not expressible in JSON Schema / FastMCP):
  - bounds must have exactly 4 elements if provided.
  - count is clamped silently to [1, 500].

path and linkedto are NOT mutually exclusive: NodeService.ComposeHops composes
them on the backend, ANDing the linkedto filter into the path-resolved terminal
set (NodeService.cs:595-609) — linkedto narrows the terminal hop of a path
query exactly like the other standard filters it composes with. A guard
rejecting the combination used to exist here and was removed (DiVoid #14829)
because it refused a request the backend deliberately supports.

status/nostatus, severity/no_severity, and root_node_id/no_root_node_id are
each NOT mutually exclusive: the backend OR-composes every one of those pairs
("matches the list, or has none set"), the same way it already OR-composes
refinement/norefinement below. A guard rejecting the combination would refuse
a request the backend deliberately supports, so none exists here.

sort is likewise not validated against a fixed key list here. Unknown field
names in either fields or sort are passed through to the API, which returns
HTTP 400 naming the unrecognised value and the fields it does recognise. The
error is surfaced via map_http_error — no client-side guard is needed, and a
hard-coded copy of the mapper's registered keys would only drift out of sync
with it, as the old sort allow-list had.

Timestamp filters (created_from, created_to, updated_from, updated_to) accept
ISO 8601 datetime strings and are forwarded as-is to the backend query params.
The backend semantics are From inclusive, To exclusive.

API reference: DiVoid node #8 (GET /api/nodes + path parameter section).
Architecture: DiVoid node #695.
"""

from __future__ import annotations

import logging
from typing import Any

import mcp.server.fastmcp as fastmcp

from .. import http_client
from ..config import DivoidConfig
from ..errors import InvariantViolation, make_error_content, map_http_error, map_unreachable
from ._link_details import normalize_labelled_link_details, normalize_link_details

logger = logging.getLogger(__name__)

_TOOL_DESCRIPTION = """\
Structural listing of DiVoid nodes. Use this when you know the topology — type, \
status, linkedto, or path — and want to enumerate matching nodes. Use divoid_search \
instead when you have a plain-language question or don't know which node holds an answer.

WHEN TO USE path= vs linkedto=:
  - linkedto=[N]: single-hop — "what is directly connected to node N in either direction".
    Fast, simple, most common for project/group walks.
  - path=...: multi-hop traversal — "start from X, traverse through Y, return Z". Use
    when you need to cross more than one link boundary, e.g. reaching open tasks two
    hops from an org root:
      [type:organization,name:Pooshit]/[type:project,name:DiVoid]/[type:task,status:open]
  - path and linkedto MAY be combined: linkedto narrows the path's terminal hop to
    nodes also directly linked to the given id(s), e.g. a path landing on tasks
    across an org, further restricted to ones touching a specific node.

PATH GRAMMAR (v1, ref DiVoid #8):
  path = segment ("/" segment)*
  segment = "[" predicate ("," predicate)* "]"   -- comma = AND between predicates
  predicate = key ":" valueList
  key = id | type | name | status | severity | refinement
  valueList = value ("|" value)*                  -- pipe = OR within a key
  Examples:
    [type:project,name:DiVoid]               -- project named DiVoid
    [id:3]/[name:Tasks]/[type:task,status:open]  -- open tasks under DiVoid via Tasks group
    [type:project,name:Di%]                  -- projects whose name starts with Di (LIKE)
    [type:task,status:open|new]              -- tasks with status=open OR status=new
    [id:42]/[]                               -- anything linked to node 42

  SEED CONSTRAINT: the first segment must contain at least one predicate. An
  unconstrained [] first segment returns HTTP 400.

FILTER SEMANTICS (when no path=):
  - Multiple values within id/type/name/status are OR-within-key (ANY match).
  - Multiple keys together are AND-across-keys.
  - name and status support % and _ wildcards (SQL LIKE semantics).
  - exclude_status leaves out nodes with one of these statuses (same wildcards); nodes
    without a status are kept. No default: divoid_list leaves nothing out unless asked
    to, so unlike divoid_search it also returns obsolete nodes.
  - bounds=[xMin,yMin,xMax,yMax] restricts to nodes within that viewport rectangle.
    Also applies to the terminal hop when using path=.

PAGINATION: supply the `continue` value from a previous response to fetch the next
  page. `continue` is null/absent when there are no more results. count defaults to
  20 and is capped at 500.

FIELDS: default projection is [id, type, name, status, refinement, contentType, severity,
  rootNodeId, ownerId]. severity and rootNodeId are in the default because they back this
  tool's own severity/no_severity/severity_min/severity_max and root_node_id/no_root_node_id
  filters — a caller who filters on them should see them without a second call.
  ownerId is in the default because it is a non-nullable backend column: when it is
  not requested the backend still emits it, fabricated to 0 rather than omitted, and
  0 collides with the most common genuine owner value on this graph — dropping it
  would silently misreport ownership on every row, not merely omit a field.
  created, lastUpdate, and access are deliberately NOT in the default: they back the
  created_*/updated_* timestamp filters, but the filter itself works server-side
  without echoing the value back, and access is ACL-shaped metadata no filter here
  reads at all — request them explicitly via fields= if you need to see them. Add x
  or y to get canvas positions, or substance for the client-written condensed form of
  each node's content. Omit fields to reduce token footprint on large result sets.
  Every row also carries link_details by default: the incident edges a human labelled
  with a context (e.g. supersedes, fixes, depends-on) — this is appended to the fields
  projection unconditionally, even when fields= narrows the row to fewer columns, and
  id is force-included whenever it is appended so a narrowed fields= can never make the
  row silently come back with no edges. If a labelled edge's context names a
  supersession and its target_id equals this row's id, THIS row is the stale one —
  source_id names the node to read instead. The key is omitted when a row has no
  labelled edges. Once include_link_details=True widens the row to all edges, an
  isolated node's link_details is [] instead — present, not omitted, matching
  divoid_get_links's isolated-node convention.
  Set include_content=True to fetch the body inline on each row — opt-in for research /
  lookup flows; costs bandwidth proportional to the total body size of the page; for many
  small documentation nodes this saves N follow-up divoid_get_content calls.
  Set include_links=True to fetch the direct neighbor ids inline on each row — opt-in for
  graph-walking / fan-out-avoidance flows; costs bandwidth proportional to adjacency
  density; saves N follow-up divoid_get_links calls when you need the full adjacency of a
  page of nodes.
  Set include_link_details=True to widen link_details from labelled edges to every
  incident edge (source_id, target_id, link_type, context) on each row — opt-in for flows
  that need the full adjacency, not just the labelled subset; composes with include_links
  (both flags can be set together). Same pass-through convention as divoid_get_links:
  link_type/context are surfaced only when the backend row carries them (invariant 6 —
  no vocabulary policing).

SEVERITY FILTERS:
  - severity=[3,5]: exact match — return only nodes whose severity is 3 or 5.
    NOT mutually exclusive with no_severity — combining them OR-composes on the
    backend ("severity is in the list, or it is unset"), same as refinement below.
  - severity_min=2, severity_max=4: inclusive range filter — [2, 3, 4].
    Either bound may be omitted.
  - no_severity=true: return only nodes with no severity set (NULL). May be
    combined with severity[] (OR-composed on the backend, not rejected here).
  - sort="severity": order by severity ascending (combine with descending=true for DESC).
    Each result row always includes severity: int | null.

ROOT NODE FILTERS:
  - root_node_id=[N]: return only nodes whose rootNodeId is N (or one of the listed ids).
    Use to enumerate all nodes grouped under a root — e.g. all docs belonging to a
    specific docs-group node. NOT mutually exclusive with no_root_node_id — the
    backend OR-composes the combination, same as severity/no_severity above.
  - no_root_node_id=true: return only nodes with no rootNodeId set (ungrouped). May
    be combined with root_node_id[] (OR-composed on the backend, not rejected here).

REFINEMENT FILTERS — open vocabulary, answers "how settled is this node's content?",
independent of status ("where is this node in a workflow?"):
  - refinement=["ready"]: exact match (multi-value = OR). Wildcards %/_ supported
    (SQL LIKE), so refinement=["needs-%"] matches the whole needs-* family.
  - norefinement=true: return only nodes with no refinement set (unset means
    unclassified, not any particular value). refinement and norefinement are NOT
    mutually exclusive here — combining them OR-composes on the backend
    ("refinement is in the list, or it is unset"), so both may be passed together
    deliberately, the same as status/nostatus and severity/no_severity above.
  - sort="refinement": groups by value; the vocabulary carries no inherent order, so
    this is grouping, not ranking.\
"""


def _check_invariants(
    path: str | None,
    linkedto: list[int] | None,
    nostatus: bool,
    status: list[str] | None,
    bounds: list[float] | None,
    sort: str | None,
    fields: list[str] | None,
    no_severity: bool = False,
    severity: list[int] | None = None,
    severity_min: int | None = None,
    severity_max: int | None = None,
    no_root_node_id: bool = False,
    root_node_id: list[int] | None = None,
    refinement: list[str] | None = None,
    norefinement: bool = False,
) -> None:
    """
    Enforce runtime invariants before making any HTTP call.

    No mutual-exclusion check is raised for path/linkedto, status/nostatus,
    severity/no_severity, root_node_id/no_root_node_id, or refinement/norefinement:
    the backend composes every one of those pairs rather than treating them as
    alternatives. path/linkedto compose via NodeService.ComposeHops, which ANDs
    the linkedto filter into the path-resolved terminal set (NodeService.cs:595-609);
    the other four OR-compose ("matches the list, or has none set" -- see
    NodeService.GenerateFilter). A client-side guard here would reject a request
    the backend intentionally supports. path/linkedto's guard was removed per
    DiVoid #14829, the sixth member of the guard class PR #194 first addressed;
    status/nostatus, severity/no_severity and root_node_id/no_root_node_id were
    removed earlier because nothing distinguished them from refinement/norefinement,
    which never had one.

    sort is also not checked against a fixed key list here, for the same reason
    fields already isn't (see below): the backend's registered sort keys are a
    mapper implementation detail that changes independently of this file, and a
    copied allow-list here only goes stale relative to it.

    Raises InvariantViolation with a stable code if any invariant is broken.
    Enforcement is entirely at runtime — FastMCP exposes parameters as plain
    JSON Schema types without cross-parameter constraints.

    Unknown field names in the fields parameter are NOT checked here — the API
    returns HTTP 400 for unrecognised field names, which surfaces via map_http_error.
    """
    if bounds is not None and len(bounds) != 4:
        raise InvariantViolation(
            "bounds_invalid_length",
            f"bounds must have exactly 4 elements [xMin, yMin, xMax, yMax], "
            f"got {len(bounds)}.",
        )


_DEFAULT_FIELDS = [
    "id",
    "type",
    "name",
    "status",
    "refinement",
    "contentType",
    "severity",
    "rootNodeId",
    "ownerId",
]


async def _execute(
    config: "DivoidConfig",
    id: list[int] | None = None,
    type: list[str] | None = None,
    name: list[str] | None = None,
    status: list[str] | None = None,
    linkedto: list[int] | None = None,
    nostatus: bool = False,
    path: str | None = None,
    bounds: list[float] | None = None,
    count: int = 20,
    continue_cursor: int | None = None,
    sort: str | None = None,
    descending: bool = False,
    fields: list[str] | None = None,
    include_content: bool = False,
    include_links: bool = False,
    include_link_details: bool = False,
    created_from: str | None = None,
    created_to: str | None = None,
    updated_from: str | None = None,
    updated_to: str | None = None,
    severity: list[int] | None = None,
    severity_min: int | None = None,
    severity_max: int | None = None,
    no_severity: bool = False,
    root_node_id: list[int] | None = None,
    no_root_node_id: bool = False,
    refinement: list[str] | None = None,
    norefinement: bool = False,
    exclude_status: list[str] | None = None,
) -> dict[str, Any]:
    """
    Core implementation of divoid_list.

    Extracted from register() so smoke tests can call it directly — if this
    function is deleted or broken, the smoke test will fail rather than pass
    vacuously.

    Callers must run _check_invariants() before calling this function.
    """
    count = max(1, min(500, count))

    base_fields = list(fields) if fields is not None else list(_DEFAULT_FIELDS)
    if include_content and "content" not in base_fields:
        base_fields.append("content")
    if include_links and "links" not in base_fields:
        base_fields.append("links")
    if "linkDetails" not in base_fields:
        base_fields.append("linkDetails")
    if "id" not in base_fields:
        base_fields.append("id")
    fields = base_fields

    params: dict[str, Any] = {"count": count}

    if id:
        params["id"] = id
    if type:
        params["type"] = type
    if name:
        params["name"] = name
    if status:
        params["status"] = status
    if exclude_status:
        params["excludeStatus"] = exclude_status
    if linkedto:
        params["linkedto"] = linkedto
    if nostatus:
        params["nostatus"] = "true"
    if path is not None:
        params["path"] = path
    if bounds is not None:
        params["bounds"] = bounds
    if continue_cursor is not None:
        params["continue"] = continue_cursor
    if sort is not None:
        params["sort"] = sort
    if descending:
        params["descending"] = "true"
    if fields is not None:
        params["fields"] = fields
    if created_from is not None:
        params["CreatedFrom"] = created_from
    if created_to is not None:
        params["CreatedTo"] = created_to
    if updated_from is not None:
        params["UpdatedFrom"] = updated_from
    if updated_to is not None:
        params["UpdatedTo"] = updated_to
    if severity:
        params["severity"] = severity
    if severity_min is not None:
        params["severityMin"] = severity_min
    if severity_max is not None:
        params["severityMax"] = severity_max
    if no_severity:
        params["noSeverity"] = "true"
    if root_node_id:
        params["rootNodeId"] = root_node_id
    if no_root_node_id:
        params["noRootNodeId"] = "true"
    if refinement:
        params["refinement"] = refinement
    if norefinement:
        params["norefinement"] = "true"

    logger.info(
        "divoid_list path=%r linkedto=%s type=%s status=%s count=%d",
        path,
        linkedto,
        type,
        status,
        count,
    )

    try:
        result = await http_client.get("nodes", params=params)
    except http_client.DiVoidUnreachable as exc:
        code, msg = map_unreachable(exc, config.api_key, "divoid_list")
        logger.warning("divoid_list err=%s", code)
        return {"isError": True, "content": make_error_content(code, msg)}

    if not result.ok:
        code, msg = map_http_error(result.status, result.body, config.api_key, "divoid_list")
        logger.info("divoid_list err=%s status=%d", code, result.status)
        return {"isError": True, "content": make_error_content(code, msg)}

    data = result.json()
    raw_results = data.get("result", [])
    total = data.get("total", len(raw_results))
    continue_val = data.get("continue", None)

    for row in raw_results:
        if "linkDetails" in row:
            raw_links = row.pop("linkDetails")
            if include_link_details:
                row["link_details"] = normalize_link_details(raw_links)
            else:
                labelled = normalize_labelled_link_details(raw_links)
                if labelled:
                    row["link_details"] = labelled

    logger.info("divoid_list ok total=%d returned=%d continue=%s", total, len(raw_results), continue_val)

    return {
        "result": raw_results,
        "total": total,
        "continue": continue_val,
    }


def register(mcp_server: fastmcp.FastMCP) -> None:
    config: DivoidConfig = mcp_server.config  # type: ignore[attr-defined]

    @mcp_server.tool(description=_TOOL_DESCRIPTION)
    async def divoid_list(
        id: list[int] | None = None,
        type: list[str] | None = None,
        name: list[str] | None = None,
        status: list[str] | None = None,
        linkedto: list[int] | None = None,
        nostatus: bool = False,
        path: str | None = None,
        bounds: list[float] | None = None,
        count: int = 20,
        continue_cursor: int | None = None,
        sort: str | None = None,
        descending: bool = False,
        fields: list[str] | None = None,
        include_content: bool = False,
        include_links: bool = False,
        include_link_details: bool = False,
        created_from: str | None = None,
        created_to: str | None = None,
        updated_from: str | None = None,
        updated_to: str | None = None,
        severity: list[int] | None = None,
        severity_min: int | None = None,
        severity_max: int | None = None,
        no_severity: bool = False,
        root_node_id: list[int] | None = None,
        no_root_node_id: bool = False,
        refinement: list[str] | None = None,
        norefinement: bool = False,
        exclude_status: list[str] | None = None,
    ) -> dict[str, Any]:
        """
        List DiVoid nodes with structural filters, pagination, and optional path-query.

        Args:
            id: Filter by node id(s). Multiple values = OR.
            type: Filter by type name(s) (e.g. ['task', 'documentation']). OR within list.
                  Use divoid_search for semantic lookups; type= here is exact match.
            name: Filter by name. Supports % and _ wildcards (SQL LIKE). OR within list.
            status: Filter by status (e.g. ['open', 'in-progress']). Wildcards supported.
                    Open vocabulary, passed through verbatim. NOT mutually exclusive
                    with nostatus — combining them OR-composes on the backend
                    ("status is in the list, or it is unset"), not rejected here.
            linkedto: Return nodes linked to any of these node ids (both link directions).
                      Single-hop. NOT mutually exclusive with path — the backend composes
                      them, using linkedto to narrow the terminal hop of a path query
                      (NodeService.ComposeHops), not rejected here.
            nostatus: If true, return only nodes with no status set. May be combined
                      with status[] (OR-composed on the backend, not rejected here).
            path: Path-query expression for multi-hop traversal. Raw string, passed as-is
                  to the API. Example: '[type:project,name:DiVoid]/[type:task,status:open]'.
                  See tool description for grammar. The first segment must have at least one
                  predicate ([] first segment = HTTP 400). NOT mutually exclusive with
                  linkedto — combine them to narrow the path's terminal hop.
            bounds: Viewport bounding rectangle [xMin, yMin, xMax, yMax] — returns only
                    nodes whose canvas X/Y falls inside. Must be exactly 4 values if provided
                    (invariant guard). Applies to terminal hop when combined with path.
            count: Page size. Default 20, max 500. Silently clamped; no error on out-of-range.
            continue_cursor: Pagination cursor from a previous response's 'continue' field.
                             Null or absent = first page.
            sort: Field to sort by (e.g. 'id', 'name', 'created', 'lastupdate' — any field
                  the backend's node mapper registers). Not validated client-side; an
                  unrecognised value is rejected by the backend with a 400 naming the
                  fields it does recognise.
            descending: If true, sort descending. Default false (ascending).
            fields: Fields to include in each result node. Default: id, type, name, status,
                    refinement, contentType, severity, rootNodeId, ownerId. Also available:
                    x, y, substance, created, lastUpdate, access -- not in the default (see
                    FIELDS section); request them explicitly if needed. linkDetails and
                    id are force-appended regardless of this list (see
                    include_link_details) so every row's default-on obsolescence signal
                    is never silently dropped.
            include_content: If true, fetch the body inline on each row. Appends 'content' to
                             the fields projection (and uses the full default projection if
                             fields was not specified). Text content arrives as a UTF-8 string;
                             binary content arrives as a base64 string. Nodes with no content
                             omit the field entirely. Opt-in; costs bandwidth.
            include_links: If true, fetch direct neighbor ids inline on each row. Appends
                           'links' to the fields projection. Returns links: [id, ...] (or []
                           for isolated nodes). Use for graph-walking / fan-out-avoidance flows
                           that would otherwise issue N divoid_get_links calls. Opt-in; costs
                           bandwidth proportional to adjacency density.
            include_link_details: Every row already carries link_details for edges a human
                                  labelled with a context (default, no flag needed) — this is
                                  how obsolescence (supersedes / superseded-by) surfaces
                                  without a second call. Set true to widen link_details from
                                  the labelled subset to every incident edge (source_id,
                                  target_id, link_type, context), normalized to snake_case the
                                  same way divoid_get_links normalizes its rows; link_type/
                                  context are pass-through, surfaced only when the backend row
                                  carries them (invariant 6 — no vocabulary policing).
                                  Composes with include_links (both may be set together).
                                  Costs bandwidth proportional to adjacency density.
            created_from: ISO 8601 datetime string. Return only nodes created at or after
                          this timestamp (inclusive). Forwarded as-is to the backend.
            created_to: ISO 8601 datetime string. Return only nodes created before this
                        timestamp (exclusive). Forwarded as-is to the backend.
            updated_from: ISO 8601 datetime string. Return only nodes last updated at or
                          after this timestamp (inclusive). Forwarded as-is to the backend.
            updated_to: ISO 8601 datetime string. Return only nodes last updated before this
                        timestamp (exclusive). Forwarded as-is to the backend.
            severity: Filter by exact severity value(s). Multiple values = OR. NOT mutually
                      exclusive with no_severity — the backend OR-composes the combination
                      ("in the list, or unset"), not rejected here. Forwarded as ?severity=.
            severity_min: Inclusive lower bound on severity. May be combined with severity_max.
                          Forwarded as ?severityMin=.
            severity_max: Inclusive upper bound on severity. May be combined with severity_min.
                          Forwarded as ?severityMax=.
            no_severity: If true, return only nodes with no severity set (NULL). May be
                         combined with severity[] (OR-composed on the backend, not rejected
                         here). Forwarded as ?noSeverity=true.
            root_node_id: Filter by rootNodeId value(s). Multiple values = OR. Returns only
                          nodes grouped under one of these root nodes. NOT mutually exclusive
                          with no_root_node_id — the backend OR-composes the combination, not
                          rejected here. Forwarded as ?rootNodeId=.
            no_root_node_id: If true, return only ungrouped nodes (rootNodeId IS NULL). May be
                             combined with root_node_id[] (OR-composed on the backend, not
                             rejected here). Forwarded as ?noRootNodeId=true.
            refinement: Filter by refinement value(s) (open vocabulary, e.g. ['ready'];
                        wildcards %/_ supported). Multiple values = OR. Forwarded as
                        ?refinement=. Answers "how settled is this node's content?",
                        independent of status. NOT mutually exclusive with norefinement —
                        the backend OR-composes the two ("in the list, or unset").
            norefinement: If true, return only nodes with no refinement set (unset means
                          unclassified). Forwarded as ?norefinement=true. May be combined
                          with refinement[] (OR-composed on the backend, not rejected here).
            exclude_status: Statuses of nodes to leave out; wildcards %/_ supported, and
                            nodes without a status are never left out. No default, so
                            counts stay complete. Forwarded as ?excludeStatus=.
        """
        try:
            _check_invariants(
                path=path,
                linkedto=linkedto,
                nostatus=nostatus,
                status=status,
                bounds=bounds,
                sort=sort,
                fields=fields,
                no_severity=no_severity,
                severity=severity,
                severity_min=severity_min,
                severity_max=severity_max,
                no_root_node_id=no_root_node_id,
                root_node_id=root_node_id,
                refinement=refinement,
                norefinement=norefinement,
            )
        except InvariantViolation as exc:
            logger.debug("divoid_list invariant violation: %s", exc.code)
            return {"isError": True, "content": make_error_content(exc.code, exc.message)}

        return await _execute(
            config=config,
            id=id,
            type=type,
            name=name,
            status=status,
            linkedto=linkedto,
            nostatus=nostatus,
            path=path,
            bounds=bounds,
            count=count,
            continue_cursor=continue_cursor,
            sort=sort,
            descending=descending,
            fields=fields,
            include_content=include_content,
            include_links=include_links,
            include_link_details=include_link_details,
            created_from=created_from,
            created_to=created_to,
            updated_from=updated_from,
            updated_to=updated_to,
            severity=severity,
            severity_min=severity_min,
            severity_max=severity_max,
            no_severity=no_severity,
            root_node_id=root_node_id,
            no_root_node_id=no_root_node_id,
            refinement=refinement,
            norefinement=norefinement,
            exclude_status=exclude_status,
        )
