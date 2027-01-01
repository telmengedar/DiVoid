import { Link } from 'react-router-dom';
import { formatApiTime } from '@/features/apiKeys/apiKeyRows';
import { ROUTES } from '@/lib/constants';
import type { ScriptRequestRead, ScriptRequestState } from '@/types/divoid';
import { Failure, Loading, reasonOf } from './Notice';
import { PlainText } from './PlainText';
import { ScriptRequestStateBadge } from './ScriptRequestStateBadge';
import { isFeatureOff, useScriptRequestList } from './useScriptRequests';
import { isShown, kindWords, WITHHELD } from './withheld';

const WAITING: ScriptRequestState[] = ['Waiting'];
const OTHERS: ScriptRequestState[] = ['Running', 'Succeeded', 'Failed', 'Unknown', 'Refused', 'Expired', 'Withdrawn'];

function RequestEntry({ request }: { request: ScriptRequestRead }) {
  return (
    <li>
      <Link
        to={ROUTES.SCRIPT_REQUEST(request.id)}
        className="block rounded-md border border-border p-3 hover:bg-muted transition-colors"
      >
        <span className="flex items-center justify-between gap-2">
          <span className="min-w-0 break-words text-sm font-medium">
            #{request.id} {isShown(request) ? request.script : kindWords(request.kind)}
          </span>
          <ScriptRequestStateBadge state={request.state} />
        </span>
        <span className="mt-1 block truncate text-sm text-muted-foreground">
          {isShown(request) ? <PlainText text={request.reason} /> : WITHHELD}
        </span>
        <span className="mt-1 block text-xs text-muted-foreground">{formatApiTime(request.createdAt)}</span>
      </Link>
    </li>
  );
}

function Section({ title, states, empty }: { title: string; states: ScriptRequestState[]; empty: string }) {
  const list = useScriptRequestList(states);
  const requests = list.data?.pages.flatMap((page) => page.result);

  return (
    <section aria-label={title} className="mb-8">
      <h2 className="mb-2 text-sm font-semibold">{title}</h2>
      {list.error && <Failure message={`The list could not be loaded. ${reasonOf(list.error)}`} />}
      {!requests && !list.error && <Loading />}
      {requests && (requests.length === 0 ? (
        <p className="text-sm text-muted-foreground">{empty}</p>
      ) : (
        <ul className="space-y-2">
          {requests.map((request) => <RequestEntry key={request.id} request={request} />)}
        </ul>
      ))}
      {list.hasNextPage && (
        <button
          type="button"
          onClick={() => void list.fetchNextPage()}
          disabled={list.isFetchingNextPage}
          className="mt-3 h-9 px-4 rounded-md border border-border text-sm hover:bg-muted disabled:opacity-50 transition-colors"
        >
          Load older
        </button>
      )}
    </section>
  );
}

function Lists() {
  const waiting = useScriptRequestList(WAITING);
  if (isFeatureOff(waiting.error)) {
    return <p className="text-sm text-muted-foreground">Script requests are not switched on for this installation.</p>;
  }

  return (
    <>
      <Section title="Waiting for a decision" states={WAITING} empty="Nothing is waiting." />
      <Section title="Running and finished" states={OTHERS} empty="Nothing has been decided yet." />
    </>
  );
}

/** Lists the script requests which wait for a decision and those which no longer do. */
export function ScriptRequestsPage() {
  return (
    <div className="mx-auto max-w-3xl px-4 py-6">
      <h1 className="mb-4 text-lg font-medium">Script requests</h1>
      <Lists />
    </div>
  );
}
