import * as Dialog from '@radix-ui/react-dialog';
import { toast } from 'sonner';
import type { CreatedApiKey } from '@/types/divoid';
import { formatApiTime } from './apiKeyRows';

interface CreatedApiKeyViewProps {
  /** Answer of the service, including the full key. */
  created: CreatedApiKey;
  /** Name and id of the user the key belongs to. */
  userLabel: string;
  /** Whether an end was asked for, to warn when the answer carries none. */
  isEndRequested: boolean;
}

async function copy(key: string) {
  try {
    await navigator.clipboard.writeText(key);
    toast.success('Key copied.');
  } catch {
    toast.error('The key could not be copied. Select it and copy it by hand.');
  }
}

/** Shows a new key this one time, with its owner and the end the service set. */
export function CreatedApiKeyView({ created, userLabel, isEndRequested }: CreatedApiKeyViewProps) {
  return (
    <div className="flex flex-col gap-4 text-sm">
      <Dialog.Description className="text-muted-foreground">
        Copy the key now. It cannot be shown again after closing.
      </Dialog.Description>

      <dl className="grid grid-cols-[auto_1fr] gap-x-3 gap-y-1">
        <dt>User</dt>
        <dd>{userLabel}</dd>
        <dt>Rights</dt>
        <dd>{created.permissions.join(', ')}</dd>
        <dt>Ends</dt>
        <dd>{formatApiTime(created.expiresAt)}</dd>
      </dl>

      {isEndRequested && !created.expiresAt && (
        <p role="alert" className="font-medium text-destructive">
          An end was asked for, but the service set none. This key never ends. If that is not wanted, end it in the
          list.
        </p>
      )}

      <div className="flex gap-2">
        <input
          readOnly
          autoFocus
          aria-label="New API key"
          value={created.plaintextKey}
          onFocus={(event) => event.target.select()}
          className="h-9 min-w-0 flex-1 rounded-md border border-border bg-muted px-2 font-mono text-xs focus:outline-none focus:ring-2 focus:ring-ring"
        />
        <button
          type="button"
          onClick={() => void copy(created.plaintextKey)}
          className="h-9 px-4 rounded-md border border-border hover:bg-muted transition-colors"
        >
          Copy
        </button>
      </div>

      <div className="flex justify-end pt-2">
        <Dialog.Close asChild>
          <button
            type="button"
            className="h-9 px-4 rounded-md bg-primary text-primary-foreground font-medium hover:opacity-90 transition-opacity"
          >
            Done
          </button>
        </Dialog.Close>
      </div>
    </div>
  );
}
