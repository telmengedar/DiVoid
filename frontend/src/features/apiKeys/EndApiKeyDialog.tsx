import { ConfirmDialog } from '@/components/common/ConfirmDialog';
import { formatApiTime, type ApiKeyRow } from './apiKeyRows';
import { isAlreadyGone, useEndApiKey } from './useApiKeys';

interface EndApiKeyDialogProps {
  /** Key the administrator asked to end. */
  row: ApiKeyRow;
  /** Warns that no other valid admin key remains. */
  isLastAdmin: boolean;
  /** Warns that the current session signed in with this key. */
  isOwnKey: boolean;
  /** Holds the confirmation back until the warnings rest on fresh data. */
  isReloading: boolean;
  /** Says that the last reload failed, so the warnings may be stale. */
  isOutdated: boolean;
  /** Leaves the dialog. */
  onClose: () => void;
}

/** Confirms ending one API key, naming it and what is lost with it. */
export function EndApiKeyDialog({ row, isLastAdmin, isOwnKey, isReloading, isOutdated, onClose }: EndApiKeyDialogProps) {
  const end = useEndApiKey();

  return (
    <ConfirmDialog
      open
      onOpenChange={onClose}
      title="End API key"
      confirmLabel="End key"
      pendingLabel="Ending…"
      isPending={end.isPending}
      isBlocked={isReloading}
      onConfirm={() =>
        end.mutate(row.key.id, {
          onSuccess: onClose,
          onError: (error) => {
            if (isAlreadyGone(error)) onClose();
          },
        })
      }
    >
      <dl className="grid grid-cols-[auto_1fr] gap-x-3 gap-y-1">
        <dt>User</dt>
        <dd className="text-foreground">{row.userLabel}</dd>
        <dt>Rights</dt>
        <dd className="text-foreground">{row.key.permissions.join(', ') || 'none'}</dd>
        <dt>Key id</dt>
        <dd className="font-mono text-foreground">{row.key.keyId}</dd>
        <dt>Last used</dt>
        <dd className="text-foreground">{formatApiTime(row.key.lastUsedAt)}</dd>
      </dl>
      {row.key.enrollmentExpiresAt && <p className="mt-3">This withdraws the onboarding token.</p>}
      {isLastAdmin && (
        <p className="mt-3 font-medium text-destructive">
          This is the last valid admin key. After this, no API key can administer DiVoid.
        </p>
      )}
      {isOwnKey && (
        <p className="mt-3 font-medium text-destructive">
          You are signed in with this key. Ending it signs you out.
        </p>
      )}
      {isOutdated && (
        <p className="mt-3">The list could not be reloaded. These warnings may be out of date.</p>
      )}
      <p className="mt-3">This cannot be undone.</p>
    </ConfirmDialog>
  );
}
