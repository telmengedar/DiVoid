import { useCallback, useMemo } from 'react';
import { mergeStatuses, type StatusVocabulary } from '@/features/vocabulary/statusVocabulary';
import { appendUnseen, useSessionStringArray } from '@/lib/useSessionStringArray';

const STORAGE_KEY = 'divoid.tasks.statusFilter';
const KNOWN_STORAGE_KEY = 'divoid.tasks.statusFilter.known';

/** Status filter state of the task list, persisted to sessionStorage for the tab's lifetime. */
export interface TaskStatusFilter {
  /** Selected status values; an empty selection means "All". */
  selectedStatuses: string[];
  /** Pills to offer: the declared task statuses, then statuses seen in data and selected values by name. */
  statusOptions: string[];
  /** Declared task statuses in lifecycle order; empty when the graph declares none. */
  declaredStatuses: readonly string[];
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
 * The default selection is every declared status that is not terminal, which is "All" when the
 * vocabulary declares no task statuses; statuses seen in data are offered but not preselected.
 * @param vocabulary Status vocabulary read from the graph.
 * @returns The current filter state and its actions.
 */
export function useTaskStatusFilter(vocabulary: StatusVocabulary): TaskStatusFilter {
  const { ordered: declaredStatuses, terminal } = vocabulary.forType('task');
  const [persistedSelection, setPersistedSelection] = useSessionStringArray(STORAGE_KEY);
  const [knownStatuses, setKnownStatuses] = useSessionStringArray(KNOWN_STORAGE_KEY);

  const defaultSelection = useMemo(
    () => declaredStatuses.filter((s) => !terminal.has(s)),
    [declaredStatuses, terminal],
  );
  const selectedStatuses = persistedSelection ?? defaultSelection;

  const toggleStatus = useCallback(
    (value: string) => {
      setPersistedSelection((prev) => {
        const base = prev ?? defaultSelection;
        return base.includes(value) ? base.filter((v) => v !== value) : [...base, value];
      });
    },
    [defaultSelection, setPersistedSelection],
  );

  const selectAll = useCallback(() => {
    setPersistedSelection([]);
  }, [setPersistedSelection]);

  const recordSeenStatuses = useCallback(
    (values: readonly string[]) => {
      setKnownStatuses((prev) => appendUnseen(prev ?? [], values));
    },
    [setKnownStatuses],
  );

  const statusOptions = useMemo(
    () => mergeStatuses(declaredStatuses, [...(knownStatuses ?? []), ...selectedStatuses]),
    [declaredStatuses, knownStatuses, selectedStatuses],
  );

  const allSelected = selectedStatuses.length === 0;
  const statusParam = allSelected ? undefined : selectedStatuses.join(',');

  const filterActive =
    selectedStatuses.length !== defaultSelection.length ||
    !defaultSelection.every((s) => selectedStatuses.includes(s));

  return {
    selectedStatuses,
    statusOptions,
    declaredStatuses,
    allSelected,
    toggleStatus,
    selectAll,
    recordSeenStatuses,
    statusParam,
    filterActive,
  };
}
