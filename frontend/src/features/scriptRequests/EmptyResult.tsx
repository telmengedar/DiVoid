import { useState } from 'react';
import { ConfirmDialog } from '@/components/common/ConfirmDialog';
import { useAuth } from '@/features/auth/AppSession';
import { DivoidApiError, type ScriptRequestDetails } from '@/types/divoid';
import { Failure } from './Notice';
import { useEmptyScriptOutput } from './useScriptRequests';

function failureOf(error: unknown): string {
  if (!(error instanceof DivoidApiError)) {
    return 'No answer arrived. The result may have been emptied; reload before trying again.';
  }
  if (error.status === 403) return `You are not allowed to empty this result. ${error.text}`;
  return `The result was not emptied. ${error.text}`;
}

/** Removes the stored result of a request after a confirmation; offered to browser logins once it does not run.
 * @param request The request.
 */
export function EmptyResult({ request }: { request: ScriptRequestDetails }) {
  const auth = useAuth();
  const empty = useEmptyScriptOutput();
  const [isConfirming, setConfirming] = useState(false);
  const isOffered = Boolean(request.output) && request.state !== 'Running' && auth.mode !== 'api-key';

  return (
    <>
      {empty.error && <Failure message={failureOf(empty.error)} />}
      {empty.isSuccess && <p role="status" className="text-sm">The stored result was emptied.</p>}
      {isOffered && (
        <button
          type="button"
          onClick={() => setConfirming(true)}
          className="h-9 px-4 rounded-md border border-border text-sm text-destructive hover:bg-muted transition-colors"
        >
          Empty the result
        </button>
      )}
      <ConfirmDialog
        open={isConfirming}
        onOpenChange={setConfirming}
        title="Empty the result"
        confirmLabel="Empty it"
        pendingLabel="Emptying…"
        isPending={empty.isPending}
        onConfirm={() => empty.mutate(request.id, { onSettled: () => setConfirming(false) })}
      >
        <p>The stored result of request #{request.id} is removed for everyone. Only people on the release list can.</p>
        <p className="mt-3">This cannot be undone.</p>
      </ConfirmDialog>
    </>
  );
}
