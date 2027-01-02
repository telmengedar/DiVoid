/**
 * WorkspaceCanvas — the @xyflow/react graph canvas for the workspace view.
 *
 * Responsibilities (this component only):
 *  - Own the ReactFlow instance and viewport state (local pan/zoom).
 *  - Compute padded bounds from the current viewport and pass to hooks.
 *  - Apply type and status filters via useNodesInViewport (single server-side query).
 *  - Convert NodeDetails[] (with inline links[]) → xyflow Node[] / Edge[] (DiVoid #310 / #1213).
 *  - Surface a truncation badge when nodesPage.total > MAX_VIEWPORT_NODES (DiVoid #1976).
 *  - Dispatch useMoveNode on drag-end.
 *  - Dispatch useLinkNodes on xyflow onConnect (drag-to-connect, #287).
 *  - Dispatch useUnlinkNodes on Delete key via onEdgesDelete, with undo toast (#266).
 *  - Handle file drop → create-node with inferred type + upload content.
 *  - Handle click-on-empty-space → open CreateNodeDialog with pre-filled position.
 *
 * Render-stability guardrails (DiVoid rule #271):
 *  - nodes / edges arrays are memoised over query results.
 *  - All xyflow event handlers are wrapped in useCallback.
 *  - nodeTypes / edgeTypes objects are declared outside the component (stable refs).
 *  - The bounds debounce prevents thrashing the query on every pan tick.
 *
 * Design: DiVoid #283 §5.7 /
 *         DiVoid #1254 §5.5 / §5.6
 * Task: DiVoid node #230 / #318 / #352 / #1253 / #1976
 */

import {
  useState,
  useCallback,
  useMemo,
  useEffect,
  useRef,
  DragEvent,
} from 'react';
import {
  ReactFlow,
  Background,
  Controls,
  MiniMap,
  useNodesState,
  useEdgesState,
  addEdge,
  ConnectionMode,
  MarkerType,
  type Edge,
  type Connection,
  type Viewport,
  type OnNodeDrag,
  type EdgeTypes,
} from '@xyflow/react';
import '@xyflow/react/dist/style.css';
import { useTheme } from 'next-themes';
import { toast } from 'sonner';

import {
  useNodesInViewport,
  MAX_VIEWPORT_NODES,
  type ViewportBounds,
} from './useNodesInViewport';
import { useMoveNode } from './useMoveNode';
import { useWorkspaceFilters, NO_STATUS_VALUE } from './useWorkspaceFilters';
import { useNodeTypes } from './useNodeTypes';
import {
  WorkspaceFilterPopover,
  type FilterOption,
} from './WorkspaceFilterPopover';
import { NodeCardRenderer, type NodeCardData, type WorkspaceNode } from './NodeCardRenderer';
import { FloatingEdge, type WorkspaceEdge, type WorkspaceEdgeData } from './FloatingEdge';
import { reconcileNodes, reconcileEdges } from './reconcile';
import { CreateNodeDialog } from '@/features/nodes/CreateNodeDialog';
import { useCreateNode, useLinkNodes, useUnlinkNodes } from '@/features/nodes/mutations';
import {
  NODE_DIMENSION_PADDING,
  VIEWPORT_DEBOUNCE_MS,
  DEFAULT_VIEWPORT_BOUNDS,
  DEFAULT_ZOOM,
  DEFAULT_PAN,
} from './constants';
import type { LinkType, NodeLink, PositionedNodeDetails } from '@/types/divoid';
import { DivoidApiError } from '@/types/divoid';
import { API } from '@/lib/constants';
import { useApiClient } from '@/lib/useApiClient';
import { useStatusVocabulary } from '@/features/vocabulary/useStatusVocabulary';

// ─── Stable nodeTypes / edgeTypes references (must be outside component) ──────
// Declaring these inside the component would create a new object on every
// render, causing xyflow to unmount/remount every node or edge. This is a
// common render-loop pitfall documented in #271.
const nodeTypes = { nodeCard: NodeCardRenderer };
const edgeTypes: EdgeTypes = { floating: FloatingEdge };

