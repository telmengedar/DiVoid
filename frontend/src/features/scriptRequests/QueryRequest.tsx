import type { ReactNode } from 'react';
import { formatApiTime } from '@/features/apiKeys/apiKeyRows';
import type { ScriptRequestDetails, ScriptRequestState } from '@/types/divoid';
import { EmptyResult } from './EmptyResult';
import { PlainText } from './PlainText';
import { QueryError } from './QueryError';
import { QueryResultView } from './QueryResultView';
import { QueryText } from './QueryText';
import type { QueryChange, RequestContent } from './requestContent';
import { AgentWords, AskedBy, DecisionRecord, durationOf, Field, TextBlock } from './RequestFields';
import { ScriptRequestDecision } from './ScriptRequestDecision';
import { ScriptRequestStateBadge } from './ScriptRequestStateBadge';
import type { useDecideScriptRequest } from './useScriptRequests';

const RELEASE = { label: 'Yes, run it', effect: 'Yes runs exactly this query once.' };

const OUTCOMES: Record<Exclude<ScriptRequestState, 'Waiting'>, string> = {
  Refused: 'Refused. The query did not run.',
  Expired: 'Expired without a decision. The query did not run.',
  Running: 'Released. The query is running.',
  Succeeded: 'The query ran and succeeded.',
  Failed: 'The query failed.',
  Unknown: 'Nobody knows how far the run got. There is no result.',
};

const CHANGE_UNKNOWN = 'Nobody knows how far the run got. Look at the target before asking again.';

const CHANGES: Record<QueryChange['kind'], { verb: string; check?: string }> = {
  insert: { verb: 'Adds' },
  update: {
    verb: 'Changes',
    check: 'Before a Yes, check that the rows are named by their number and that the new value stands there itself.',
  },
  delete: { verb: 'Deletes', check: 'Before a Yes, check that the rows are named by their number.' },
};

interface QueryRequestProps {
  /** The request. */
  request: ScriptRequestDetails;
  /** What its declaration says about the database, the limits and the change. */
  content: Extract<RequestContent, { kind: 'query' }>;
  /** Failures to announce. */
  alerts: ReactNode;
  /** Sends the decision and keeps its outcome. */
  decide: ReturnType<typeof useDecideScriptRequest>;
}

/** A request to run one query: what it reads or changes, the whole query, the reason, the decision and the outcome. */
export function QueryRequest({ request, content, alerts, decide }: QueryRequestProps) {
  const { state, output } = request;
  const { change } = content;
  const check = change && CHANGES[change.kind].check;
  const outcome = state === 'Waiting'
    ? `Waiting for a decision until ${formatApiTime(request.expiresAt)}.`
    : change && state === 'Unknown' ? CHANGE_UNKNOWN : OUTCOMES[state];

  return (
    <article className="space-y-4">
      <header className="space-y-2">
        <h1 className="text-lg leading-snug font-bold break-words">
          {change ? 'Changes data in' : 'Reads from'} <PlainText text={content.description ?? request.script} />
        </h1>
        <p className="text-sm break-words">
          Database <PlainText text={content.database} /> on <PlainText text={`${content.host}:${content.port}`} />
        </p>
        {change && (
          <p className="rounded-md border-2 border-red-700 bg-red-50 px-3 py-2 text-base font-semibold break-words text-red-950 dark:border-red-400 dark:bg-red-950 dark:text-red-100">
            {CHANGES[change.kind].verb} exactly {change.rows} {change.rows === 1 ? 'row' : 'rows'} in{' '}
            <PlainText text={change.table} />, otherwise nothing changes.
          </p>
        )}
        <div className="flex items-start gap-2 text-sm">
          <span className="text-muted-foreground">#{request.id}</span>
          <ScriptRequestStateBadge state={state} />
          <p role="status" className="min-w-0 flex-1">
            {outcome}
          </p>
        </div>
      </header>

      {alerts}

      <QueryText query={request.text} />

      <p className="rounded-md border-2 border-foreground px-3 py-2 text-sm font-semibold">
        DiVoid runs exactly this query. The query is the agent&apos;s and is not checked.
      </p>

      {check && state === 'Waiting' && <p className="text-sm font-semibold">{check}</p>}

      <AgentWords>
        <dl>
          <Field term="Reason">
            <PlainText text={request.reason} />
          </Field>
        </dl>
      </AgentWords>

      <dl className="space-y-3">
        <DecisionRecord request={request} />
      </dl>

      {state === 'Waiting' && (
        <ScriptRequestDecision id={request.id} decide={decide} release={{ ...RELEASE, checksum: request.checksum }} />
      )}

      {change && output && <TextBlock title="Output" text={output} />}
      {!change && output && state === 'Succeeded' && <QueryResultView output={output} />}
      {!change && output && state === 'Failed' && <QueryError text={output} />}
      <EmptyResult request={request} />

      <div className="border-t border-border pt-1">
        <details>
          <summary className="cursor-pointer py-3 text-sm font-semibold">Details</summary>
          <dl className="space-y-3 pb-3">
            <AskedBy request={request} />
            <Field term="Asked at">{formatApiTime(request.createdAt)}</Field>
            <Field term="Database user">
              <PlainText text={content.user} />
            </Field>
            <Field term="Time limit">{durationOf(content.timeLimitSeconds)}</Field>
            {!change && (
              <>
                <Field term="Row limit">{content.maximumRows} rows</Field>
                <Field term="Size limit">{content.maximumBytes} bytes</Field>
              </>
            )}
          </dl>
        </details>
      </div>
    </article>
  );
}
