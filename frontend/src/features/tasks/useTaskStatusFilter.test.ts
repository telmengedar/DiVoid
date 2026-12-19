import { describe, it, expect, afterEach } from 'vitest';
import { renderHook, act } from '@testing-library/react';
import { useTaskStatusFilter } from './useTaskStatusFilter';

afterEach(() => {
  sessionStorage.clear();
});

describe('useTaskStatusFilter', () => {
  it('useTaskStatusFilter keeps a persisted status outside the base list', () => {
    sessionStorage.setItem('divoid.tasks.statusFilter', JSON.stringify(['blocked', 'open']));

    const { result } = renderHook(() => useTaskStatusFilter());

    expect(result.current.selectedStatuses).toEqual(['blocked', 'open']);
    expect(result.current.statusParam).toBe('blocked,open');
    expect(result.current.statusOptions).toEqual([
      'new',
      'open',
      'in-progress',
      'closed',
      'fixed',
      'blocked',
    ]);
  });

  it('offers recorded seen statuses as pills and keeps them across a remount', () => {
    const first = renderHook(() => useTaskStatusFilter());

    act(() => {
      first.result.current.recordSeenStatuses(['wontfix', 'open', 'blocked', 'blocked']);
    });

    expect(first.result.current.statusOptions).toEqual([
      'new',
      'open',
      'in-progress',
      'closed',
      'fixed',
      'blocked',
      'wontfix',
    ]);
    first.unmount();

    const second = renderHook(() => useTaskStatusFilter());
    expect(second.result.current.statusOptions).toContain('wontfix');
    expect(second.result.current.statusOptions).toContain('blocked');
  });

  it('selectAll clears the selection, omits the parameter and persists "All"', () => {
    const { result } = renderHook(() => useTaskStatusFilter());

    act(() => {
      result.current.selectAll();
    });

    expect(result.current.allSelected).toBe(true);
    expect(result.current.selectedStatuses).toEqual([]);
    expect(result.current.statusParam).toBeUndefined();
    expect(sessionStorage.getItem('divoid.tasks.statusFilter')).toBe('[]');
  });
});
