import { describe, it, expect } from 'vitest';
import { renderHook } from '@testing-library/react';
import type { NodeDetails } from '@/types/divoid';
import { useKanbanColumns } from './useKanbanColumns';

function columnsFor(
  tasks: NodeDetails[],
  selectedStatuses: string[],
  optimisticOverrides = new Map<number, string>(),
) {
  return renderHook(() => useKanbanColumns({ tasks, selectedStatuses, optimisticOverrides }))
    .result.current;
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

  it('gives every base status a column under "All", followed by the present off-list statuses', () => {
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
