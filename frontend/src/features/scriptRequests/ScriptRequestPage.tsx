import type { ReactNode } from 'react';
import { Link, useParams } from 'react-router-dom';
import { formatApiTime } from '@/features/apiKeys/apiKeyRows';
import { ROUTES } from '@/lib/constants';
import { DivoidApiError, type ScriptRequestDetails } from '@/types/divoid';
import { Failure, Loading, reasonOf } from './Notice';
import { PlainText } from './PlainText';
import { readRequestContent, type RequestContent } from './requestContent';
import { decisionFailure, ScriptRequestDecision } from './ScriptRequestDecision';
import { ScriptRequestStateBadge } from './ScriptRequestStateBadge';
import { StepCard } from './StepCard';
import { UserName } from './UserName';
import { useDecideScriptRequest, useScriptRequest } from './useScriptRequests';

function outcomeOf(request: ScriptRequestDetails, isScript: boolean): string {
  switch (request.state) {
    case 'Waiting':
      return `Waiting for a decision until ${formatApiTime(request.expiresAt)}.`;
    case 'Refused':
      return isScript ? 'Refused. The script did not run.' : 'Refused. Nothing was sent.';
    case 'Expired':
      return isScript ? 'Expired without a decision. The script did not run.' : 'Expired without a decision. Nothing was sent.';
    case 'Running':
      return isScript ? 'Released. The script is running.' : 'Released. The calls are being sent.';
    case 'Succeeded':
      return isScript ? 'The script ran and succeeded.' : 'Every call was accepted. That does not prove its effect.';
    case 'Failed':
      return isScript ? 'The script ran and failed.' : 'The run failed. The output says how far it got.';
    case 'Unknown':
      return 'Nobody knows how far the run got. Look at the target before asking again.';
  }
}

function releaseOf(content: RequestContent, checksum?: string | null) {
  switch (content.kind) {
    case 'script':
      return { label: 'Yes, run it', effect: 'Yes runs the script once.' };
    case 'calls':
      return { label: 'Yes, send it', effect: 'Yes sends what is shown above once.', checksum };
    case 'unknown':
      return null;
  }
}

function durationOf(seconds: number): string {
  if (seconds % 60 !== 0) return `${seconds} seconds`;
  return seconds === 60 ? '1 minute' : `${seconds / 60} minutes`;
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

  const content = readRequestContent(request.declaration, request.text);
  const isScript = content.kind === 'script';
  const asker = (
    <>
      <Field term="Asked by">
        <UserName id={request.requesterId} />
        {request.subject && <PlainText text={` (${request.subject})`} />}
      </Field>
      {!isScript && (
        <Field term="Reason">
          <PlainText text={request.reason} />
        </Field>
      )}
    </>
  );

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
      <p role="status" className="text-sm font-medium">{outcomeOf(request, isScript)}</p>

      {content.kind === 'calls' && (
        <>
          <p className="text-sm font-medium break-words">
            <PlainText
              text={`Changes in ${content.description ?? request.script} (${content.address}): ${content.steps.length} ${content.steps.length === 1 ? 'step' : 'steps'}, one after the other. If one fails, the earlier ones stay.`}
            />
          </p>
          <ol className="space-y-3">
            {content.steps.map((step, index) => <StepCard key={index} step={step} number={index + 1} />)}
          </ol>
        </>
      )}

      {!isScript && (
        <section
          aria-label="The agent's words"
          className="rounded-md border-2 border-dashed border-amber-600 bg-amber-50 p-3 [&_dd]:whitespace-break-spaces dark:border-amber-400 dark:bg-amber-950"
        >
          <h2 className="sticky top-0 -mx-3 mb-2 bg-amber-100 px-3 py-2 text-sm font-semibold text-amber-950 dark:bg-amber-900 dark:text-amber-100">
            The agent&apos;s words, not checked by DiVoid
          </h2>
          <dl className="space-y-3">{asker}</dl>
        </section>
      )}

      <dl className="space-y-3">
        {isScript && asker}
        <Field term="Asked at">{formatApiTime(request.createdAt)}</Field>
        {content.kind === 'script' && (
          <>
            <Field term="Reason">
              <PlainText text={request.reason} />
            </Field>
            <Field term="Time limit">{durationOf(content.timeLimitSeconds)}</Field>
            <Field term="GitHub token">{content.githubToken ? 'Used by this run' : 'Not used'}</Field>
          </>
        )}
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
      {content.kind === 'script' && <TextBlock title="Script" text={request.text} />}
      {content.kind === 'unknown' && <TextBlock title="Request as stored" text={request.text} />}

      {request.state === 'Waiting' && (
        <ScriptRequestDecision id={request.id} decide={decide} release={releaseOf(content, request.checksum)} />
      )}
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
