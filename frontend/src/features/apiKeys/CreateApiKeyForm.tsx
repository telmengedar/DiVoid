import { useState, type FormEvent } from 'react';
import * as Dialog from '@radix-ui/react-dialog';
import type { ApiKeyPermission, UserDetails } from '@/types/divoid';
import { userLabelOf } from './apiKeyRows';
import type { ApiKeyRequest } from './useApiKeys';

const PERMISSIONS: ApiKeyPermission[] = ['admin', 'read', 'write', 'enroll', 'alert', 'message'];
const STANDALONE: ApiKeyPermission[] = ['alert', 'message'];

const HOUR = 60 * 60 * 1000;

const LIFETIMES = [
  { id: 'hour', label: 'In one hour', duration: HOUR },
  { id: 'day', label: 'In one day', duration: 24 * HOUR },
  { id: 'month', label: 'In 30 days', duration: 30 * 24 * HOUR },
  { id: 'never', label: 'Never', duration: undefined },
] as const;

interface CreateApiKeyFormProps {
  /** Users a key can be created for. */
  users: UserDetails[];
  /** Holds the button while the request runs. */
  isPending: boolean;
  /** Receives the completed request. */
  onSubmit: (request: ApiKeyRequest) => void;
}

/** Asks for user, rights and end of a new key, naming user and rights on the button. */
export function CreateApiKeyForm({ users, isPending, onSubmit }: CreateApiKeyFormProps) {
  const [userId, setUserId] = useState('');
  const [permissions, setPermissions] = useState<ApiKeyPermission[]>([]);
  const [lifetime, setLifetime] = useState<(typeof LIFETIMES)[number]>(LIFETIMES[0]);

  const user = users.find((candidate) => String(candidate.id) === userId);
  const conflict = permissions.length > 1
    ? STANDALONE.find((permission) => permissions.includes(permission))
    : undefined;
  const isComplete = user !== undefined && permissions.length > 0 && conflict === undefined;

  const toggle = (permission: ApiKeyPermission) =>
    setPermissions((chosen) =>
      PERMISSIONS.filter((known) => (known === permission) !== chosen.includes(known)),
    );

  const submit = (event: FormEvent) => {
    event.preventDefault();
    if (!isComplete) return;
    const { duration } = lifetime;
    onSubmit({
      parameters: {
        userId: user.id,
        permissions,
        expiresAt: duration === undefined ? undefined : new Date(Date.now() + duration).toISOString(),
      },
      userLabel: userLabelOf(user),
    });
  };

  return (
    <form onSubmit={submit} className="flex flex-col gap-4 text-sm">
      <Dialog.Description className="text-muted-foreground">
        The key is shown once, right after it has been created.
      </Dialog.Description>

      <label className="flex flex-col gap-1 font-medium">
        User
        <select
          value={userId}
          onChange={(event) => setUserId(event.target.value)}
          className="h-9 rounded-md border border-border bg-background px-2 font-normal focus:outline-none focus:ring-2 focus:ring-ring"
        >
          <option value="" disabled>Choose a user</option>
          {users.map((candidate) => (
            <option key={candidate.id} value={candidate.id}>{userLabelOf(candidate)}</option>
          ))}
        </select>
      </label>

      <fieldset aria-describedby={conflict && 'rights-conflict'}>
        <legend className="mb-1 font-medium">Rights</legend>
        <div className="flex flex-wrap gap-x-4 gap-y-1">
          {PERMISSIONS.map((permission) => (
            <label key={permission} className="flex items-center gap-1.5">
              <input
                type="checkbox"
                checked={permissions.includes(permission)}
                onChange={() => toggle(permission)}
              />
              {permission}
            </label>
          ))}
        </div>
        {conflict && (
          <p id="rights-conflict" role="alert" className="mt-1 text-destructive">
            The {conflict} permission stands alone, it cannot be combined with another one.
          </p>
        )}
      </fieldset>

      <fieldset>
        <legend className="mb-1 font-medium">Ends</legend>
        <div className="flex flex-wrap gap-x-4 gap-y-1">
          {LIFETIMES.map((option) => (
            <label key={option.id} className="flex items-center gap-1.5">
              <input
                type="radio"
                name="lifetime"
                checked={lifetime.id === option.id}
                onChange={() => setLifetime(option)}
              />
              {option.label}
            </label>
          ))}
        </div>
      </fieldset>

      <div className="flex flex-wrap justify-end gap-2 pt-2">
        <Dialog.Close asChild>
          <button
            type="button"
            disabled={isPending}
            className="h-9 px-4 rounded-md border border-border hover:bg-muted transition-colors disabled:opacity-50"
          >
            Cancel
          </button>
        </Dialog.Close>
        <button
          type="submit"
          disabled={!isComplete || isPending}
          className="min-h-9 px-4 py-1.5 rounded-md bg-primary text-primary-foreground font-medium hover:opacity-90 disabled:opacity-50 disabled:cursor-not-allowed transition-opacity"
        >
          {isComplete ? `Create ${permissions.join(', ')} key for ${userLabelOf(user)}` : 'Create key'}
        </button>
      </div>
      {isPending && <p role="status" className="text-muted-foreground">Creating…</p>}
    </form>
  );
}
