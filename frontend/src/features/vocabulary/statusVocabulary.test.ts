import { describe, it, expect } from 'vitest';
import type { NodeLink } from '@/types/divoid';
import {
  buildStatusVocabulary,
  mergeStatuses,
  EMPTY_STATUS_VOCABULARY,
  type VocabularyNode,
} from './statusVocabulary';
import { lifecycleVocabulary } from './lifecycleFixtures';

const TASK_DOC: VocabularyNode = { id: 900, name: 'type: task' };
const BUG_DOC: VocabularyNode = { id: 901, name: 'type: bug' };

const declares = (statusId: number, docId: number): NodeLink => ({
  sourceId: statusId,
  targetId: docId,
  linkType: 'None',
  context: null,
});
const follows = (follower: number, predecessor: number): NodeLink => ({
  sourceId: follower,
  targetId: predecessor,
  linkType: 'Unidirectional',
  context: 'follows',
});

function statusNodes(
  specs: { id: number; name: string }[],
  edges: NodeLink[],
): VocabularyNode[] {
  return specs.map((spec) => ({
    ...spec,
    linkDetails: edges.filter((e) => e.sourceId === spec.id || e.targetId === spec.id),
  }));
}

describe('statusVocabulary', () => {
  it('statusVocabulary orders declared statuses by follows depth then name', () => {
    const edges = [
      declares(1, 900),
      declares(2, 900),
      declares(3, 900),
      declares(4, 900),
      declares(5, 900),
      follows(2, 1),
      follows(3, 2),
      follows(4, 3),
      follows(5, 3),
    ];
    const vocabulary = buildStatusVocabulary(
      statusNodes(
        [
          { id: 1, name: 'zeta' },
          { id: 2, name: 'mid' },
          { id: 3, name: 'alpha' },
          { id: 4, name: 'omega' },
          { id: 5, name: 'beta' },
        ],
        edges,
      ),
      [TASK_DOC],
    );

    expect(vocabulary.forType('task').ordered).toEqual(['zeta', 'mid', 'alpha', 'beta', 'omega']);
  });

  it('statusVocabulary places a status after the deepest of its several predecessors', () => {
    const edges = [
      declares(1, 900),
      declares(2, 900),
      declares(3, 900),
      declares(4, 900),
      follows(2, 1),
      follows(3, 2),
      follows(4, 1),
      follows(4, 3),
    ];
    const vocabulary = buildStatusVocabulary(
      statusNodes(
        [
          { id: 1, name: 'zeta' },
          { id: 2, name: 'mid' },
          { id: 3, name: 'alpha' },
          { id: 4, name: 'beta' },
        ],
        edges,
      ),
      [TASK_DOC],
    );

    expect(vocabulary.forType('task').ordered).toEqual(['zeta', 'mid', 'alpha', 'beta']);
  });

  it('statusVocabulary orders the lifecycle fixture by lifecycle, not by name', () => {
    expect(lifecycleVocabulary.forType('task').ordered).toEqual([
      'new',
      'open',
      'in-progress',
      'cancelled',
      'closed',
    ]);
  });

  it('statusVocabulary marks a status with a predecessor and no successor as terminal', () => {
    const task = lifecycleVocabulary.forType('task');

    expect([...task.terminal].sort()).toEqual(['cancelled', 'closed']);
  });

  it('statusVocabulary does not mark a lone declared status as terminal and lists it after the chain', () => {
    const edges = [declares(1, 900), declares(2, 900), declares(3, 900), follows(2, 1)];
    const vocabulary = buildStatusVocabulary(
      statusNodes(
        [
          { id: 1, name: 'start' },
          { id: 2, name: 'finish' },
          { id: 3, name: 'aside' },
        ],
        edges,
      ),
      [TASK_DOC],
    );

    const task = vocabulary.forType('task');
    expect(task.ordered).toEqual(['start', 'finish', 'aside']);
    expect([...task.terminal]).toEqual(['finish']);
  });

  it('statusVocabulary treats statuses in a follows cycle as unchained', () => {
    const edges = [
      declares(1, 900),
      declares(2, 900),
      declares(3, 900),
      declares(4, 900),
      follows(1, 2),
      follows(2, 1),
      follows(4, 3),
    ];
    const vocabulary = buildStatusVocabulary(
      statusNodes(
        [
          { id: 1, name: 'ping' },
          { id: 2, name: 'pong' },
          { id: 3, name: 'base' },
          { id: 4, name: 'next' },
        ],
        edges,
      ),
      [TASK_DOC],
    );

    const task = vocabulary.forType('task');
    expect(task.ordered).toEqual(['base', 'next', 'ping', 'pong']);
    expect([...task.terminal]).toEqual(['next']);
  });

  it('statusVocabulary treats a status that follows itself as unchained', () => {
    const vocabulary = buildStatusVocabulary(
      statusNodes([{ id: 1, name: 'loop' }], [declares(1, 900), follows(1, 1)]),
      [TASK_DOC],
    );

    expect(vocabulary.forType('task').ordered).toEqual(['loop']);
    expect(vocabulary.forType('task').terminal.size).toBe(0);
  });

  it('statusVocabulary applies a follows edge only to types that declare both of its ends', () => {
    const edges = [declares(1, 900), declares(2, 900), declares(1, 901), follows(2, 1)];
    const vocabulary = buildStatusVocabulary(
      statusNodes(
        [
          { id: 1, name: 'open' },
          { id: 2, name: 'closed' },
        ],
        edges,
      ),
      [TASK_DOC, BUG_DOC],
    );

    expect(vocabulary.forType('task').ordered).toEqual(['open', 'closed']);
    expect([...vocabulary.forType('task').terminal]).toEqual(['closed']);
    expect(vocabulary.forType('bug').ordered).toEqual(['open']);
    expect(vocabulary.forType('bug').terminal.size).toBe(0);
  });

  it('statusVocabulary collapses status nodes with the same name into one value', () => {
    const edges = [declares(1, 900), declares(2, 900), declares(3, 900), follows(2, 1), follows(3, 1)];
    const vocabulary = buildStatusVocabulary(
      statusNodes(
        [
          { id: 1, name: 'open' },
          { id: 2, name: 'done' },
          { id: 3, name: 'done' },
        ],
        edges,
      ),
      [TASK_DOC],
    );

    expect(vocabulary.forType('task').ordered).toEqual(['open', 'done']);
  });

  it('statusVocabulary reads a declaring edge in either direction', () => {
    const vocabulary = buildStatusVocabulary(
      statusNodes([{ id: 1, name: 'open' }], [{ ...declares(1, 900), sourceId: 900, targetId: 1 }]),
      [TASK_DOC],
    );

    expect(vocabulary.forType('task').ordered).toEqual(['open']);
  });

  it('statusVocabulary declares nothing for a type without a documentation node or links', () => {
    const vocabulary = buildStatusVocabulary(
      statusNodes([{ id: 1, name: 'open' }], [declares(1, 900)]),
      [TASK_DOC],
    );

    expect(vocabulary.forType('task').ordered).toEqual(['open']);
    expect(vocabulary.forType('bug').ordered).toEqual([]);
    expect(buildStatusVocabulary([{ id: 1, name: 'open' }], [TASK_DOC]).forType('task').ordered).toEqual(
      [],
    );
    expect(EMPTY_STATUS_VOCABULARY.forType('task').ordered).toEqual([]);
  });

  it('statusVocabulary joins the declared statuses of all types in one lifecycle order', () => {
    const edges = [
      declares(1, 900),
      declares(2, 900),
      declares(2, 901),
      declares(3, 901),
      follows(2, 1),
      follows(3, 2),
      follows(1, 4),
    ];
    const vocabulary = buildStatusVocabulary(
      statusNodes(
        [
          { id: 1, name: 'zeta' },
          { id: 2, name: 'mid' },
          { id: 3, name: 'alpha' },
          { id: 4, name: 'undeclared' },
        ],
        edges,
      ),
      [TASK_DOC, BUG_DOC],
    );

    expect(vocabulary.acrossTypes.ordered).toEqual(['zeta', 'mid', 'alpha']);
    expect([...vocabulary.acrossTypes.terminal].sort()).toEqual(['alpha', 'mid']);
    expect(EMPTY_STATUS_VOCABULARY.acrossTypes.ordered).toEqual([]);
  });

  it('statusVocabulary is empty only when no type has a declared status', () => {
    expect(EMPTY_STATUS_VOCABULARY.isEmpty).toBe(true);
    expect(buildStatusVocabulary([{ id: 1, name: 'open' }], [{ id: 9, name: 'type: task' }]).isEmpty).toBe(true);
    expect(lifecycleVocabulary.isEmpty).toBe(false);
  });

  it('mergeStatuses appends the other statuses by name and drops empty ones', () => {
    expect(mergeStatuses(['b', 'a'], ['z', 'a', '', 'c', 'z'])).toEqual(['b', 'a', 'c', 'z']);
  });
});
