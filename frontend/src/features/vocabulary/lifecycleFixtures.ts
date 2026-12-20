import type { NodeLink } from '@/types/divoid';
import { buildStatusVocabulary, type VocabularyNode } from './statusVocabulary';

const TASK_DOC_ID = 32;
const BUG_DOC_ID = 33;

const edge = (sourceId: number, targetId: number, context: string | null = null): NodeLink => ({
  sourceId,
  targetId,
  linkType: context === null ? 'None' : 'Unidirectional',
  context,
});

const allEdges: NodeLink[] = [
  edge(39, 43976, 'follows'),
  edge(40, 39, 'follows'),
  edge(41, 40, 'follows'),
  edge(42, 40, 'follows'),
  edge(43976, TASK_DOC_ID),
  edge(39, TASK_DOC_ID),
  edge(40, TASK_DOC_ID),
  edge(41, TASK_DOC_ID),
  edge(42, TASK_DOC_ID),
  edge(43976, BUG_DOC_ID),
];

const statusNode = (id: number, name: string): VocabularyNode => ({
  id,
  name,
  linkDetails: allEdges.filter((e) => e.sourceId === id || e.targetId === id),
});

/** Status nodes of the lifecycle `new -> open -> in-progress -> closed | cancelled`; its name order differs from its lifecycle order. */
export const LIFECYCLE_STATUS_NODES: VocabularyNode[] = [
  statusNode(43976, 'new'),
  statusNode(39, 'open'),
  statusNode(40, 'in-progress'),
  statusNode(41, 'closed'),
  statusNode(42, 'cancelled'),
];

/** Type documentation nodes of the fixture graph; `task` declares all five statuses, `bug` only `new`. */
export const LIFECYCLE_TYPE_DOCS: VocabularyNode[] = [
  { id: TASK_DOC_ID, name: 'type: task' },
  { id: BUG_DOC_ID, name: 'type: bug' },
];

/** Vocabulary built from the lifecycle fixtures. */
export const lifecycleVocabulary = buildStatusVocabulary(LIFECYCLE_STATUS_NODES, LIFECYCLE_TYPE_DOCS);
