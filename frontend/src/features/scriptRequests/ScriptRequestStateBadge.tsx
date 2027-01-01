import { cn } from '@/lib/cn';
import type { ScriptRequestState } from '@/types/divoid';

const COLOURS: Record<ScriptRequestState, string> = {
  Waiting: 'bg-amber-100 text-amber-900 dark:bg-amber-900/40 dark:text-amber-200',
  Running: 'bg-blue-100 text-blue-800 dark:bg-blue-900/30 dark:text-blue-400',
  Succeeded: 'bg-emerald-100 text-emerald-800 dark:bg-emerald-900/30 dark:text-emerald-400',
  Failed: 'bg-red-100 text-red-800 dark:bg-red-900/30 dark:text-red-400',
  Unknown: 'bg-purple-100 text-purple-800 dark:bg-purple-900/30 dark:text-purple-400',
  Refused: 'bg-muted text-muted-foreground',
  Expired: 'bg-muted text-muted-foreground',
  Withdrawn: 'bg-muted text-muted-foreground',
};

/** State of a script request as a coloured pill.
 * @param state State to show.
 */
export function ScriptRequestStateBadge({ state }: { state: ScriptRequestState }) {
  return (
    <span className={cn('inline-flex items-center rounded-full px-2 py-0.5 text-xs font-medium', COLOURS[state])}>
      {state.toLowerCase()}
    </span>
  );
}
