import { useCallback, useEffect, useMemo } from 'react';
import { mergeStatuses, type StatusVocabulary } from '@/features/vocabulary/statusVocabulary';
import { appendUnseen, useSessionStringArray } from '@/lib/useSessionStringArray';

/** Synthetic option value representing nodes with null/empty type. */
export const UNTYPED_VALUE = '__untyped__';

/** Synthetic option value representing nodes with null/empty status. */
export const NO_STATUS_VALUE = '__nostatus__';

const TYPE_FILTER_KEY = 'divoid.workspace.typeFilter';
const TYPE_FILTER_KNOWN_KEY = 'divoid.workspace.typeFilter.known';
const STATUS_FILTER_KEY = 'divoid.workspace.statusFilter';
const STATUS_FILTER_KNOWN_KEY = 'divoid.workspace.statusFilter.known';

/** Filter state of the workspace canvas, persisted to sessionStorage for the tab's lifetime. */
export interface WorkspaceFilters {
  /** Checked type values, which may include UNTYPED_VALUE. */
  selectedTypes: string[];
  /** Types the node query is narrowed to; empty while the catalog is unavailable or nothing was chosen. */
  queryTypes: string[];
  /** Checked status values, which may include NO_STATUS_VALUE; empty means every node. */
  selectedStatuses: string[];
  /** Declared statuses in lifecycle order, seen and checked ones by name, then "no status"; none while pending. */
  statusOptions: string[];
  /** True while nothing was chosen and the default still waits for the vocabulary. */
  statusPending: boolean;
  /** Toggle a single type value on or off. */
  toggleType: (value: string) => void;
  /** Toggle a single status value on or off. */
  toggleStatus: (value: string) => void;
  /** Remember statuses present on loaded nodes so they stay offered. */
  recordSeenStatuses: (values: readonly string[]) => void;
  /** True when the node query is narrowed and a type is unchecked. */
  typeFilterActive: boolean;
  /** True when the status selection differs from the default. */
  statusFilterActive: boolean;
}

/** Input of {@link useWorkspaceFilters}. */
export interface WorkspaceFiltersOptions {
  /** Real types of the live catalog, without UNTYPED_VALUE; empty while the catalog is unavailable. */
  liveTypeValues: string[];
  /** Status vocabulary read from the graph. */
  vocabulary: StatusVocabulary;
  /** True once the vocabulary read has settled. */
  vocabularySettled: boolean;
}

/**
 * Canvas filter state. By default all types are checked, plus every declared non-terminal status
 * and "no status"; with no such status declared, no status is checked and none is filtered out.
 * @param options Live type catalog and status vocabulary.
 * @returns The current filter state and its actions.
 */
export function useWorkspaceFilters({
  liveTypeValues,
  vocabulary,
  vocabularySettled,
}: WorkspaceFiltersOptions): WorkspaceFilters {
  const [persistedTypes, setPersistedTypes] = useSessionStringArray(TYPE_FILTER_KEY);
  const [knownTypes, setKnownTypes] = useSessionStringArray(TYPE_FILTER_KNOWN_KEY);
  const [persistedStatuses, setPersistedStatuses] = useSessionStringArray(STATUS_FILTER_KEY);
  const [knownStatuses, setKnownStatuses] = useSessionStringArray(STATUS_FILTER_KNOWN_KEY);

  const liveTypeKey = liveTypeValues.join(',');
  const allTypes = useMemo(
    () => [...(liveTypeKey ? liveTypeKey.split(',') : []), UNTYPED_VALUE],
    [liveTypeKey],
  );
  const catalogAvailable = liveTypeKey !== '';

  useEffect(() => {
    if (!liveTypeKey) return;
    const discovered = liveTypeKey.split(',').filter((t) => !knownTypes?.includes(t));
    if (discovered.length === 0) return;
    setKnownTypes((prev) => appendUnseen(prev ?? [], discovered));
    setPersistedTypes((prev) => (prev === null ? prev : appendUnseen(prev, discovered)));
  }, [liveTypeKey, knownTypes, setKnownTypes, setPersistedTypes]);

  const { ordered: declared, terminal } = vocabulary.acrossTypes;
  const defaultStatuses = useMemo(() => {
    const unfinished = declared.filter((s) => !terminal.has(s));
    return unfinished.length === 0 ? [] : [...unfinished, NO_STATUS_VALUE];
  }, [declared, terminal]);

  const selectedTypes = persistedTypes ?? allTypes;
  const selectedStatuses = persistedStatuses ?? defaultStatuses;
  const queryTypes = useMemo(
    () => (catalogAvailable ? (persistedTypes ?? []) : []),
    [catalogAvailable, persistedTypes],
  );

  const statusPending = !vocabularySettled && persistedStatuses === null;

  const statusOptions = useMemo(() => {
    if (statusPending) return [];
    const extra = [...(knownStatuses ?? []), ...selectedStatuses];
    return [
      ...mergeStatuses(
        declared,
        extra.filter((s) => s !== NO_STATUS_VALUE),
      ),
      NO_STATUS_VALUE,
    ];
  }, [statusPending, declared, knownStatuses, selectedStatuses]);

  const toggleType = useCallback(
    (value: string) => {
      setPersistedTypes((prev) => toggled(prev ?? allTypes, value));
    },
    [allTypes, setPersistedTypes],
  );

  const toggleStatus = useCallback(
    (value: string) => {
      setPersistedStatuses((prev) => toggled(prev ?? defaultStatuses, value));
    },
    [defaultStatuses, setPersistedStatuses],
  );

  const recordSeenStatuses = useCallback(
    (values: readonly string[]) => {
      setKnownStatuses((prev) => appendUnseen(prev ?? [], values));
    },
    [setKnownStatuses],
  );

  const typeFilterActive =
    catalogAvailable && allTypes.some((t) => !selectedTypes.includes(t));

  const statusFilterActive =
    selectedStatuses.length !== defaultStatuses.length ||
    !defaultStatuses.every((s) => selectedStatuses.includes(s));

  return {
    selectedTypes,
    queryTypes,
    selectedStatuses,
    statusOptions,
    statusPending,
    toggleType,
    toggleStatus,
    recordSeenStatuses,
    typeFilterActive,
    statusFilterActive,
  };
}

function toggled(list: string[], value: string): string[] {
  return list.includes(value) ? list.filter((v) => v !== value) : [...list, value];
}
