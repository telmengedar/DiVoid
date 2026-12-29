import { useState } from 'react';
import { useAuth } from '@/features/auth/AppSession';
import { useWhoami } from '@/features/auth/useWhoami';
import { isLastValidAdminKey, toApiKeyRows, type ApiKeyRow } from './apiKeyRows';
import { ApiKeyTable } from './ApiKeyTable';
import { CreateApiKeyDialog } from './CreateApiKeyDialog';
import { EndApiKeyDialog } from './EndApiKeyDialog';
import { useApiKeyList, useUserList } from './useApiKeys';
import { useNow } from './useNow';

function Loading() {
  return <p role="status" className="text-sm text-muted-foreground">Loading…</p>;
}

function Failure({ message }: { message: string }) {
  return <p role="alert" className="text-sm text-destructive">{message}</p>;
}

function ApiKeyList() {
  const auth = useAuth();
  const keys = useApiKeyList();
  const users = useUserList();
  const now = useNow();
  const [ending, setEnding] = useState<ApiKeyRow>();
  const [isCreating, setCreating] = useState(false);

  const error = keys.error ?? users.error;
  if (!keys.data || !users.data) {
    return error ? <Failure message={`The keys could not be loaded. ${error.message}`} /> : <Loading />;
  }

  const rows = toApiKeyRows(keys.data.result, users.data.result, Math.max(now, keys.dataUpdatedAt));
  const subject = ending && (rows.find((row) => row.key.id === ending.key.id) ?? ending);

  const confirmEnd = (row: ApiKeyRow) => {
    setEnding(row);
    void keys.refetch();
    void users.refetch();
  };

  return (
    <>
      {error && <Failure message={`The list could not be reloaded. ${error.message}`} />}
      <button
        type="button"
        onClick={() => setCreating(true)}
        className="mb-4 h-9 px-4 rounded-md bg-primary text-primary-foreground text-sm font-medium hover:opacity-90 transition-opacity"
      >
        Create key
      </button>
      {isCreating && <CreateApiKeyDialog users={users.data.result} onClose={() => setCreating(false)} />}
      {rows.length === 0 ? (
        <p className="text-sm text-muted-foreground">There are no API keys.</p>
      ) : (
        <ApiKeyTable rows={rows} onEnd={confirmEnd} />
      )}
      {subject && (
        <EndApiKeyDialog
          row={subject}
          isLastAdmin={isLastValidAdminKey(subject, rows)}
          isOwnKey={auth.mode === 'api-key' && auth.keyId === subject.key.keyId}
          isReloading={keys.isFetching || users.isFetching}
          isOutdated={Boolean(error)}
          onClose={() => setEnding(undefined)}
        />
      )}
    </>
  );
}

function AdminOnly() {
  const whoami = useWhoami();

  if (!whoami.data) {
    return whoami.isError ? <Failure message="Your rights could not be checked." /> : <Loading />;
  }
  if (!whoami.data.permissions.includes('admin')) {
    return <p className="text-sm text-muted-foreground">This page needs administrator rights.</p>;
  }
  return <ApiKeyList />;
}

/** Lists all API keys for an administrator and lets them create and end keys. */
export function ApiKeysPage() {
  return (
    <div className="mx-auto max-w-7xl px-4 py-6">
      <h1 className="mb-4 text-lg font-medium">API keys</h1>
      <AdminOnly />
    </div>
  );
}
