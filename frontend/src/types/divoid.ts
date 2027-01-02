/**
 * DiVoid frontend type definitions.
 *
 * These mirror the backend DTOs exactly. No frontend-only business logic here —
 * all shapes are derived from the backend API contract (node #8).
 */

// ─── Node ─────────────────────────────────────────────────────────────────────

/** JSON enum names/combinations or an integer mask when unnamed access bits are present. */
export type NodeAccess = number | 'None' | 'Read' | 'Write' | 'OrgRead' | 'OrgWrite'
  | `${'Read' | 'Write' | 'OrgRead' | 'OrgWrite'}, ${string}`;

/** Mirrors the backend NodeDetails DTO. */
export interface NodeDetails {
  id: number;
  type: string;
  name: string;
  status: string | null;
  /** Only present on semantic search results. 0–1, higher = more relevant. */
  similarity?: number;
  contentType?: string;
  /**
   * DiVoid user-id of the node's owner. 0 is a sentinel for pre-#1370 backfilled rows
   * (created before ownership tracking existed). Display as `—` when 0.
   * Optional in the type to remain forward-compatible with field selectors that omit it;
   * the backend always populates it on `GET /api/nodes/:id`.
   */
  ownerId?: number;
  /**
   * Per-node access flags controlling what non-owner non-admin callers may do.
   * Optional in the type to remain forward-compatible with field selectors that omit it;
   * the backend always populates it on `GET /api/nodes/:id`. See DiVoid #1370 / PR #130.
   */
  access?: NodeAccess;
  /** Owning organization; null grants no organization membership. */
  organizationId?: number | null;
  /**
   * Severity level for bug nodes (null for all other types).
   * Non-null severity counts as lifecycle state per design #2014 §9.1 — a node
   * with severity set MUST warn on retype to a non-lifecycle type even when status
   * is null. Present in DefaultListFields (backend NodeMapper).
   */
  severity?: number | null;
  /**
   * How settled this node's own content is — independent of `status`, which
   * tracks workflow position (DiVoid #14810). Open vocabulary: there is no
   * enum or allow-list on the backend, so any string (or null) is valid.
   * Optional in the type to remain forward-compatible with field selectors
   * that omit it; the backend always populates it on `GET /api/nodes/:id`.
   */
  refinement?: string | null;
}

/** Paginated response envelope from GET /api/nodes (including path-query via ?path=). */
export interface Page<T> {
  result: T[];
  /** Total count of matching records. -1 when nototal=true. */
  total: number;
  /** Cursor for the next page; absent when there are no more results. */
  continue?: number;
}

/** JSON-Patch-style operation sent to PATCH /api/nodes/{id}. */
export interface PatchOperation {
  op: 'replace' | 'add' | 'remove' | 'flag' | 'unflag';
  /** Path must start with a leading slash, e.g. "/status". */
  path: string;
  value?: unknown;
}

// ─── User ─────────────────────────────────────────────────────────────────────

/**
 * Mirrors the backend UserDetails DTO returned by GET /api/users/me.
 * The permissions array reflects the effective set for the authenticated
 * principal (user permissions for JWT; key permissions for API key).
 */
export interface UserDetails {
  id: number;
  name: string;
  email: string | null;
  enabled: boolean;
  createdAt: string;
  permissions: string[];
  /** Optional home node — drives org/project pill filtering and auto-redirect. */
  homeNodeId: number | null;
  /** Persisted organization membership, independent of API permission scopes. */
  organizationId?: number | null;
}

/** Mirrors the backend ApiKeyDetails DTO; times without a zone mark are UTC. */
export interface ApiKeyDetails {
  id: number;
  userId: number;
  /** Public first half of the key, never the secret. */
  keyId: string;
  permissions: string[];
  enabled: boolean;
  createdAt: string;
  lastUsedAt?: string | null;
  expiresAt?: string | null;
  /** Set only on a waiting enrollment: until when its token can be redeemed. */
  enrollmentExpiresAt?: string | null;
}

/** Rights the service knows for an API key. */
export type ApiKeyPermission = 'admin' | 'read' | 'write' | 'enroll' | 'alert' | 'message';

/** Body of POST /api/apikeys. */
export interface ApiKeyParameters {
  userId: number;
  permissions: ApiKeyPermission[];
  /** Moment the key ends; left out for a key without an end. */
  expiresAt?: string;
}

/** Answer to a key creation, the only one that carries the full key. */
export interface CreatedApiKey extends ApiKeyDetails {
  plaintextKey: string;
}

// ─── API error ────────────────────────────────────────────────────────────────

/**
 * Frontend wrapper around the backend's { code, text } error shape.
 * Extends Error so it can be thrown and caught naturally.
 */
export class DivoidApiError extends Error {
  constructor(
    public readonly status: number,
    public readonly code: string,
    public readonly text: string,
  ) {
    super(`DiVoid API error ${status}: ${code} — ${text}`);
    this.name = 'DivoidApiError';
  }
}

/**
 * Tells whether the service answered with an error; a timeout has status 0 and leaves the outcome open.
 *
 * @param error Failure of a request.
 */
export function isServiceAnswer(error: unknown): error is DivoidApiError {
  return error instanceof DivoidApiError && error.status !== 0;
}

