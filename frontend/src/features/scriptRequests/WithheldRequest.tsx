import { formatApiTime } from '@/features/apiKeys/apiKeyRows';
import type { WithheldScriptRequest } from '@/types/divoid';
import { Field } from './RequestFields';
import { ScriptRequestStateBadge } from './ScriptRequestStateBadge';
import { kindWords, WITHHELD } from './withheld';

/** A request whose content is withheld: its number, kind, state and times, and no decision.
 * @param request The request.
 */
export function WithheldRequest({ request }: { request: WithheldScriptRequest }) {
  return (
    <article className="space-y-4">
      <header className="flex items-center justify-between gap-2">
        <h1 className="min-w-0 break-words text-lg font-medium">
          #{request.id} {kindWords(request.kind)}
        </h1>
        <ScriptRequestStateBadge state={request.state} />
      </header>

      <p className="text-sm">
        {WITHHELD} Only whoever asked for it and people on the release list, signed in through the browser, see it.
      </p>

      <dl className="space-y-3">
        <Field term="Asked at">{formatApiTime(request.createdAt)}</Field>
        {request.state === 'Waiting' && <Field term="Waits until">{formatApiTime(request.expiresAt)}</Field>}
        {request.decidedAt && <Field term="Decided at">{formatApiTime(request.decidedAt)}</Field>}
        {request.finishedAt && <Field term="Ended at">{formatApiTime(request.finishedAt)}</Field>}
      </dl>
    </article>
  );
}