// defaultEdgeOptions — typed once here so the object reference is stable.
const defaultEdgeOptions = { type: 'floating' } as const;

// ─── Stable MiniMap nodeColor callback (win #5) ───────────────────────────────
// Inline arrow → new function identity every render → MiniMap re-paints all
// nodes on every viewport change. Module-level constant breaks that cycle.
function miniMapNodeColor(n: { data?: unknown }): string {
  const type = (n.data as NodeCardData | undefined)?.type ?? '';
  switch (type) {
    case 'task':          return '#3b82f6';
    case 'bug':           return '#ef4444';
    case 'project':       return '#a855f7';
    case 'documentation': return '#f59e0b';
    case 'person':        return '#22c55e';
    case 'organization':  return '#14b8a6';
    default:              return '#6b7280';
  }
}

// ─── Session storage key for viewport persistence ─────────────────────────────
const VIEWPORT_SESSION_KEY = 'divoid.workspace.viewport';

// ─── Filter option labels ─────────────────────────────────────────────────────

/** Human-readable labels for synthetic / abbreviated status values. */
const STATUS_LABELS: Record<string, string> = {
  [NO_STATUS_VALUE]: 'no status',
};

// ─── Helpers ─────────────────────────────────────────────────────────────────

/** Derive padded bounds from an xyflow viewport + container dimensions. */
function computePaddedBounds(
  viewport: Viewport,
  containerWidth: number,
  containerHeight: number,
): ViewportBounds {
  const { x: panX, y: panY, zoom } = viewport;

  // Visible world rect (top-left and bottom-right in world coordinates)
  const worldLeft   = -panX / zoom;
  const worldTop    = -panY / zoom;
  const worldRight  = (containerWidth - panX) / zoom;
  const worldBottom = (containerHeight - panY) / zoom;

  const pad = NODE_DIMENSION_PADDING / zoom;

  return [
    worldLeft  - pad,
    worldTop   - pad,
    worldRight + pad,
    worldBottom + pad,
  ];
}

/** Convert a PositionedNodeDetails into an xyflow WorkspaceNode. */
function toXyflowNode(n: PositionedNodeDetails, onPeek: (id: number) => void): WorkspaceNode {
  return {
    id:       String(n.id),
    type:     'nodeCard',
    position: { x: n.x, y: n.y },
    data:     { ...n, onPeek } as NodeCardData,
  };
}

/**
 * Reconstruct visible edges from the inline links on each node row.
 *
 * Each row's links[] is a flat array of neighbor ids (DiVoid #1213: undirected,
 * ids only). An edge {A, B} appears in both row A's links and row B's links, so
 * we deduplicate using canonical key `${min}-${max}`.
 *
 * Only edges where BOTH endpoints are in the visible set are emitted — the
 * same "both endpoints visible" rule the previous two-call shape enforced.
 *
 * Exported for unit testing (see workspaceFold.test.tsx).
 */
export function buildEdgesFromInlineLinks(
  nodes: PositionedNodeDetails[],
  visibleIds: Set<string>,
): Edge[] {
  const seen = new Set<string>();
  const edges: Edge[] = [];

  for (const node of nodes) {
    if (!node.links) continue;
    const srcStr = String(node.id);
    for (const neighborId of node.links) {
      const tgtStr = String(neighborId);
      if (!visibleIds.has(tgtStr)) continue;
      const lo  = Math.min(node.id, neighborId);
      const hi  = Math.max(node.id, neighborId);
      const key = `${lo}-${hi}`;
      if (seen.has(key)) continue;
      seen.add(key);
      edges.push({ id: key, source: srcStr, target: tgtStr, type: 'floating' });
    }
  }

  return edges;
}

/**
 * Collects the true source→target orientation + linkType/context for every
 * edge visible on the canvas, keyed by the same canonical `${lo}-${hi}` id
 * buildEdgesFromInlineLinks uses. A link appears identically in both
 * endpoints' `linkDetails` rows, so later entries for an already-seen key
 * are skipped rather than overwritten.
 *
 * Exported for unit testing (DiVoid #7142 PR2, rule #275).
 */
