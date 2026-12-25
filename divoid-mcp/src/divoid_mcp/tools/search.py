"""
divoid_search — semantic search over the DiVoid graph.

Wraps GET /api/nodes?query=<text> with optional type/linkedto/status/count
filters, and leaves out the configured statuses (excludeStatus) by default.
The DiVoid API performs vector similarity search when a query parameter is
supplied; results are returned ranked by similarity score.

Timestamp filters (created_from, created_to, updated_from, updated_to) accept
ISO 8601 datetime strings and are forwarded as-is to the backend query params.
The backend semantics are From inclusive, To exclusive.

Architecture reference: §8.1
"""

from __future__ import annotations

import logging
from typing import Any

import mcp.server.fastmcp as fastmcp

from .. import http_client
from ..config import DivoidConfig
from ..errors import make_error_content, map_http_error, map_unreachable
from ._link_details import normalize_labelled_link_details, normalize_link_details

logger = logging.getLogger(__name__)

_TOOL_DESCRIPTION = """\
Semantic search over the DiVoid graph. Use this when you have a question in \
natural language and don't know which node holds the answer — e.g., \
"how does X work", "what's the convention for Y", "is there documentation on Z". \
Returns a ranked list of nodes with similarity scores (0..1). Higher score = \
better match. Treat scores > 0.7 as almost certainly relevant, 0.5–0.7 as \
probably relevant, < 0.4 as no useful hit. Compose with type, linkedto, or \
status filters to narrow scope when you already know the structural shape. \
Always prefer this over divoid_list for question-shaped queries.

Return shape: each result has id, name, similarity, rootNodeId, and optionally type, \
status, severity, refinement, and contentType. type is null for structural group nodes (Tasks, Docs \
containers); status is null for nodes whose type does not carry a lifecycle \
(most types other than task / bug); rootNodeId is null for ungrouped nodes. \
Use n.get() rather than direct key access when consuming results. \
Every row also carries link_details by default: the edges incident to this node that \
a human labelled with a context (e.g. supersedes, fixes, depends-on) — no flag needed, \
this is how obsolescence surfaces without a second call. If a labelled edge's context \
names a supersession and its target_id equals this row's id, THIS row is the stale one \
— source_id names the node to read instead. The key is omitted when a row has no \
labelled edges. Once include_link_details=True widens the row to all edges, an \
isolated node's link_details is [] instead — present, not omitted, matching \
divoid_get_links's isolated-node convention. \
Set include_content=True to fetch the body inline on each row — opt-in for \
research / lookup flows that need to read the bodies of the top hits; costs bandwidth. \
Set include_links=True to fetch direct neighbor ids inline on each row — opt-in for \
graph-walking / fan-out-avoidance flows; costs bandwidth proportional to adjacency density. \
Set include_link_details=True to widen link_details from the labelled subset to every \
incident edge (source_id, target_id, link_type, context) — opt-in for flows that need the \
full adjacency, not just the labelled subset; composes with include_links (both may be set \
together). Same pass-through convention as divoid_get_links: link_type/context are \
surfaced only when the backend row carries them (invariant 6 — no vocabulary policing).

LEFT-OUT STATUSES: by default the search leaves out nodes whose status is named in the \
server setting DIVOID_MCP_EXCLUDED_STATUSES (comma-separated, default "obsolete"), and \
the result then lists them in excluded_statuses. Nodes without a status are never left \
out. To trace history, pass exclude_status=[] to see everything, or your own list to \
leave out other statuses instead. A status filter also switches the default off, so \
status=["obsolete"] finds obsolete nodes.

MULTIPLE PHRASINGS: pass query as a list to search for one need phrased several ways. \
similarity is then the mean of the per-query similarities and ranking is by that mean. \
Means are typically lower than the best single phrasing, so the 0.7 / 0.4 rules of thumb \
are looser guides here. A JSON-array string such as '["a","b"]' is treated as a list of queries.

SCOPED SEARCH: supply root_node_id=[N] to constrain results to nodes grouped \
under root N. This is the primary use case for the rootNodeId grouping feature — \
a semantic search scoped to a single docs-group or project-group runs faster and \
does not bleed in documents from other groups.\
"""


