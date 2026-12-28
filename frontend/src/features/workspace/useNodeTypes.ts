import { useQuery } from '@tanstack/react-query';
import { useApiClient } from '@/lib/useApiClient';
import { API } from '@/lib/constants';
import type { NodeTypeEntry, Page } from '@/types/divoid';
import type { FilterOption } from './WorkspaceFilterPopover';
import { UNTYPED_VALUE } from './useWorkspaceFilters';

const TYPE_LABELS: Record<string, string> = {
  [UNTYPED_VALUE]: 'untyped',
};

/** TanStack query key of the type catalog. */
export const nodeTypesQueryKey = ['types'] as const;

/** Result of {@link useNodeTypes}. */
export interface NodeTypesResult {
  /** Catalog types by name, then "untyped"; empty until the catalog has loaded. */
  options: FilterOption[];
  /** Real type values of the catalog, without UNTYPED_VALUE; empty until it has loaded. */
  liveTypeValues: string[];
  /** True while the first read is in flight. */
  isLoading: boolean;
}

/**
 * Reads the live node-type catalog from GET /api/types as filter options. Entries without a type
 * are the untyped nodes.
 * @returns The options, the real type values and the loading flag.
 */
export function useNodeTypes(): NodeTypesResult {
  const client = useApiClient();

  const { data, isLoading } = useQuery<Page<NodeTypeEntry>>({
    queryKey: nodeTypesQueryKey,
    queryFn: ({ signal }) =>
      client.get<Page<NodeTypeEntry>>(API.TYPES, {}, signal),
    staleTime: 5 * 60 * 1_000,
    enabled: true,
    retry: false,
  });

  if (!data) {
    return { options: [], liveTypeValues: [], isLoading };
  }

  const typeSet = new Set<string>();
  for (const entry of data.result) {
    typeSet.add(entry.type ?? UNTYPED_VALUE);
  }

  const realTypes = [...typeSet]
    .filter((t) => t !== UNTYPED_VALUE)
    .sort((a, b) => a.localeCompare(b));

  const allValues = typeSet.has(UNTYPED_VALUE)
    ? [...realTypes, UNTYPED_VALUE]
    : realTypes;

  const options: FilterOption[] = allValues.map((t) => ({
    value: t,
    label: TYPE_LABELS[t] ?? t,
  }));

  return {
    options,
    liveTypeValues: realTypes,
    isLoading,
  };
}
