import type { ReactNode } from 'react';
import { formatApiTime } from '@/features/apiKeys/apiKeyRows';
import type { ScriptRequestDetails } from '@/types/divoid';
import { PlainText } from './PlainText';
import { UserName } from './UserName';

/** Words a time limit, in minutes when it is a whole number of them.
 * @param seconds The limit.
 */
export function durationOf(seconds: number): string {
  if (seconds % 60 !== 0) return `${seconds} seconds`;
  return seconds === 60 ? '1 minute' : `${seconds / 60} minutes`;
}

/** One named value of a request inside a description list.
 * @param term Name of the value.
 * @param children The value.
 */
export function Field({ term, children }: { term: string; children: ReactNode }) {
  return (
    <div>
      <dt className="text-xs text-muted-foreground">{term}</dt>
      <dd className="text-sm break-words whitespace-pre-wrap">{children}</dd>
    </div>
  );
}

/** A long supplied text in a titled block, shown character by character.
 * @param title Heading and accessible name of the block.
 * @param text The text.
 * @param prose Whether lines break between words where they can, for text which is read as sentences.
 */
export function TextBlock({ title, text, prose = false }: { title: string; text: string; prose?: boolean }) {
  return (
    <section aria-label={title}>
      <h2 className="mb-1 text-sm font-semibold">{title}</h2>
      <pre className={`rounded-md border border-border bg-muted p-3 text-xs whitespace-pre-wrap ${prose ? 'wrap-anywhere' : 'break-all'}`}>
        <PlainText text={text} />
      </pre>
    </section>
  );
}

/** A frame which attributes what it holds to the requester, so that it is not read as a statement of DiVoid.
 * @param children The supplied text.
 */
export function AgentWords({ children }: { children: ReactNode }) {
  return (
    <section
      aria-label="The agent's words"
      className="rounded-md border-2 border-dashed border-amber-600 bg-amber-50 p-3 [&_dd]:whitespace-break-spaces dark:border-amber-400 dark:bg-amber-950"
    >
      <h2 className="sticky top-0 -mx-3 mb-2 bg-amber-100 px-3 py-2 text-sm font-semibold text-amber-950 dark:bg-amber-900 dark:text-amber-100">
        The agent&apos;s words, not checked by DiVoid
      </h2>
      {children}
    </section>
  );
}

/** Who asked for the run, with the subject the requester gave.
 * @param request The request.
 */
export function AskedBy({ request }: { request: ScriptRequestDetails }) {
  return (
    <Field term="Asked by">
      <UserName id={request.requesterId} />
      {request.subject && <PlainText text={` (${request.subject})`} />}
    </Field>
  );
}

/** What was decided about a request and how its run ended, as far as that has happened.
 * @param request The request.
 */
export function DecisionRecord({ request }: { request: ScriptRequestDetails }) {
  return (
    <>
      {request.decidedBy != null && (
        <Field term="Decided by">
          <UserName id={request.decidedBy} />, {formatApiTime(request.decidedAt)}
        </Field>
      )}
      {request.refusal && (
        <Field term="Reason for No">
          <PlainText text={request.refusal} />
        </Field>
      )}
      {request.finishedAt && <Field term="Ended at">{formatApiTime(request.finishedAt)}</Field>}
      {request.exitCode != null && <Field term="Exit code">{request.exitCode}</Field>}
    </>
  );
}
