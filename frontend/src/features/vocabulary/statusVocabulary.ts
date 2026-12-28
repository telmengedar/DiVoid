import type { NodeLink } from '@/types/divoid';

const TYPE_DOC_PREFIX = 'type: ';
const FOLLOWS_CONTEXT = 'follows';

/** A node of the vocabulary reads; `linkDetails` carries its incident edges. */
export interface VocabularyNode {
  id: number;
  name: string;
  linkDetails?: NodeLink[];
}

/** What the graph declares for one node type. */
export interface TypeStatuses {
  /** Declared statuses in lifecycle order: chained ones by depth then name, the rest by name. */
  ordered: readonly string[];
  /** Declared statuses with a predecessor and no successor: finished work. */
  terminal: ReadonlySet<string>;
}

/** Status vocabulary read from the graph, queried per node type. */
export interface StatusVocabulary {
  /** Declared statuses of a type; empty when the graph declares none. */
  forType: (type: string) => TypeStatuses;
  /** Declared statuses of all types in one lifecycle order, with every type's terminal statuses. */
  acrossTypes: TypeStatuses;
  /** True when no type has a declared status. */
  isEmpty: boolean;
}

const NO_STATUSES: TypeStatuses = { ordered: [], terminal: new Set() };

/** Vocabulary of an instance that declares nothing, or whose read failed. */
export const EMPTY_STATUS_VOCABULARY: StatusVocabulary = {
  forType: () => NO_STATUSES,
  acrossTypes: NO_STATUSES,
  isEmpty: true,
};

function compareNames(a: string, b: string): number {
  return a.localeCompare(b);
}

function isOnCycle(start: string, predecessors: Map<string, Set<string>>): boolean {
  const visited = new Set<string>();
  const pending = [...(predecessors.get(start) ?? [])];
  while (pending.length > 0) {
    const current = pending.pop() as string;
    if (current === start) return true;
    if (visited.has(current)) continue;
    visited.add(current);
    pending.push(...(predecessors.get(current) ?? []));
  }
  return false;
}

function deriveTypeStatuses(names: Set<string>, follows: [string, string][]): TypeStatuses {
  const link = (edges: [string, string][]) => {
    const predecessors = new Map<string, Set<string>>([...names].map((n) => [n, new Set()]));
    const successors = new Map<string, Set<string>>([...names].map((n) => [n, new Set()]));
    for (const [follower, predecessor] of edges) {
      predecessors.get(follower)?.add(predecessor);
      successors.get(predecessor)?.add(follower);
    }
    return { predecessors, successors };
  };

  const inSet = follows.filter(([f, p]) => names.has(f) && names.has(p));
  const cyclic = new Set(
    [...names].filter((n) => isOnCycle(n, link(inSet).predecessors)),
  );
  const { predecessors, successors } = link(
    inSet.filter(([f, p]) => !cyclic.has(f) && !cyclic.has(p)),
  );

  const depths = new Map<string, number>();
  const depthOf = (name: string): number => {
    const known = depths.get(name);
    if (known !== undefined) return known;
    const preds = [...(predecessors.get(name) ?? [])];
    const depth = preds.length === 0 ? 0 : 1 + Math.max(...preds.map(depthOf));
    depths.set(name, depth);
    return depth;
  };

  const chained = [...names].filter(
    (n) => (predecessors.get(n)?.size ?? 0) + (successors.get(n)?.size ?? 0) > 0,
  );
  const unchained = [...names].filter((n) => !chained.includes(n));
  chained.sort((a, b) => depthOf(a) - depthOf(b) || compareNames(a, b));
  unchained.sort(compareNames);

  const terminal = new Set(
    chained.filter((n) => (predecessors.get(n)?.size ?? 0) > 0 && (successors.get(n)?.size ?? 0) === 0),
  );
  return { ordered: [...chained, ...unchained], terminal };
}

/**
 * Derives each type's declared statuses, lifecycle order and terminal set from graph reads.
 * A status is declared for a type when it is linked to the documentation node `type: <type>`;
 * an edge with context `follows` from one status to another makes the target its predecessor.
 * Statuses on a `follows` cycle are treated as unchained, and equal names are one value.
 * @param statusNodes Nodes of type `status`, with their link details.
 * @param typeDocs Documentation nodes named `type: <type>`.
 * @returns A vocabulary answering per type.
 */
export function buildStatusVocabulary(
  statusNodes: readonly VocabularyNode[],
  typeDocs: readonly VocabularyNode[],
): StatusVocabulary {
  const typeByDocId = new Map<number, string>();
  for (const doc of typeDocs) {
    if (doc.name.startsWith(TYPE_DOC_PREFIX)) {
      typeByDocId.set(doc.id, doc.name.slice(TYPE_DOC_PREFIX.length).trim());
    }
  }
  const nameById = new Map(statusNodes.map((n) => [n.id, n.name]));

  const declaredIds = new Map<string, Set<number>>();
  const followsEdges = new Map<string, [number, number]>();
  for (const node of statusNodes) {
    for (const edge of node.linkDetails ?? []) {
      const otherId = edge.sourceId === node.id ? edge.targetId : edge.sourceId;
      const type = typeByDocId.get(otherId);
      if (type !== undefined) {
        declaredIds.set(type, (declaredIds.get(type) ?? new Set()).add(node.id));
      } else if (
        edge.context === FOLLOWS_CONTEXT &&
        nameById.has(edge.sourceId) &&
        nameById.has(edge.targetId)
      ) {
        followsEdges.set(`${edge.sourceId}>${edge.targetId}`, [edge.sourceId, edge.targetId]);
      }
    }
  }

  const byType = new Map<string, TypeStatuses>();
  const allNames = new Set<string>();
  const allEdges: [string, string][] = [];
  const allTerminal = new Set<string>();
  for (const [type, ids] of declaredIds) {
    const edges: [string, string][] = [...followsEdges.values()]
      .filter(([source, target]) => ids.has(source) && ids.has(target))
      .map(([source, target]) => [nameById.get(source) as string, nameById.get(target) as string]);
    const names = new Set([...ids].map((id) => nameById.get(id) as string));
    const statuses = deriveTypeStatuses(names, edges);
    byType.set(type, statuses);
    names.forEach((name) => allNames.add(name));
    allEdges.push(...edges);
    statuses.terminal.forEach((name) => allTerminal.add(name));
  }

  return {
    forType: (type) => byType.get(type) ?? NO_STATUSES,
    acrossTypes: {
      ordered: deriveTypeStatuses(allNames, allEdges).ordered,
      terminal: allTerminal,
    },
    isEmpty: byType.size === 0,
  };
}

/**
 * Declared statuses in their order, followed by every other non-empty status by name.
 * @param declared Declared statuses in lifecycle order.
 * @param extra Further statuses, such as those seen in fetched data.
 * @returns The distinct statuses to offer.
 */
export function mergeStatuses(declared: readonly string[], extra: Iterable<string>): string[] {
  const known = new Set(declared);
  const rest = [...new Set(extra)].filter((s) => s !== '' && !known.has(s)).sort(compareNames);
  return [...declared, ...rest];
}
