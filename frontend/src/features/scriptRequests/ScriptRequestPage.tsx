import { Link, useParams } from 'react-router-dom';
import { formatApiTime } from '@/features/apiKeys/apiKeyRows';
import { ROUTES } from '@/lib/constants';
import { DivoidApiError, type ScriptRequestDetails } from '@/types/divoid';
import { EmptyResult } from './EmptyResult';
import { KnownScriptRequest } from './KnownScriptRequest';
import { Failure, Loading, reasonOf } from './Notice';
import { PlainText } from './PlainText';
import { QueryRequest } from './QueryRequest';
import { readRequestContent, type RequestContent } from './requestContent';
import { AgentWords, AskedBy, DecisionRecord, Field, TextBlock } from './RequestFields';
import { decisionFailure, isChecksumRefusal, ScriptRequestDecision } from './ScriptRequestDecision';
import { ScriptRequestStateBadge } from './ScriptRequestStateBadge';
import { StepCard } from './StepCard';
import { useDecideScriptRequest, useScriptRequest } from './useScriptRequests';
import { isShown } from './withheld';
import { WithheldRequest } from './WithheldRequest';

function outcomeOf(request: ScriptRequestDetails, isScript: boolean): string {
  switch (request.state) {
    case 'Waiting':
      return `Waiting for a decision until ${formatApiTime(request.expiresAt)}.`;
    case 'Refused':
      return isScript ? 'Refused. The script did not run.' : 'Refused. Nothing was sent.';
    case 'Expired':
      return isScript ? 'Expired without a decision. The script did not run.' : 'Expired without a decision. Nothing was sent.';
    case 'Withdrawn':
      return isScript ? 'Withdrawn by the requester. The script did not run.' : 'Withdrawn by the requester. Nothing was sent.';
    case 'Running':
      return isScript ? 'Released. The script is running.' : 'Released. The calls are being sent.';
    case 'Succeeded':
      return isScript ? 'The script ran and succeeded.' : 'Every call was accepted. That does not prove its effect.';
    case 'Failed':
      if (isScript) return 'The script ran and failed.';
      return request.output ? 'The run failed. The output says how far it got.' : 'The run failed.';
    case 'Unknown':
      return 'Nobody knows how far the run got. Look at the target before asking again.';
  }
}

type ChangeContent = Exclude<RequestContent, { kind: 'script' | 'query' }>;

function releaseOf(content: ChangeContent, checksum?: string | null) {
  return content.kind === 'calls'
    ? { label: 'Yes, send it', effect: 'Yes sends what is shown above once.', checksum }
    : null;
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

  const reloadFailure = query.error && <Failure message={`The request could not be reloaded. ${reasonOf(query.error)}`} />;
  if (!isShown(request)) {
    return (
      <>
        {reloadFailure}
        <WithheldRequest request={request} />
      </>
    );
  }

  const content = readRequestContent(request.declaration, request.text);
  const alerts = (
    <>
      {reloadFailure}
      {decide.error && <Failure message={decisionFailure(decide.error)} />}
    </>
  );

  if (content.kind === 'script') {
    return (
      <KnownScriptRequest
        request={request}
        content={content}
        outcome={outcomeOf(request, true)}
        alerts={alerts}
        decide={decide}
        isOutdated={isChecksumRefusal(decide.error) && query.dataUpdatedAt < decide.submittedAt}
      />
    );
  }

  if (content.kind === 'query') {
    return <QueryRequest request={request} content={content} alerts={alerts} decide={decide} />;
  }

  return (
    <article className="space-y-5">
      <header className="flex items-center justify-between gap-2">
        <h1 className="min-w-0 break-words text-lg font-medium">
          #{request.id} {request.script}
        </h1>
        <ScriptRequestStateBadge state={request.state} />
      </header>

      {alerts}
      <p role="status" className="text-sm font-medium">{outcomeOf(request, false)}</p>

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

      <AgentWords>
        <dl className="space-y-3">
          <AskedBy request={request} />
          <Field term="Reason">
            <PlainText text={request.reason} />
          </Field>
        </dl>
      </AgentWords>

      <dl className="space-y-3">
        <Field term="Asked at">{formatApiTime(request.createdAt)}</Field>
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
        <DecisionRecord request={request} />
      </dl>

      {request.output && <TextBlock title="Output" text={request.output} />}
      <EmptyResult request={request} />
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