export function collectLinkDetails(nodes: PositionedNodeDetails[]): Map<string, NodeLink> {
  const byId = new Map<string, NodeLink>();

  for (const node of nodes) {
    if (!node.linkDetails) continue;
    for (const link of node.linkDetails) {
      const lo = Math.min(link.sourceId, link.targetId);
      const hi = Math.max(link.sourceId, link.targetId);
      const key = `${lo}-${hi}`;
      if (byId.has(key)) continue;
      byId.set(key, link);
    }
  }

  return byId;
}

/**
 * Maps a link's direction to the `markerStart`/`markerEnd` config ReactFlow
 * resolves into SVG `<marker>` defs. 'None' renders a plain line (no keys —
 * xyflow treats an absent marker as "no arrowhead").
 *
 * Exported for unit testing (DiVoid #7142 PR2, rule #275).
 */
export function markersForLinkType(linkType: LinkType): Pick<Edge, 'markerStart' | 'markerEnd'> {
  if (linkType === 'Bidirectional') {
    return {
      markerStart: { type: MarkerType.ArrowClosed },
      markerEnd: { type: MarkerType.ArrowClosed },
    };
  }
  if (linkType === 'Unidirectional') {
    return { markerEnd: { type: MarkerType.ArrowClosed } };
  }
  return {};
}

/**
 * Normalizes each edge's source/target to the true `NodeLink` orientation and
 * attaches `linkType`/`context` to `data` plus the corresponding markers, so
 * FloatingEdge can place `markerEnd` at the semantic target and render the
 * context label. `buildEdgesFromInlineLinks` assigns source/target in
 * arbitrary iteration order — this is the step that corrects it. Edges
 * without a `linkDetails` match (query didn't opt in) pass through unchanged
 * as an undirected plain line.
 *
 * Exported for unit testing (DiVoid #7142 PR2, rule #275).
 */
export function joinLinkMetadata(
  edges: Edge[],
  linkDetailsById: Map<string, NodeLink>,
): WorkspaceEdge[] {
  return edges.map((edge) => {
    const link = linkDetailsById.get(edge.id);
    if (!link) return edge as WorkspaceEdge;

    const data: WorkspaceEdgeData = { linkType: link.linkType, context: link.context };

    return {
      ...edge,
      source: String(link.sourceId),
      target: String(link.targetId),
      data,
      ...markersForLinkType(link.linkType),
    };
  });
}

/** Infer a DiVoid node type from a dropped file's MIME type. */
function inferNodeType(mimeType: string): string {
  if (mimeType.startsWith('image/')) return 'image';
  if (mimeType.startsWith('text/markdown') || mimeType === 'text/plain') return 'documentation';
  if (mimeType === 'application/pdf') return 'documentation';
  return 'documentation';
}

/** Words a dropped file's failed upload; only a 4xx refusal proves that no content was stored. */
function uploadFailureMessage(fileName: string, error: unknown): string {
  const reason = error instanceof DivoidApiError ? error.text : 'No answer arrived.';
  const isRefused = error instanceof DivoidApiError && error.status >= 400 && error.status < 500;
  const outcome = isRefused
    ? 'The node exists without content.'
    : 'The node exists, but may be without content.';
  return `Could not upload the content of "${fileName}". ${reason} ${outcome}`;
}

/** Load initial viewport from sessionStorage or return defaults. */
function loadSavedViewport(): Viewport {
  try {
    const raw = sessionStorage.getItem(VIEWPORT_SESSION_KEY);
    if (raw) return JSON.parse(raw) as Viewport;
  } catch {
    // sessionStorage unavailable or corrupt — fall back.
  }
  return { x: DEFAULT_PAN.x, y: DEFAULT_PAN.y, zoom: DEFAULT_ZOOM };
}

