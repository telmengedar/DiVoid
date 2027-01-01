import type { ReactNode } from 'react';
import { formatApiTime } from '@/features/apiKeys/apiKeyRows';
import type { ScriptRequestDetails } from '@/types/divoid';
import { EmptyResult } from './EmptyResult';
import { FileDifference } from './FileDifference';
import { Failure } from './Notice';
import { PlainText } from './PlainText';
import type { RequestContent } from './requestContent';
import { AgentWords, AskedBy, DecisionRecord, durationOf, Field, TextBlock } from './RequestFields';
import { ScriptCallLine } from './ScriptCallLine';
import { ScriptRequestDecision } from './ScriptRequestDecision';
import { ScriptRequestStateBadge } from './ScriptRequestStateBadge';
import type { useDecideScriptRequest } from './useScriptRequests';
import { readWorkflowFiles } from './workflowFiles';
import { WorkflowHeadline } from './WorkflowHeadline';

const RELEASE = { label: 'Yes, run it', effect: 'Yes runs the script once.' };
const SUMMARY = 'cursor-pointer py-3 text-sm font-semibold';

function CheckMark({ shipped }: { shipped: boolean }) {
  return shipped ? (
    <p className="rounded-md border border-emerald-700 bg-emerald-50 px-3 py-2 text-sm text-emerald-950 dark:border-emerald-500 dark:bg-emerald-950 dark:text-emerald-100">
      <strong>Checked script:</strong> the text that would run is the one shipped with the running DiVoid.
    </p>
  ) : (
    <p className="rounded-md border-2 border-red-700 bg-red-50 px-3 py-2 text-sm text-red-950 dark:border-red-400 dark:bg-red-950 dark:text-red-100">
      <strong>Not a checked script:</strong> it is not confirmed to be the one shipped with the running DiVoid. It
      has to be asked for again.
    </p>
  );
}

interface KnownScriptRequestProps {
  /** The request. */
  request: ScriptRequestDetails;
  /** What its declaration says about the script. */
  content: Extract<RequestContent, { kind: 'script' }>;
  /** Where the request stands, in words. */
  outcome: string;
  /** Failures to announce. */
  alerts: ReactNode;
  /** Sends the decision and keeps its outcome. */
  decide: ReturnType<typeof useDecideScriptRequest>;
  /** Whether a Yes was refused as not matching and the request has not been loaded since. */
  isOutdated: boolean;
}

/** A request of a known script: what would happen, the reason and the decision first, the rest folded away. */
export function KnownScriptRequest({ request, content, outcome, alerts, decide, isOutdated }: KnownScriptRequestProps) {
  const isWaiting = request.state === 'Waiting';
  const shipped = request.shipped ?? false;
  const changesWorkflows = content.parameters.some((parameter) => parameter.workflowfiles);
  const files = readWorkflowFiles(request.files);
  const isUnreadable = changesWorkflows && !files;

  const withheld = () => {
    if (!shipped) return 'No Yes is offered for a script which is not checked. No refuses the request.';
    if (isUnreadable) return 'No Yes is offered while the changed files cannot be shown. No refuses the request.';
    return 'No Yes is offered until the request has been loaded again; reload the page. No refuses the request.';
  };

  return (
    <article className="space-y-3">
      <header className="space-y-2">
        {changesWorkflows ? (
          <WorkflowHeadline repository={request.parameters.repository} target={request.parameters.target} />
        ) : (
          <ScriptCallLine script={request.script} values={request.parameters} parameters={content.parameters} />
        )}
        {isWaiting && <CheckMark shipped={shipped} />}
        {isWaiting && changesWorkflows && (
          <p className="text-sm font-semibold">The workflow content is the agent&apos;s and is not checked.</p>
        )}
        <div className="flex items-start gap-2 text-sm">
          <span className="text-muted-foreground">#{request.id}</span>
          <ScriptRequestStateBadge state={request.state} />
          <p role="status" className="min-w-0 flex-1">{outcome}</p>
        </div>
      </header>

      {alerts}

      {changesWorkflows && files?.map((file) => <FileDifference key={file.path} file={file} />)}
      {isUnreadable && <Failure message="The changed files are missing or cannot be read." />}
      {isWaiting && changesWorkflows && (
        <div className="space-y-2 rounded-md border-2 border-foreground px-3 py-2 text-sm font-semibold">
          <p>
            GitHub may start this workflow right after the Yes. A Yes allows this content on every branch of the
            repository.
          </p>
          <p>Every file is written as a normal file: an executable bit it had is lost.</p>
        </div>
      )}

      <AgentWords>
        <div role="group" aria-label="Reason text" tabIndex={0} className="max-h-[8.125rem] overflow-y-auto">
          <dl>
            <Field term="Reason">
              <PlainText text={request.reason} />
            </Field>
          </dl>
        </div>
      </AgentWords>

      <dl className="space-y-3">
        <DecisionRecord request={request} />
      </dl>

      {request.link && (
        <p className="text-sm">
          <a href={request.link} target="_blank" rel="noopener noreferrer" className="underline">
            Compare what goes live
          </a>
        </p>
      )}

      {isWaiting && (
        <ScriptRequestDecision
          id={request.id}
          decide={decide}
          release={shipped && !isUnreadable && !isOutdated ? { ...RELEASE, checksum: request.checksum } : null}
          withheld={withheld()}
        />
      )}

      {request.output && <TextBlock title="Output" text={request.output} />}
      <EmptyResult request={request} />

      <div className="border-t border-border pt-1">
        <details>
          <summary className={SUMMARY}>Details</summary>
          <dl className="space-y-3 pb-3">
            <AskedBy request={request} />
            <Field term="Asked at">{formatApiTime(request.createdAt)}</Field>
            {Object.entries(request.parameters).map(([name, value]) => (
              <Field key={name} term={`Parameter ${name}`}>
                <PlainText text={value} />
              </Field>
            ))}
            {request.link && (
              <Field term="Comparison address">
                <PlainText text={request.link} />
              </Field>
            )}
            <Field term="Time limit">{durationOf(content.timeLimitSeconds)}</Field>
            <Field term="GitHub token">{content.githubToken ? 'Used by this run' : 'Not used'}</Field>
          </dl>
        </details>
        <details>
          <summary className={SUMMARY}>Script code</summary>
          <TextBlock title="Script" text={request.text} />
        </details>
      </div>
    </article>
  );
}
