import type { UseFormRegisterReturn } from 'react-hook-form';

interface StatusFieldProps {
  /** Id of the text input; its suggestion list is `<id>-options`. */
  id: string;
  /** Form registration of the status value. */
  registration: UseFormRegisterReturn;
  /** Statuses suggested to the user; any other text is accepted too, and the list may be empty. */
  suggestions: readonly string[];
}

/** Free-text status field with a suggestion list; an empty value means no status. */
export function StatusField({ id, registration, suggestions }: StatusFieldProps) {
  return (
    <div className="flex flex-col gap-1">
      <label htmlFor={id} className="text-sm font-medium">
        Status
      </label>
      <input
        id={id}
        type="text"
        list={`${id}-options`}
        autoComplete="off"
        className="h-9 rounded-md border border-border bg-background px-3 text-sm focus:outline-none focus:ring-2 focus:ring-ring disabled:opacity-50"
        {...registration}
      />
      <datalist id={`${id}-options`}>
        {suggestions.map((s) => (
          <option key={s} value={s} />
        ))}
      </datalist>
    </div>
  );
}
