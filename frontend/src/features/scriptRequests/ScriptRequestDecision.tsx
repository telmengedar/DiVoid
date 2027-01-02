import { useState } from 'react';
import { useAuth } from '@/features/auth/AppSession';
import { DivoidApiError, isServiceAnswer } from '@/types/divoid';
import type { useDecideScriptRequest } from './useScriptRequests';

const BUTTON = 'h-11 px-6 rounded-md text-sm font-medium disabled:opacity-50 disabled:cursor-not-allowed transition-opacity hover:opacity-90';

/** Tells whether a Yes was refused because it does not match the stored request.
 * @param error Failure of the decision request.
 */
export function isChecksumRefusal(error: unknown): boolean {
  return error instanceof DivoidApiError && error.code === 'script_request_checksum';
}

/** Words a failed decision for the person who took it.
 * @param error Failure of the decision request.
 */
export function decisionFailure(error: unknown): string {
  if (!isServiceAnswer(error)) {
    return 'No answer arrived. The decision may have been taken; reload before trying again.';
  }
  if (error.code === 'script_runner_busy') {
    return 'Busy: no script can be started now. The request still waits; try again later.';
  }
  if (error.code === 'script_request_not_waiting') {
    return 'This request was already decided, was withdrawn or has expired. Your decision changed nothing.';
  }
  if (isChecksumRefusal(error)) {
    return 'Your Yes did not match the stored request, so nothing ran. Read the request again before deciding.';
  }
  if (error.status === 403) return `You are not allowed to decide this request. ${error.text}`;
  return `The decision was not accepted. ${error.text}`;
}

interface ScriptRequestDecisionProps {
  /** Request to decide. */
  id: number;
  /** Sends the decision and keeps its outcome. */
  decide: ReturnType<typeof useDecideScriptRequest>;
  /** What a Yes says and sends back; null when the request must not be released here. */
  release: { label: string; effect: string; checksum?: string | null } | null;
  /** Why no Yes is offered when there is no release. */
  withheld?: string;
}

const NOT_UNDERSTOOD = 'This page does not know how to show this request, so it offers no Yes. No refuses it.';

/** Yes and No for a waiting request; nothing is sent before a button is pressed. */
export function ScriptRequestDecision({ id, decide, release, withheld = NOT_UNDERSTOOD }: ScriptRequestDecisionProps) {
  const auth = useAuth();
  const [isRefusing, setRefusing] = useState(false);
  const [reason, setReason] = useState('');

  if (auth.mode === 'api-key') {
    return (
      <p className="text-sm text-muted-foreground">
        Only a browser login decides script requests. A session with an API key cannot.
      </p>
    );
  }

  return (
    <div className="space-y-3">
      <p className="text-xs text-muted-foreground">
        Only people on the release list of this installation can decide.{' '}
        {release ? release.effect : withheld}
      </p>
      {isRefusing ? (
        <form
          className="space-y-3"
          onSubmit={(event) => {
            event.preventDefault();
            decide.mutate({ id, decision: { approve: false, reason: reason.trim() } });
          }}
        >
          <label className="block text-sm">
            Reason (optional)
            <textarea
              value={reason}
              onChange={(event) => setReason(event.target.value)}
              rows={3}
              autoFocus
              className="mt-1 block w-full rounded-md border border-border bg-background p-2 text-base"
            />
          </label>
          <div className="flex justify-between gap-3">
            <button type="submit" disabled={decide.isPending} className={`${BUTTON} bg-destructive text-destructive-foreground`}>
              Send No
            </button>
            <button type="button" onClick={() => setRefusing(false)} className={`${BUTTON} border border-border`}>
              Cancel
            </button>
          </div>
        </form>
      ) : (
        <div className={release ? 'flex justify-between gap-3' : 'flex justify-end gap-3'}>
          {release && (
            <button
              type="button"
              disabled={decide.isPending}
              onClick={() => decide.mutate({ id, decision: { approve: true, checksum: release.checksum } })}
              className={`${BUTTON} bg-primary text-primary-foreground`}
            >
              {release.label}
            </button>
          )}
          <button
            type="button"
            disabled={decide.isPending}
            onClick={() => setRefusing(true)}
            className={`${BUTTON} border border-border text-destructive`}
          >
            No
          </button>
        </div>
      )}
      {decide.isPending && <p role="status" className="text-sm text-muted-foreground">Sending your decision…</p>}
    </div>
  );
}
