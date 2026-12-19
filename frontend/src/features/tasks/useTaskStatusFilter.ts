import { useState, useCallback, useMemo } from 'react';
import { orderStatuses } from './taskStatusOrder';

/** Status pills always offered in the task list, in display order; statuses seen in data join them. */
export const TASK_FILTER_STATUSES = ['new', 'open', 'in-progress', 'closed', 'fixed'] as const;

/** Statuses left out of the default selection because they mark finished work. */
export const TASK_FILTER_DEFAULT_EXCLUDED = new Set<string>(['closed', 'fixed']);

/** Selection used when nothing is persisted: every base pill except the finished ones. */
export const TASK_FILTER_DEFAULT_SELECTION: string[] = TASK_FILTER_STATUSES.filter(
  (s) => !TASK_FILTER_DEFAULT_EXCLUDED.has(s),
);

const STORAGE_KEY = 'divoid.tasks.statusFilter';
const KNOWN_STORAGE_KEY = 'divoid.tasks.statusFilter.known';

function loadStringArray(key: string): string[] | null {
  try {
    const raw = sessionStorage.getItem(key);
    if (raw) {
      const parsed: unknown = JSON.parse(raw);
      if (Array.isArray(parsed) && parsed.every((v): v is string => typeof v === 'string')) {
        return parsed;
      }
    }
  } catch {
    return null;
  }
  return null;
}

function saveStringArray(key: string, values: string[]): void {
  try {
    sessionStorage.setItem(key, JSON.stringify(values));
  } catch {
    return;
  }
}

/** Status filter state of the task list, persisted to sessionStorage for the tab's lifetime. */
export interface TaskStatusFilter {
  /** Selected status values; an empty selection means "All". */
  selectedStatuses: string[];
  /** Pills to offer: the base pills, statuses seen in fetched data and selected values, in display order. */
  statusOptions: string[];
  /** True when the selection is "All", so no status parameter is sent. */
  allSelected: boolean;
  /** Toggle a single status value on or off. */
  toggleStatus: (value: string) => void;
  /** Switch to "All" by clearing the selection. */
  selectAll: () => void;
  /** Remember statuses present in fetched tasks so they stay offered as pills. */
  recordSeenStatuses: (values: readonly string[]) => void;
  /** The `?status=` value as a comma list, or undefined under "All" so the parameter is omitted. */
  statusParam: string | undefined;
  /** True when the selection differs from the default. */
  filterActive: boolean;
}

/**
 * Status pill state for the task list: selection, offered pills and the derived API parameter.
 * @returns The current filter state and its actions.
 */
export function useTaskStatusFilter(): TaskStatusFilter {
  const [selectedStatuses, setSelectedStatuses] = useState<string[]>(
    () => loadStringArray(STORAGE_KEY) ?? TASK_FILTER_DEFAULT_SELECTION,
  );
  const [knownStatuses, setKnownStatuses] = useState<string[]>(
    () => loadStringArray(KNOWN_STORAGE_KEY) ?? [],
  );

  const toggleStatus = useCallback((value: string) => {
    setSelectedStatuses((prev) => {
      const next = prev.includes(value)
        ? prev.filter((v) => v !== value)
        : [...prev, value];
      saveStringArray(STORAGE_KEY, next);
      return next;
    });
  }, []);

  const selectAll = useCallback(() => {
    saveStringArray(STORAGE_KEY, []);
    setSelectedStatuses([]);
  }, []);

  const recordSeenStatuses = useCallback((values: readonly string[]) => {
    setKnownStatuses((prev) => {
      const unseen = values.filter((v) => !prev.includes(v));
      if (unseen.length === 0) return prev;
      const next = [...prev, ...new Set(unseen)];
      saveStringArray(KNOWN_STORAGE_KEY, next);
      return next;
    });
  }, []);

  const statusOptions = useMemo(
    () =>
      orderStatuses(
        [...TASK_FILTER_STATUSES, ...knownStatuses, ...selectedStatuses],
        TASK_FILTER_STATUSES,
      ),
    [knownStatuses, selectedStatuses],
  );

  const allSelected = selectedStatuses.length === 0;
  const statusParam = allSelected ? undefined : selectedStatuses.join(',');

  const filterActive =
    selectedStatuses.length !== TASK_FILTER_DEFAULT_SELECTION.length ||
    !TASK_FILTER_DEFAULT_SELECTION.every((s) => selectedStatuses.includes(s));

  return {
    selectedStatuses,
    statusOptions,
    allSelected,
    toggleStatus,
    selectAll,
    recordSeenStatuses,
    statusParam,
    filterActive,
  };
}
