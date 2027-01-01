import type { ScriptRequestDetails, ScriptRequestRead } from '@/types/divoid';

const KINDS: Partial<Record<string, string>> = { script: 'Script run', http: 'HTTP calls', postgres: 'Database query' };

/** Said in place of the content of a request which this reader does not get. */
export const WITHHELD = 'The content is not shown to you.';

/** Tells whether the backend sent the content of a request to this reader.
 * @param request The request as read.
 */
export function isShown(request: ScriptRequestRead): request is ScriptRequestDetails {
  return typeof request.text === 'string';
}

/** Names what sort of request it is, for a reader who does not get its name.
 * @param kind Kind as the backend gives it.
 */
export function kindWords(kind: string): string {
  return KINDS[kind] ?? kind;
}
