import { useMemo } from 'react';
import { mergeStatuses } from '@/features/vocabulary/statusVocabulary';
import type { NodeDetails } from '@/types/divoid';

/** One board column; `status` is null for the column holding tasks without a status. */
export interface KanbanColumn {
  status: string | null;
  tasks: NodeDetails[];
}

/** Inputs of {@link useKanbanColumns}. */
export interface UseKanbanColumnsInput {
  /** Tasks as fetched for the current filter. */
  tasks: NodeDetails[];
  /** Selected filter statuses; an empty selection means "All". */
  selectedStatuses: string[];
  /** Declared task statuses in lifecycle order; empty when the graph declares none. */
  declaredStatuses: readonly string[];
  /** Status a card was just dropped on, by task id, shadowing its fetched status. */
  optimisticOverrides: Map<number, string>;
}

/**
 * Board columns: the selected declared statuses (all of them under "All") plus every status
 * present among the tasks, in lifecycle order then by name, and a trailing no-status column for
 * tasks whose status is null or empty. Cards are sorted by name and no task is left out.
 * @param input Tasks, filter selection, declared statuses and optimistic overrides.
 * @returns The columns in display order.
 */
export function useKanbanColumns({
  tasks,
  selectedStatuses,
  declaredStatuses,
  optimisticOverrides,
}: UseKanbanColumnsInput): KanbanColumn[] {
  return useMemo(() => {
    const buckets = new Map<string | null, NodeDetails[]>();
    for (const task of tasks) {
      const status = optimisticOverrides.get(task.id) ?? (task.status === '' ? null : task.status);
      buckets.set(status, [...(buckets.get(status) ?? []), task]);
    }

    const selectedBase =
      selectedStatuses.length === 0
        ? declaredStatuses
        : declaredStatuses.filter((s) => selectedStatuses.includes(s));
    const present = [...buckets.keys()].filter((s): s is string => s !== null);
    const shown = new Set([...selectedBase, ...present]);
    const statuses: (string | null)[] = mergeStatuses(
      declaredStatuses.filter((s) => shown.has(s)),
      shown,
    );
    if (buckets.has(null)) statuses.push(null);

    return statuses.map((status) => ({
      status,
      tasks: (buckets.get(status) ?? []).slice().sort((a, b) => a.name.localeCompare(b.name)),
    }));
  }, [tasks, selectedStatuses, declaredStatuses, optimisticOverrides]);
}
