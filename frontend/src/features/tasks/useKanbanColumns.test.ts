import { describe, it, expect } from 'vitest';
import { renderHook } from '@testing-library/react';
import type { NodeDetails } from '@/types/divoid';
import { useKanbanColumns } from './useKanbanColumns';

const LIFECYCLE = ['new', 'open', 'in-progress', 'closed'];

function columnsFor(
  tasks: NodeDetails[],
  selectedStatuses: string[],
  optimisticOverrides = new Map<number, string>(),
  declaredStatuses: readonly string[] = LIFECYCLE,
) {
  return renderHook(() =>
    useKanbanColumns({ tasks, selectedStatuses, declaredStatuses, optimisticOverrides }),
  ).result.current;
}

function summary(columns: ReturnType<typeof columnsFor>) {
  return columns.map((c) => [c.status, c.tasks.map((t) => t.id)]);
}

describe('useKanbanColumns', () => {
  it('useKanbanColumns gives a column to every status present in the fetched tasks', () => {
    const columns = columnsFor(
      [
        { id: 1, type: 'task', name: 'A', status: 'open' },
        { id: 2, type: 'task', name: 'B', status: 'wontfix' },
        { id: 3, type: 'task', name: 'C', status: 'blocked' },
        { id: 4, type: 'task', name: 'D', status: 'superseded' },
        { id: 5, type: 'task', name: 'E', status: 'blocked' },
      ],
      ['new', 'open', 'in-progress'],
    );

    expect(summary(columns)).toEqual([
      ['new', []],
      ['open', [1]],
      ['in-progress', []],
      ['blocked', [3, 5]],
      ['superseded', [4]],
      ['wontfix', [2]],
    ]);
  });

  it('useKanbanColumns shows tasks without status in a no-status column', () => {
    const columns = columnsFor(
      [
        { id: 1, type: 'task', name: 'Unset', status: null },
        { id: 2, type: 'task', name: 'Empty', status: '' },
        { id: 3, type: 'task', name: 'Open', status: 'open' },
        { id: 4, type: 'task', name: 'Blocked', status: 'blocked' },
      ],
      ['open'],
    );

    expect(summary(columns)).toEqual([
      ['open', [3]],
      ['blocked', [4]],
      [null, [2, 1]],
    ]);
  });

  it('gives every declared status a column under "All", followed by the present undeclared statuses', () => {
    const columns = columnsFor(
      [
        { id: 1, type: 'task', name: 'A', status: 'cancelled' },
        { id: 2, type: 'task', name: 'B', status: 'closed' },
      ],
      [],
    );

    expect(summary(columns)).toEqual([
      ['new', []],
      ['open', []],
      ['in-progress', []],
      ['closed', [2]],
      ['cancelled', [1]],
    ]);
  });

  it('useKanbanColumns builds columns from the present statuses by name when nothing is declared', () => {
    const columns = columnsFor(
      [
        { id: 1, type: 'task', name: 'A', status: 'open' },
        { id: 2, type: 'task', name: 'B', status: 'blocked' },
        { id: 3, type: 'task', name: 'C', status: null },
      ],
      [],
      new Map(),
      [],
    );

    expect(summary(columns)).toEqual([
      ['blocked', [2]],
      ['open', [1]],
      [null, [3]],
    ]);
  });

  it('useKanbanColumns places a present unselected declared status at its lifecycle position', () => {
    const columns = columnsFor(
      [
        { id: 1, type: 'task', name: 'A', status: 'closed' },
        { id: 2, type: 'task', name: 'B', status: 'new' },
      ],
      ['new', 'in-progress'],
    );

    expect(summary(columns)).toEqual([
      ['new', [2]],
      ['in-progress', []],
      ['closed', [1]],
    ]);
  });

  it('useKanbanColumns follows the declared order, not name order', () => {
    const columns = columnsFor([], [], new Map(), ['zeta', 'alpha', 'mid']);

    expect(columns.map((c) => c.status)).toEqual(['zeta', 'alpha', 'mid']);
  });

  it('moves a card into the off-list column its optimistic override names', () => {
    const columns = columnsFor(
      [
        { id: 1, type: 'task', name: 'A', status: 'open' },
        { id: 2, type: 'task', name: 'B', status: 'blocked' },
      ],
      ['open'],
      new Map([[1, 'blocked']]),
    );

    expect(summary(columns)).toEqual([
      ['open', []],
      ['blocked', [1, 2]],
    ]);
  });
});
