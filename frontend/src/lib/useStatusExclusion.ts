import { useState } from 'react';

/** Statuses a free-text search leaves out by default; comma-separated build variable `VITE_EXCLUDED_STATUSES`. */
export const EXCLUDED_STATUSES: readonly string[] = (import.meta.env.VITE_EXCLUDED_STATUSES || 'obsolete')
  .split(',')
  .map((status) => status.trim())
  .filter(Boolean);

/**
 * Holds the include-left-out choice of one search surface and derives its `excludeStatus` filter.
 *
 * @param statusFilter - statuses the user explicitly filters for; any value switches the exclusion off
 */
export function useStatusExclusion(statusFilter?: readonly string[]) {
  const [included, setIncluded] = useState(false);
  const overridden = Boolean(statusFilter?.length);
  const excludeStatus = included || overridden ? undefined : [...EXCLUDED_STATUSES];

  return { excludeStatus, included, setIncluded, overridden };
}
