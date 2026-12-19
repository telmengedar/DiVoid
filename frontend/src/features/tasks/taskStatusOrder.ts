/**
 * Orders distinct status values for display: values in `base` first, in `base` order,
 * then every other value by name.
 * @param values Status values to order; duplicates are collapsed.
 * @param base Display-order hint whose members lead the result.
 * @returns The distinct values in display order.
 */
export function orderStatuses(values: Iterable<string>, base: readonly string[]): string[] {
  const distinct = new Set(values);
  const leading = base.filter((s) => distinct.has(s));
  const rest = [...distinct].filter((s) => !base.includes(s)).sort((a, b) => a.localeCompare(b));
  return [...leading, ...rest];
}
