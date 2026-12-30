import type { ReactNode } from 'react';
import { Link, useParams } from 'react-router-dom';
import { formatApiTime } from '@/features/apiKeys/apiKeyRows';
import { ROUTES } from '@/lib/constants';
import { DivoidApiError, type ScriptRequestDetails } from '@/types/divoid';
import { Failure, Loading, reasonOf } from './Notice';
import { PlainText } from './PlainText';
import { decisionFailure, ScriptRequestDecision } from './ScriptRequestDecision';
import { ScriptRequestStateBadge } from './ScriptRequestStateBadge';
import { UserName } from './UserName';
import { useDecideScriptRequest, useScriptRequest } from './useScriptRequests';

function outcomeOf(request: ScriptRequestDetails): string {
  switch (request.state) {
    case 'Waiting':
      return `Waiting for a decision until ${formatApiTime(request.expiresAt)}.`;
    case 'Refused':
      return 'Refused. The script did not run.';
    case 'Expired':
      return 'Expired without a decision. The script did not run.';
    case 'Running':
      return 'Released. The script is running.';
    case 'Succeeded':
      return 'The script ran and succeeded.';
    case 'Failed':
      return 'The script ran and failed.';
    case 'Unknown':
      return 'Nobody knows how far the run got. Look at the target before asking again.';
  }
}

function Field({ term, children }: { term: string; children: ReactNode }) {
  return (
    <div>
      <dt className="text-xs text-muted-foreground">{term}</dt>
      <dd className="text-sm break-words whitespace-pre-wrap">{children}</dd>
    </div>
  );
}

function TextBlock({ title, text }: { title: string; text: string }) {
  return (
    <section aria-label={title}>
      <h2 className="mb-1 text-sm font-semibold">{title}</h2>
      <pre className="rounded-md border border-border bg-muted p-3 text-xs whitespace-pre-wrap break-all">
        <PlainText text={text} />
      </pre>
    </section>
  );
}

function RequestView({ id }: { id: number }) {
  const query = useScriptRequest(id);
  const decide = useDecideScriptRequest();
  const request = query.data;

  if (!request) {
    if (!query.error) return <Loading />;
    return query.error instanceof DivoidApiError && query.error.status === 404 ? (
      <Failure message={`There is no script request ${id}, or script requests are not switched on for this installation.`} />
    ) : (
      <Failure message={`The request could not be loaded. ${reasonOf(query.error)}`} />
    );
  }

  return (
    <article className="space-y-5">
      <header className="flex items-center justify-between gap-2">
        <h1 className="min-w-0 break-words text-lg font-medium">
          #{request.id} {request.script}
        </h1>
        <ScriptRequestStateBadge state={request.state} />
      </header>

      {query.error && <Failure message={`The request could not be reloaded. ${reasonOf(query.error)}`} />}
      {decide.error && <Failure message={decisionFailure(decide.error)} />}
      <p role="status" className="text-sm font-medium">{outcomeOf(request)}</p>

      <dl className="space-y-3">
        <Field term="Asked by">
          <UserName id={request.requesterId} />
          {request.subject && <PlainText text={` (${request.subject})`} />}
        </Field>
        <Field term="Asked at">{formatApiTime(request.createdAt)}</Field>
        <Field term="Reason">
          <PlainText text={request.reason} />
        </Field>
        {Object.entries(request.parameters).map(([name, value]) => (
          <Field key={name} term={`Parameter ${name}`}>
            <PlainText text={value} />
          </Field>
        ))}
        {request.link && (
          <Field term="What goes live">
            <a href={request.link} target="_blank" rel="noopener noreferrer" className="break-all underline">
              {request.link}
            </a>
          </Field>
        )}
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
      </dl>

      {request.output && <TextBlock title="Output" text={request.output} />}
      <TextBlock title="Script" text={request.text} />

      {request.state === 'Waiting' && <ScriptRequestDecision id={request.id} decide={decide} />}
    </article>
  );
}

/** One script request with everything needed to decide it, and what became of it. */
export function ScriptRequestPage() {
  const id = Number(useParams().id);
  const isValid = Number.isInteger(id) && id > 0;

  return (
    <div className="mx-auto max-w-3xl px-4 py-6">
      <p className="mb-4 text-sm">
        <Link to={ROUTES.SCRIPT_REQUESTS} className="underline text-muted-foreground hover:text-foreground">
          All script requests
        </Link>
      </p>
      {isValid ? <RequestView key={id} id={id} /> : <Failure message="This is not a script request address." />}
    </div>
  );
}
