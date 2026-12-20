import { StrictMode } from 'react';
import { describe, it, expect, vi, afterEach } from 'vitest';
import { renderHook, act } from '@testing-library/react';
import {
  EMPTY_STATUS_VOCABULARY,
  buildStatusVocabulary,
} from '@/features/vocabulary/statusVocabulary';
import { lifecycleVocabulary } from '@/features/vocabulary/lifecycleFixtures';
import { useTaskStatusFilter } from './useTaskStatusFilter';

afterEach(() => {
  sessionStorage.clear();
});

describe('useTaskStatusFilter', () => {
  it('useTaskStatusFilter selects every non-terminal declared status by default', () => {
    const { result } = renderHook(() => useTaskStatusFilter(lifecycleVocabulary));

    expect(result.current.statusOptions).toEqual([
      'new',
      'open',
      'in-progress',
      'cancelled',
      'closed',
    ]);
    expect(result.current.selectedStatuses).toEqual(['new', 'open', 'in-progress']);
    expect(result.current.statusParam).toBe('new,open,in-progress');
    expect(result.current.filterActive).toBe(false);
  });

  it('useTaskStatusFilter defaults to All when the vocabulary declares nothing', () => {
    const { result } = renderHook(() => useTaskStatusFilter(EMPTY_STATUS_VOCABULARY));

    expect(result.current.statusOptions).toEqual([]);
    expect(result.current.selectedStatuses).toEqual([]);
    expect(result.current.allSelected).toBe(true);
    expect(result.current.statusParam).toBeUndefined();
    expect(result.current.filterActive).toBe(false);
  });

  it('useTaskStatusFilter keeps a persisted status outside the declared statuses', () => {
    sessionStorage.setItem('divoid.tasks.statusFilter', JSON.stringify(['blocked', 'open']));

    const { result } = renderHook(() => useTaskStatusFilter(lifecycleVocabulary));

    expect(result.current.selectedStatuses).toEqual(['blocked', 'open']);
    expect(result.current.statusParam).toBe('blocked,open');
    expect(result.current.statusOptions).toEqual([
      'new',
      'open',
      'in-progress',
      'cancelled',
      'closed',
      'blocked',
    ]);
    expect(result.current.filterActive).toBe(true);
  });

  it('offers recorded seen statuses as pills and keeps them across a remount', () => {
    const first = renderHook(() => useTaskStatusFilter(lifecycleVocabulary));

    act(() => {
      first.result.current.recordSeenStatuses(['wontfix', 'open', 'blocked', 'blocked']);
    });

    expect(first.result.current.statusOptions).toEqual([
      'new',
      'open',
      'in-progress',
      'cancelled',
      'closed',
      'blocked',
      'wontfix',
    ]);
    expect(first.result.current.selectedStatuses).toEqual(['new', 'open', 'in-progress']);
    first.unmount();

    const second = renderHook(() => useTaskStatusFilter(lifecycleVocabulary));
    expect(second.result.current.statusOptions).toContain('wontfix');
    expect(second.result.current.statusOptions).toContain('blocked');
  });

  it('offers the seen statuses as pills when nothing is declared', () => {
    const { result } = renderHook(() => useTaskStatusFilter(EMPTY_STATUS_VOCABULARY));

    act(() => {
      result.current.recordSeenStatuses(['open', 'blocked']);
    });

    expect(result.current.statusOptions).toEqual(['blocked', 'open']);
    expect(result.current.selectedStatuses).toEqual([]);
  });

  it('toggleStatus starts from the default selection and persists the result', () => {
    const { result } = renderHook(() => useTaskStatusFilter(lifecycleVocabulary));

    act(() => {
      result.current.toggleStatus('open');
    });

    expect(result.current.selectedStatuses).toEqual(['new', 'in-progress']);
    expect(result.current.filterActive).toBe(true);
    expect(JSON.parse(sessionStorage.getItem('divoid.tasks.statusFilter') ?? 'null')).toEqual([
      'new',
      'in-progress',
    ]);
  });

  it('selectAll clears the selection, omits the parameter and persists "All"', () => {
    const { result } = renderHook(() => useTaskStatusFilter(lifecycleVocabulary));

    act(() => {
      result.current.selectAll();
    });

    expect(result.current.allSelected).toBe(true);
    expect(result.current.selectedStatuses).toEqual([]);
    expect(result.current.statusParam).toBeUndefined();
    expect(sessionStorage.getItem('divoid.tasks.statusFilter')).toBe('[]');
  });

  it('persists a toggle and a seen status once each under StrictMode, so no write sits in an updater', () => {
    const { result } = renderHook(() => useTaskStatusFilter(lifecycleVocabulary), {
      wrapper: StrictMode,
    });
    const setItem = vi.spyOn(Storage.prototype, 'setItem');

    act(() => {
      result.current.toggleStatus('closed');
    });
    act(() => {
      result.current.recordSeenStatuses(['blocked']);
    });

    const writes = setItem.mock.calls.map(([key]) => key);
    setItem.mockRestore();
    expect(writes.filter((key) => key === 'divoid.tasks.statusFilter')).toHaveLength(1);
    expect(writes.filter((key) => key === 'divoid.tasks.statusFilter.known')).toHaveLength(1);
  });

  it('derives its default from a vocabulary whose lifecycle order differs from name order', () => {
    const vocabulary = buildStatusVocabulary(
      [
        { id: 1, name: 'zeta', linkDetails: [{ sourceId: 1, targetId: 9, linkType: 'None', context: null }] },
        {
          id: 2,
          name: 'alpha',
          linkDetails: [
            { sourceId: 2, targetId: 9, linkType: 'None', context: null },
            { sourceId: 2, targetId: 1, linkType: 'Unidirectional', context: 'follows' },
          ],
        },
      ],
      [{ id: 9, name: 'type: task' }],
    );
    const { result } = renderHook(() => useTaskStatusFilter(vocabulary));

    expect(result.current.statusOptions).toEqual(['zeta', 'alpha']);
    expect(result.current.selectedStatuses).toEqual(['zeta']);
  });
});