def register(mcp_server: fastmcp.FastMCP) -> None:
    config: DivoidConfig = mcp_server.config  # type: ignore[attr-defined]

    @mcp_server.tool(description=_TOOL_DESCRIPTION)
    async def divoid_search(
        query: str | list[str],
        type: list[str] | None = None,
        linkedto: list[int] | None = None,
        status: list[str] | None = None,
        refinement: list[str] | None = None,
        count: int = 10,
        include_content: bool = False,
        include_links: bool = False,
        include_link_details: bool = False,
        created_from: str | None = None,
        created_to: str | None = None,
        updated_from: str | None = None,
        updated_to: str | None = None,
        root_node_id: list[int] | None = None,
        exclude_status: list[str] | None = None,
    ) -> dict[str, Any]:
        """
        Semantic search over the DiVoid graph.

        Args:
            query: The question or topic, in plain language.
                   Searched semantically against node content + name.
                   Min 1 char, max 1000 chars. A list searches several phrasings
                   at once (each element validated the same way); similarity is
                   then the mean over the list. The backend caps the list length.
                   A JSON-array string such as '["a","b"]' is treated as a list.
            type: Optional filter: only return nodes of these types
                  (e.g. ['task', 'documentation']).
            linkedto: Optional filter: only return nodes linked to any
                      of these node ids (both link directions).
            status: Optional filter: only return nodes with one of these
                    statuses (e.g. ['open', 'in-progress']).
            refinement: Optional filter: only return nodes whose refinement is one
                        of these values (open vocabulary, e.g. ['ready']; wildcards
                        %/_ supported, matching the backend's LIKE semantics).
                        Nodes with no refinement set never match a non-empty filter
                        here — that is deliberate (unset means unclassified).
            count: Number of results to return. Minimum 1, maximum 50.
                   Default 10. Capped lower than the DiVoid API cap (500)
                   because semantic results past the top-50 are almost
                   never useful and inflate context.
            include_content: If true, fetch the body inline on each row. Text content arrives
                             as a UTF-8 string; binary content arrives as a base64 string.
                             Nodes with no content omit the field. Opt-in; costs bandwidth.
            include_links: If true, fetch direct neighbor ids inline on each row. Returns
                           links: [id, ...] (or [] for isolated nodes). Use for graph-walking /
                           fan-out-avoidance flows. Opt-in; costs bandwidth proportional to
                           adjacency density.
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
            root_node_id: Optional filter: only return nodes whose rootNodeId is one of these
                          values. Use to scope semantic search to a specific docs-group or
                          project-group (e.g. root_node_id=[7] returns only docs grouped under
                          node #7). Forwarded as ?rootNodeId=. Null = ungrouped nodes are
                          excluded from a root-scoped search. Each result row includes
                          rootNodeId: int | null regardless of whether this filter is set.
            exclude_status: Statuses of nodes to leave out; wildcards %/_ supported, and
                            nodes without a status are never left out. Not given: the
                            configured default, unless status is given. An empty list
                            leaves nothing out. A given list replaces the default.
                            Forwarded as ?excludeStatus=.
        """
        phrasings = [query] if isinstance(query, str) else query
        if not phrasings or any(not q or not q.strip() for q in phrasings):
            return {
                "isError": True,
                "content": make_error_content(
                    "divoid_bad_request", "query must not be empty."
                ),
            }

        if any(len(q) > 1000 for q in phrasings):
            return {
                "isError": True,
                "content": make_error_content(
                    "divoid_bad_request", "query must be 1000 characters or fewer."
                ),
            }

        count = max(1, min(50, count))

        params: dict[str, Any] = {"count": count}
        if len(phrasings) == 1:
            params["query"] = phrasings[0]
        else:
            params["queries"] = phrasings
        if type:
            params["type"] = type
        if linkedto:
            params["linkedto"] = linkedto
        if status:
            params["status"] = status
        if refinement:
            params["refinement"] = refinement
        if exclude_status is None:
            exclude_status = [] if status else list(config.excluded_statuses)
        if exclude_status:
            params["excludeStatus"] = exclude_status
        base_fields = [
            "id",
            "type",
            "name",
            "status",
            "refinement",
            "severity",
            "contentType",
            "similarity",
            "rootNodeId",
            "linkDetails",
        ]
        if include_content:
            base_fields.append("content")
        if include_links:
            base_fields.append("links")
        params["fields"] = base_fields
        if created_from is not None:
            params["CreatedFrom"] = created_from
        if created_to is not None:
            params["CreatedTo"] = created_to
        if updated_from is not None:
            params["UpdatedFrom"] = updated_from
        if updated_to is not None:
            params["UpdatedTo"] = updated_to
        if root_node_id:
            params["rootNodeId"] = root_node_id

        logger.info(
            "divoid_search query=%r type=%s linkedto=%s status=%s exclude_status=%s count=%d",
            " | ".join(q[:80] for q in phrasings),
            type,
            linkedto,
            status,
            exclude_status,
            count,
        )

        try:
            result = await http_client.get("nodes", params=params)
        except http_client.DiVoidUnreachable as exc:
            code, msg = map_unreachable(exc, config.api_key, "divoid_search")
            logger.warning("divoid_search err=%s", code)
            return {"isError": True, "content": make_error_content(code, msg)}

        if not result.ok:
            code, msg = map_http_error(result.status, result.body, config.api_key, "divoid_search")
            logger.info("divoid_search err=%s status=%d", code, result.status)
            return {"isError": True, "content": make_error_content(code, msg)}

        data = result.json()
        raw_results = data.get("result", [])
        total = data.get("total", len(raw_results))

        nodes = []
        for n in raw_results:
            row: dict[str, Any] = {
                "id": n.get("id"),
                "type": n.get("type"),
                "name": n.get("name"),
                "status": n.get("status"),
                "severity": n.get("severity"),
                "refinement": n.get("refinement"),
                "similarity": n.get("similarity"),
                "rootNodeId": n.get("rootNodeId"),
            }
            if "contentType" in n:
                row["contentType"] = n["contentType"]
            if "content" in n:
                row["content"] = n["content"]
            if "links" in n:
                row["links"] = n["links"]
            if "linkDetails" in n:
                raw_links = n["linkDetails"]
                if include_link_details:
                    row["link_details"] = normalize_link_details(raw_links)
                else:
                    labelled = normalize_labelled_link_details(raw_links)
                    if labelled:
                        row["link_details"] = labelled
            nodes.append(row)

        logger.info("divoid_search ok total=%d returned=%d", total, len(nodes))
        response: dict[str, Any] = {"results": nodes, "total": total}
        if exclude_status:
            response["excluded_statuses"] = exclude_status
        return response