/** Persist viewport to sessionStorage (best-effort). */
function saveViewport(vp: Viewport): void {
  try {
    sessionStorage.setItem(VIEWPORT_SESSION_KEY, JSON.stringify(vp));
  } catch {
    // Best-effort — ignore write errors (private browsing, quota).
  }
}

// ─── Component ────────────────────────────────────────────────────────────────

interface WorkspaceCanvasProps {
  /**
   * Stable callback provided by WorkspacePage (via usePeekState). Called when
   * the user clicks a node card — opens the peek modal for that node id.
   * Stable reference (useCallback with [setSearchParams] deps) so it does not
   * churn the xyNodes memo or cause the canvas to re-render on peek-state
   * changes. See design §5.5 / §9.
   */
  onPeek: (id: number) => void;
}

export function WorkspaceCanvas({ onPeek }: WorkspaceCanvasProps) {
  const { resolvedTheme } = useTheme();
  const client            = useApiClient();
  const moveNode          = useMoveNode();
  const createNode        = useCreateNode();
  const linkNodes         = useLinkNodes();
  const unlinkNodes       = useUnlinkNodes();

  const {
    options: typeFilterOptions,
    liveTypeValues,
    isLoading: typesLoading,
  } = useNodeTypes();
  const { vocabulary, isSettled: vocabularySettled } = useStatusVocabulary();

  // ── Filters ───────────────────────────────────────────────────────────────
  const {
    selectedTypes,
    queryTypes,
    selectedStatuses,
    statusOptions,
    statusPending,
    toggleType,
    toggleStatus,
    recordSeenStatuses,
    typeFilterActive,
    statusFilterActive,
  } = useWorkspaceFilters({ liveTypeValues, vocabulary, vocabularySettled });

  // Build the filter param object for useNodesInViewport.
  // Memoised so it doesn't cause query key churn on every render.
  const filterParams = useMemo(
    () => ({ selectedTypes: queryTypes, selectedStatuses }),
    [queryTypes, selectedStatuses],
  );

  const selectedTypesSet    = useMemo(
    () => new Set(typeFilterOptions.map((o) => o.value).filter((v) => selectedTypes.includes(v))),
    [typeFilterOptions, selectedTypes],
  );
  const selectedStatusesSet = useMemo(() => new Set(selectedStatuses), [selectedStatuses]);
  const statusFilterOptions: FilterOption[] = statusOptions.map((s) => ({
    value: s,
    label: STATUS_LABELS[s] ?? s,
  }));

  // ── Container ref (to read pixel dimensions for bounds calc) ──────────────
  const containerRef = useRef<HTMLDivElement>(null);

  // ── Viewport ref (win #3: was useState — re-rendered canvas at ~60Hz on pan) ─
  // Only handlePaneClick and handleCanvasDrop read viewport for screen→world
  // conversion; both read from the ref at call time so no re-render is needed.
  const viewportRef = useRef<Viewport>(loadSavedViewport());

  // ── Debounced bounds for the viewport query ───────────────────────────────
  const [debouncedBounds, setDebouncedBounds] = useState<ViewportBounds | null>(null);
  const debounceTimer = useRef<ReturnType<typeof setTimeout> | null>(null);

  // Initialise bounds on first mount (after container is sized).
  useEffect(() => {
    const container = containerRef.current;
    if (!container) return;
    setDebouncedBounds(
      computePaddedBounds(viewportRef.current, container.offsetWidth, container.offsetHeight),
    );
  // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []); // intentional: run once on mount

  const { data: nodesPage } = useNodesInViewport(
    statusPending ? null : (debouncedBounds ?? DEFAULT_VIEWPORT_BOUNDS),
    filterParams,
  );

  useEffect(() => {
    recordSeenStatuses(
      (nodesPage?.result ?? []).flatMap((n) => (n.status ? [n.status] : [])),
    );
  }, [nodesPage, recordSeenStatuses]);

  const visibleDetails = nodesPage?.result ?? [];

  // ── Build xyflow nodes / edges (memoised) ─────────────────────────────────
  // onPeek is stable (useCallback with [setSearchParams] in usePeekState) so
  // including it here does not churn the memo when peekId changes. The memo
  // only re-runs when visibleDetails or onPeek identity changes; onPeek never
  // changes, so the memo is effectively keyed solely on visibleDetails.
  // See design §9 render-stability table.
  const xyNodes = useMemo(
    () => visibleDetails.map((n) => toXyflowNode(n, onPeek)),
    [visibleDetails, onPeek],
  );

  const xyEdges = useMemo(() => {
    const visibleIdSet = new Set(visibleDetails.map((n) => String(n.id)));
    const baseEdges = buildEdgesFromInlineLinks(visibleDetails, visibleIdSet);
    const linkDetailsById = collectLinkDetails(visibleDetails);
    return joinLinkMetadata(baseEdges, linkDetailsById);
  }, [visibleDetails]);

  // ── Controlled xyflow state ───────────────────────────────────────────────
  // We use controlled state so xyflow's local drag deltas apply immediately
  // while the PATCH fires in the background.
  const [nodes, setNodes, onNodesChange] = useNodesState<WorkspaceNode>(xyNodes);
  const [edges, setEdges, onEdgesChange] = useEdgesState<WorkspaceEdge>(xyEdges);

  // Sync server data into xyflow state whenever query results change.
  // reconcileNodes reuses prev references for unchanged nodes so xyflow's
  // internal store sees no updates and skips re-processing. When the entire
  // array is unchanged, reconcileNodes returns the exact prev reference and
  // React's setState functional-updater bails out — no re-render. (#1261)
  useEffect(() => {
    setNodes((prev) => {
      const draggingIds = new Set(prev.filter((n) => n.dragging).map((n) => n.id));
      return reconcileNodes(prev, xyNodes, draggingIds);
    });
  }, [xyNodes, setNodes]);

  useEffect(() => {
    setEdges((prev) => reconcileEdges(prev, xyEdges));
  }, [xyEdges, setEdges]);

  // ── Drag-end handler ──────────────────────────────────────────────────────
  const handleNodeDragStop = useCallback<OnNodeDrag<WorkspaceNode>>(
    (_event, node) => {
      moveNode.mutate({
        id: Number(node.id),
        x: node.position.x,
        y: node.position.y,
      });
    },
    [moveNode],
  );

  // ── Viewport change ───────────────────────────────────────────────────────
  // win #3: viewportRef replaces useState — no re-render on pan/zoom.
  // win #2: saveViewport is folded into the existing debounce timer so the
  //         sessionStorage write fires at most once per VIEWPORT_DEBOUNCE_MS
  //         (~250ms) instead of every xyflow tick (~60Hz).
  const handleViewportChange = useCallback(
    (newViewport: Viewport) => {
      viewportRef.current = newViewport;
      if (debounceTimer.current) clearTimeout(debounceTimer.current);
      debounceTimer.current = setTimeout(() => {
        const container = containerRef.current;
        if (!container) return;
        setDebouncedBounds(
          computePaddedBounds(
            newViewport,
            container.offsetWidth,
            container.offsetHeight,
          ),
        );
        saveViewport(newViewport);
      }, VIEWPORT_DEBOUNCE_MS);
    },
    [],
  );

  // ── CreateNodeDialog state ─────────────────────────────────────────────────
  const [createDialogOpen, setCreateDialogOpen] = useState(false);
  const [createPosition, setCreatePosition]     = useState<{ x: number; y: number } | null>(null);

  // ── Click on empty canvas space → open CreateNodeDialog ───────────────────
  // win #3: reads viewportRef.current instead of viewport state — the handler
  // identity is now stable across pan/zoom (no viewport in deps array).
  const handlePaneClick = useCallback(
    (event: React.MouseEvent) => {
      // Convert screen coordinates to canvas world coordinates.
      const container = containerRef.current;
      if (!container) return;

      const vp        = viewportRef.current;
      const rect      = container.getBoundingClientRect();
      const screenX   = event.clientX - rect.left;
      const screenY   = event.clientY - rect.top;
      const worldX    = (screenX - vp.x) / vp.zoom;
      const worldY    = (screenY - vp.y) / vp.zoom;

      setCreatePosition({ x: worldX, y: worldY });
      setCreateDialogOpen(true);
    },
    [],
  );

  // ── File drop onto canvas blank space ─────────────────────────────────────
  const [isDragOver, setIsDragOver] = useState(false);

  const handleCanvasDragOver = useCallback((e: DragEvent<HTMLDivElement>) => {
    e.preventDefault();
    setIsDragOver(true);
  }, []);

  const handleCanvasDragLeave = useCallback((e: DragEvent<HTMLDivElement>) => {
    e.preventDefault();
    setIsDragOver(false);
  }, []);

  const handleCanvasDrop = useCallback(
    async (e: DragEvent<HTMLDivElement>) => {
      e.preventDefault();
      setIsDragOver(false);

      const file = e.dataTransfer.files?.[0];
      if (!file) return;

      // Compute drop world position.
      const container = containerRef.current;
      if (!container) return;
      const vp     = viewportRef.current;
      const rect   = container.getBoundingClientRect();
      const screenX = e.clientX - rect.left;
      const screenY = e.clientY - rect.top;
      const worldX  = (screenX - vp.x) / vp.zoom;
      const worldY  = (screenY - vp.y) / vp.zoom;

      const nodeType = inferNodeType(file.type);
      const nodeBody = { type: nodeType, name: file.name, x: worldX, y: worldY };
      let created: Awaited<ReturnType<typeof createNode.mutateAsync>>;
      try {
        created = await createNode.mutateAsync(nodeBody as Parameters<typeof createNode.mutateAsync>[0]);
      } catch {
        return;
      }

      try {
        await client.postRaw(
          API.NODES.CONTENT(created.id),
          file,
          file.type || 'application/octet-stream',
        );
        toast.success(`Created node "${file.name}"`);
      } catch (error) {
        toast.error(uploadFailureMessage(file.name, error));
      }
    },
    [createNode, client],
  );

  // ── After create-node from dialog ─────────────────────────────────────────
  const handleNodeCreated = useCallback(
    (id: number) => {
      setCreateDialogOpen(false);
      onPeek(id);
    },
    [onPeek],
  );

  // ── Drag-to-connect (#287) ────────────────────────────────────────────────
  // xyflow fires onConnect when the user drags from a source handle and drops
  // on a target handle. We parse the string ids back to numbers, guard against
  // self-links, then call useLinkNodes. The optimistic edge is added to local
  // state immediately (addEdge) so the UI responds before the PATCH resolves;
  // the adjacency cache invalidation in useLinkNodes' onSuccess reconciles it.
  const handleConnect = useCallback(
    (connection: Connection) => {
      const sourceId = Number(connection.source);
      const targetId = Number(connection.target);

      // Guard: self-links are nonsensical in DiVoid.
      if (connection.source === connection.target) {
        toast.warning('Cannot link a node to itself');
        return;
      }

      // Optimistic local edge — replaced by the server-reconciled set on refetch.
      setEdges((eds) => addEdge(connection, eds));

      linkNodes.mutate({ sourceId, targetId });
    },
    [setEdges, linkNodes],
  );

  // ── Delete edge with undo (#266) ──────────────────────────────────────────
  // xyflow fires onEdgesDelete (via deleteKeyCode='Delete') with the array of
  // edges the user pressed Delete on. We dispatch useUnlinkNodes for each and
  // surface a sonner toast with an Undo action that re-links within ~5 s.
  const handleEdgesDelete = useCallback(
    (deletedEdges: Edge[]) => {
      for (const edge of deletedEdges) {
        const sourceId = Number(edge.source);
        const targetId = Number(edge.target);

        unlinkNodes.mutate(
          { sourceId, targetId },
          {
            onSuccess: () => {
              toast('Link removed', {
                duration: 5000,
                action: {
                  label: 'Undo',
                  onClick: () => {
                    linkNodes.mutate(
                      { sourceId, targetId },
                      {
                        onError: () => {
                          toast.error('Could not restore link. Please try again.');
                        },
                      },
                    );
                  },
                },
              });
            },
          },
        );
      }
    },
    [unlinkNodes, linkNodes],
  );

  // ── Render ────────────────────────────────────────────────────────────────
  return (
    <div
      ref={containerRef}
      className="relative h-full w-full"
      onDragOver={handleCanvasDragOver}
      onDragLeave={handleCanvasDragLeave}
      onDrop={handleCanvasDrop}
    >
      {/* Drop overlay */}
      {isDragOver && (
        <div
          className="pointer-events-none absolute inset-0 z-10 flex items-center justify-center rounded border-2 border-dashed border-primary bg-primary/10"
          aria-live="polite"
          aria-label="Drop file to create node"
        >
          <p className="text-primary font-medium text-sm">Drop file to create node</p>
        </div>
      )}

      {/* Toolbar overlay — filter controls */}
      <div
        className="pointer-events-none absolute top-3 left-3 z-20 flex items-center gap-2"
        aria-label="Workspace filter toolbar"
      >
        <div className="pointer-events-auto flex items-center gap-2">
          <WorkspaceFilterPopover
            label="Type"
            options={typeFilterOptions}
            selected={selectedTypesSet}
            onToggle={toggleType}
            active={typeFilterActive}
            emptyText={typesLoading ? 'Loading types…' : 'No types available'}
          />
          <WorkspaceFilterPopover
            label="Status"
            options={statusFilterOptions}
            selected={selectedStatusesSet}
            onToggle={toggleStatus}
            active={statusFilterActive}
            emptyText="Loading statuses…"
          />
          {statusPending && (
            <span className="rounded px-2 py-0.5 text-xs font-medium bg-muted text-muted-foreground" role="status">
              Loading nodes…
            </span>
          )}
          {/* Truncation badge — shown when the viewport holds more than MAX_VIEWPORT_NODES
              matching nodes. Reads nodesPage.total directly (not result.length) to avoid
              a false positive when the viewport happens to contain exactly 250 rows.
              See DiVoid #1976. */}
          {nodesPage && nodesPage.total > MAX_VIEWPORT_NODES && (
            <span
              className="rounded px-2 py-0.5 text-xs font-medium bg-amber-100 dark:bg-amber-900/30 text-amber-900 dark:text-amber-100"
              role="status"
              aria-label={`Showing ${MAX_VIEWPORT_NODES} of ${nodesPage.total} nodes`}
            >
              Showing {MAX_VIEWPORT_NODES} of {nodesPage.total} — zoom in to see all
            </span>
          )}
        </div>
      </div>

      <ReactFlow
        nodes={nodes}
        edges={edges}
        nodeTypes={nodeTypes}
        edgeTypes={edgeTypes}
        defaultEdgeOptions={defaultEdgeOptions}
        onNodesChange={onNodesChange}
        onEdgesChange={onEdgesChange}
        onConnect={handleConnect}
        onEdgesDelete={handleEdgesDelete}
        onNodeDragStop={handleNodeDragStop}
        onViewportChange={handleViewportChange}
        onPaneClick={handlePaneClick}
        defaultViewport={viewportRef.current}
        colorMode={resolvedTheme === 'dark' ? 'dark' : 'light'}
        fitView={false}
        minZoom={0.1}
        maxZoom={4}
        nodesConnectable={true}
        connectionMode={ConnectionMode.Loose}
        deleteKeyCode="Delete"
        onlyRenderVisibleElements
        elevateNodesOnSelect={false}
        elevateEdgesOnSelect={false}
      >
        <Background />
        <Controls />
        <MiniMap
          nodeColor={miniMapNodeColor}
          pannable
          zoomable
        />
      </ReactFlow>

      {/* Create node dialog (pre-filled with click position) */}
      <CreateNodeDialog
        open={createDialogOpen}
        onOpenChange={setCreateDialogOpen}
        onCreated={handleNodeCreated}
        initialPosition={createPosition ?? undefined}
      />
    </div>
  );
}
