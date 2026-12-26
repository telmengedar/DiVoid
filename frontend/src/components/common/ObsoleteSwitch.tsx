import { cn } from '@/lib/cn';
import { EXCLUDED_STATUSES } from '@/lib/useStatusExclusion';

interface ObsoleteSwitchProps {
  /** Statuses the current search leaves out; undefined when it leaves out none. */
  excludeStatus: readonly string[] | undefined;
  /** Whether the user asked to include the left-out statuses. */
  included: boolean;
  /** True while a status filter decides instead of the switch. */
  overridden?: boolean;
  /** Receives the new choice. */
  onIncludedChange: (included: boolean) => void;
  /** Layout classes of the surrounding search surface. */
  className?: string;
}

/** Checkbox that includes the left-out statuses in a search, with a note on what is shown; empty when none is configured. */
export function ObsoleteSwitch({
  excludeStatus,
  included,
  overridden = false,
  onIncludedChange,
  className,
}: ObsoleteSwitchProps) {
  if (EXCLUDED_STATUSES.length === 0) return null;

  const note = excludeStatus ? `Leaving out status: ${excludeStatus.join(', ')}` : 'No status is left out';

  return (
    <div
      className={cn('flex flex-wrap items-center gap-x-3 gap-y-1 text-xs text-muted-foreground', className)}
    >
      <label className="flex items-center gap-1.5 font-medium">
        <input
          type="checkbox"
          checked={included}
          disabled={overridden}
          onChange={(e) => onIncludedChange(e.target.checked)}
          className="rounded border-border"
        />
        Include {EXCLUDED_STATUSES.join(', ')}
      </label>
      <span role="status">
        {overridden ? 'The status filter decides which statuses are shown' : note}
      </span>
    </div>
  );
}
