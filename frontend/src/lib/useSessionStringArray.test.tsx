// @vitest-environment happy-dom
import { describe, it, expect, vi, afterEach } from 'vitest';
import { act, renderHook } from '@testing-library/react';
import { StrictMode } from 'react';
import { appendUnseen, useSessionStringArray } from './useSessionStringArray';

afterEach(() => {
  vi.restoreAllMocks();
  sessionStorage.clear();
});

describe('useSessionStringArray', () => {
  it('writes nothing until a list is set, then stores each change', () => {
    const setItem = vi.spyOn(sessionStorage, 'setItem');
    const { result } = renderHook(() => useSessionStringArray('k'), { wrapper: StrictMode });

    expect(result.current[0]).toBeNull();
    expect(setItem).not.toHaveBeenCalled();

    act(() => result.current[1](['a']));

    expect(sessionStorage.getItem('k')).toBe('["a"]');
  });

  it('reads the stored list on mount', () => {
    sessionStorage.setItem('k', '["x","y"]');

    const { result } = renderHook(() => useSessionStringArray('k'));

    expect(result.current[0]).toEqual(['x', 'y']);
  });

  it.each(['not json', '{"a":1}', '[1,2]'])('treats the stored value %s as nothing stored', (raw) => {
    sessionStorage.setItem('k', raw);

    const { result } = renderHook(() => useSessionStringArray('k'));

    expect(result.current[0]).toBeNull();
  });

  it('keeps the list in memory when sessionStorage refuses the write', () => {
    vi.spyOn(sessionStorage, 'setItem').mockImplementation(() => {
      throw new Error('quota');
    });
    const { result } = renderHook(() => useSessionStringArray('k'));

    act(() => result.current[1](['a']));

    expect(result.current[0]).toEqual(['a']);
  });

  it('appendUnseen appends each new value once and keeps the reference otherwise', () => {
    const list = ['a'];

    expect(appendUnseen(list, ['b', 'a', 'b'])).toEqual(['a', 'b']);
    expect(appendUnseen(list, ['a'])).toBe(list);
  });
});