// ─── Node filter ──────────────────────────────────────────────────────────────

/** Query parameters accepted by GET /api/nodes. */
export interface NodeFilter {
  id?: number[];
  type?: string[];
  name?: string[];
  status?: string[];
  /** Status values of nodes to leave out; nodes without a status are always kept. */
  excludeStatus?: string[];
  linkedto?: number[];
  nostatus?: boolean;
  /**
   * Multi-value, wildcard-capable filter on `refinement` (DiVoid #14810/#14811).
   * `%`/`_` wildcards are resolved server-side — e.g. `['needs-%']` matches the
   * whole `needs-*` family without the caller enumerating members.
   */
  refinement?: string[];
  /** Matches nodes whose `refinement` is unset (`IS NULL OR = ''`, mirroring `nostatus`). */
  norefinement?: boolean;
  nototal?: boolean;
  count?: number;
  continue?: number;
  sort?: 'id' | 'type' | 'name' | 'status' | 'refinement';
  descending?: boolean;
  fields?: string[];
  /** Semantic search query. Triggers vector similarity ranking. */
  query?: string;
  /**
   * Viewport bounding rectangle [xMin, yMin, xMax, yMax] (world units, inclusive).
   * Only nodes whose X/Y fall inside the rectangle are returned.
   * PR 4b: used by workspace graph view.
   */
  bounds?: [number, number, number, number];
}

/**
 * Direction semantics carried on a NodeLink edge. Mirrors the backend
 * LinkType enum (Backend/Models/Nodes/LinkType.cs) serialized by the global
 * JsonStringEnumConverter.
 */
export type LinkType = 'None' | 'Unidirectional' | 'Bidirectional';

/** A link between two nodes, returned by GET /api/nodes/links. */
export interface NodeLink {
  sourceId: number;
  targetId: number;
  /** Direction semantics; "None" (undirected) for links created without a type. */
  linkType: LinkType;
  /** Optional free-text label carried on the edge, read source→target; null when unset. */
  context: string | null;
}

// ─── Type catalog ─────────────────────────────────────────────────────────────

/**
 * One entry from GET /api/types.
 *
 * NOTE: the `type` field is absent (not null, truly absent) for structural
 * group nodes whose underlying NodeType row has an empty/null name. These
 * 13 entries (Tasks, Docs, Types groups etc.) are the graph's untyped nodes.
 * See DiVoid task #486 for the empirical count and handling decision.
 */
export interface NodeTypeEntry {
  id: number;
  /** Absent for structural/untyped rows — use `?? undefined` to detect. */
  type?: string;
  count: number;
}

/** Extended NodeDetails with required x/y position (workspace view). */
export interface PositionedNodeDetails extends NodeDetails {
  x: number;
  y: number;
  /**
   * Inline neighbor ids — present when the viewport query includes fields=links.
   * An empty array means the node has no incident links (backend contract: DiVoid #1213).
   * Absent when the query did not opt into fields=links.
   */
  links?: number[];
  /**
   * Inline edge objects carrying true source→target orientation, linkType, and
   * context — present when the viewport query includes fields=linkDetails.
   * Absent when the query did not opt into fields=linkDetails (backend: DiVoid #167).
   */
  linkDetails?: NodeLink[];
}

/** Where a script request stands. */
export type ScriptRequestState =
  | 'Waiting'
  | 'Refused'
  | 'Expired'
  | 'Running'
  | 'Succeeded'
  | 'Failed'
  | 'Unknown'
  | 'Withdrawn';

/** One line of the difference between the two texts of a file, without its line feed. */
export interface ScriptDifferenceLine {
  kind: 'Same' | 'Added' | 'Removed';
  text: string;
  /** True for the last line of a text which no line feed follows. */
  noNewline: boolean;
}

/** The difference one file of a request makes, holding every line of both texts. */
export interface ScriptFileDifference {
  path: string;
  change: 'Added' | 'Changed' | 'Deleted';
  lines: ScriptDifferenceLine[];
}

/** What every reader of the backend ScriptRequestDetails DTO gets; a field without a value may be absent. */
export interface ScriptRequestOverview {
  id: number;
  /** `script` for a known script, otherwise the kind of the access, `http` or `postgres`. */
  kind: string;
  state: ScriptRequestState;
  createdAt: string;
  expiresAt: string;
  decidedAt?: string | null;
  finishedAt?: string | null;
  path: string;
}

/** A request whose content the backend withholds from this reader, which a missing `text` says. */
export interface WithheldScriptRequest extends ScriptRequestOverview {
  text?: null;
}

/** A request with its content, as its requester and a releaser read it. */
export interface ScriptRequestDetails extends ScriptRequestOverview {
  script: string;
  text: string;
  declaration: string;
  shipped?: boolean;
  checksum?: string | null;
  parameters: Record<string, string>;
  /** Only for a request which changes files, and absent in a listing. */
  files?: ScriptFileDifference[] | null;
  link?: string | null;
  reason: string;
  requesterId: number;
  subject?: string | null;
  decidedBy?: number | null;
  refusal?: string | null;
  exitCode?: number | null;
  output?: string | null;
}

/** One script request as the list and the single read return it. */
export type ScriptRequestRead = ScriptRequestDetails | WithheldScriptRequest;
