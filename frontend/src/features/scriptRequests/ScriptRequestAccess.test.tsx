import { afterAll, afterEach, beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider, onlineManager } from '@tanstack/react-query';
import { http, HttpResponse } from 'msw';
import { setupServer } from 'msw/node';
import { AppRoutes } from '@/app/routes';
import { parseApiTime } from '@/features/apiKeys/apiKeyRows';
import { createApiClient } from '@/lib/api';
import { API_BASE_URL } from '@/lib/constants';
import type { ScriptRequestDetails, ScriptRequestRead, WithheldScriptRequest } from '@/types/divoid';
import { CHANGE_DECLARATION, CHANGE_STEPS, PROMOTE_DECLARATION, QUERY_DECLARATION } from './scriptRequestFixtures';
import { isShown } from './withheld';

const session = vi.hoisted(() => ({
  mode: 'oidc',
  isAuthenticated: true,
  isLoading: false,
  user: { access_token: 'browser-token' },
  signinRedirect: () => Promise.resolve(),
  signinSilent: () => Promise.resolve(null),
}));

vi.mock('@/features/auth/AppSession', () => ({ useAuth: () => session }));
vi.mock('@/components/layout', () => ({ AppShell: ({ children }: { children: React.ReactNode }) => <>{children}</> }));

const withheld: WithheldScriptRequest = {
  id: 7,
  kind: 'postgres',
  state: 'Waiting',
  createdAt: '2026-12-30T14:00:00.0000000',
  expiresAt: '2026-12-31T14:00:00.0000000',
  path: '/script-requests/7',
};

const finished: ScriptRequestDetails = {
  ...withheld,
  kind: 'script',
  script: 'promote',
  text: 'echo',
  declaration: PROMOTE_DECLARATION,
  parameters: {},
  reason: 'ship it',
  requesterId: 2,
  state: 'Succeeded',
  output: 'the secret rows',
};

const calls: ScriptRequestDetails = {
  ...finished, kind: 'http', script: 'mamgo', declaration: CHANGE_DECLARATION, text: CHANGE_STEPS, checksum: 'abc',
};

const query: ScriptRequestDetails = {
  ...finished, kind: 'postgres', script: 'mamgo-reading', declaration: QUERY_DECLARATION, text: 'SELECT 1',
  output: '["secret"]\n[1]',
};

let stored: ScriptRequestRead;
const emptied = (request: ScriptRequestRead) => (isShown(request) ? { ...request, output: null } : request);
let deletions: string[];

const url = (path: string) => `${API_BASE_URL}${path}`;
const server = setupServer(
  http.get(url('/users/me'), () => HttpResponse.json({ id: 1, permissions: ['read'] })),
  http.get(url('/script-requests'), ({ request }) =>
    HttpResponse.json(new URL(request.url).search.includes('state=Waiting')
      ? { result: [stored], total: 1 }
      : { result: [], total: 0 })),
  http.get(url('/script-requests/7'), () => HttpResponse.json(stored)),
  http.delete(url('/script-requests/7/output'), ({ request }) => {
    deletions.push(new URL(request.url).pathname);
    stored = emptied(stored);
    return HttpResponse.json(stored);
  }),
);

beforeAll(() => server.listen({ onUnhandledRequest: 'error' }));
beforeEach(() => {
  stored = finished;
  deletions = [];
  session.mode = 'oidc';
});
afterEach(() => {
  cleanup();
  vi.useRealTimers();
  server.resetHandlers();
  onlineManager.setOnline(true);
});
afterAll(() => server.close());

function open(path = '/script-requests/7') {
  render(
    <QueryClientProvider client={new QueryClient()}>
      <MemoryRouter initialEntries={[path]}>
        <AppRoutes />
      </MemoryRouter>
    </QueryClientProvider>,
  );
  return userEvent.setup();
}

const terms = () => screen.getAllByRole('term').map((term) => term.textContent);
const time = (value: string) => parseApiTime(value).toLocaleString();
const emptyButton = () => screen.queryByRole('button', { name: 'Empty the result' });
const failWith = (status: number, code: string, text: string) =>
  server.use(http.delete(url('/script-requests/7/output'), () => HttpResponse.json({ code, text }, { status })));

async function confirmEmptying(user: ReturnType<typeof userEvent.setup>) {
  await user.click(await screen.findByRole('button', { name: 'Empty the result' }));
  await user.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Empty it' }));
}

describe('a request whose content is withheld', () => {
  it('shows number, kind, state and times, says that the content is not shown, and offers no decision', async () => {
    stored = withheld;
    open();

    expect(await screen.findByRole('heading', { level: 1, name: '#7 Database query' })).toBeInTheDocument();
    expect(screen.getByText('waiting')).toBeInTheDocument();
    expect(screen.getByText(/The content is not shown to you\./)).toBeInTheDocument();
    expect(terms()).toEqual(['Asked at', 'Waits until']);
    expect(screen.getByText('Waits until').nextElementSibling).toHaveTextContent(time(withheld.expiresAt));
    expect(screen.queryByRole('button')).not.toBeInTheDocument();
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });

  it('reads null content as withheld too and gives the times of a finished request', async () => {
    const nulled = {
      ...withheld, kind: 'script', state: 'Succeeded', text: null, script: null, output: null, requesterId: null,
      decidedAt: '2026-12-30T14:05:00', finishedAt: '2026-12-30T14:06:00',
    };
    server.use(http.get(url('/script-requests/7'), () => HttpResponse.json(nulled)));
    open();

    expect(await screen.findByRole('heading', { level: 1, name: '#7 Script run' })).toBeInTheDocument();
    expect(terms()).toEqual(['Asked at', 'Decided at', 'Ended at']);
    expect(screen.getByText('Decided at').nextElementSibling).toHaveTextContent(time(nulled.decidedAt));
    expect(screen.getByText('Ended at').nextElementSibling).toHaveTextContent(time(nulled.finishedAt));
    expect(screen.queryByRole('button')).not.toBeInTheDocument();
  });

  it.each([['http', 'HTTP calls'], ['ftp', 'ftp']])('names the kind %s', async (kind, words) => {
    stored = { ...withheld, kind };
    open();

    expect(await screen.findByRole('heading', { level: 1, name: `#7 ${words}` })).toBeInTheDocument();
  });

  it('says in the list that the content is not shown', async () => {
    stored = withheld;
    open('/script-requests');

    const entry = await screen.findByRole('link', { name: /#7 Database query/ });
    expect(entry).toHaveTextContent('The content is not shown to you.');
    expect(entry).toHaveTextContent('waiting');
    expect(entry).toHaveAttribute('href', '/script-requests/7');
  });

  it('says when it could not be reloaded', async () => {
    stored = { ...withheld, state: 'Running' };
    open();
    await screen.findByRole('heading', { level: 1 });
    server.use(http.get(url('/script-requests/7'), () =>
      HttpResponse.json({ code: 'unhandled', text: 'Something broke' }, { status: 500 })));

    expect(await screen.findByRole('alert', {}, { timeout: 6_000 })).toHaveTextContent(
      'The request could not be reloaded. Something broke',
    );
    expect(screen.getByText(/The content is not shown to you\./)).toBeInTheDocument();
  }, 10_000);
});

describe('emptying a stored result', () => {
  it.each([
    ['a known script', finished],
    ['a free change', calls],
    ['a query', query],
  ])('empties the result of %s only after a confirmation', async (_, request) => {
    stored = request;
    const user = open();
    await user.click(await screen.findByRole('button', { name: 'Empty the result' }));
    const dialog = screen.getByRole('dialog', { name: 'Empty the result' });
    expect(dialog).toHaveTextContent('This cannot be undone.');
    await user.click(within(dialog).getByRole('button', { name: 'Cancel' }));
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(deletions).toEqual([]);
    expect(screen.getByText(/secret/)).toBeInTheDocument();

    await confirmEmptying(user);

    expect(await screen.findByText('The stored result was emptied.')).toBeInTheDocument();
    expect(deletions).toEqual([new URL(url('/script-requests/7/output'), window.location.origin).pathname]);
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(screen.queryByText(/secret/)).not.toBeInTheDocument();
    expect(emptyButton()).not.toBeInTheDocument();
  });

  it.each([
    [403, 'authorization_missingscope', 'Not on the release list', 'You are not allowed to empty this result. Not on the release list'],
    [409, 'script_request_running', 'It runs.', 'The result was not emptied. It runs.'],
    [404, 'data_entitynotfound', 'No such request.', 'The result was not emptied. No such request.'],
  ])('shows a %i refusal and keeps the result', async (status, code, text, message) => {
    failWith(status, code, text);
    const user = open();
    await confirmEmptying(user);

    expect(await screen.findByRole('alert')).toHaveTextContent(message);
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(screen.getByRole('region', { name: 'Output' })).toHaveTextContent('the secret rows');
    expect(screen.queryByText('The stored result was emptied.')).not.toBeInTheDocument();
  });

  it('sends at once when offline and says when no answer arrives', async () => {
    server.use(http.delete(url('/script-requests/7/output'), () => HttpResponse.error()));
    const user = open();
    await screen.findByRole('button', { name: 'Empty the result' });
    onlineManager.setOnline(false);
    await confirmEmptying(user);

    expect(await screen.findByRole('alert')).toHaveTextContent('No answer arrived. The result may have been emptied');
  });

  it('leaves open whether the result was emptied when the request times out', async () => {
    let asked = false;
    server.use(http.delete(url('/script-requests/7/output'), async () => {
      asked = true;
      await new Promise(() => {});
    }));
    const user = open();
    await user.click(await screen.findByRole('button', { name: 'Empty the result' }));
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'], shouldAdvanceTime: true });
    fireEvent.click(screen.getByRole('button', { name: 'Empty it' }));
    await waitFor(() => expect(asked).toBe(true));

    await act(() => vi.advanceTimersByTimeAsync(30_000));

    expect(await screen.findByRole('alert')).toHaveTextContent('No answer arrived. The result may have been emptied');
  });

  it('cannot be confirmed twice', async () => {
    let release = () => {};
    server.use(http.delete(url('/script-requests/7/output'), async () => {
      await new Promise<void>((resolve) => { release = resolve; });
      return HttpResponse.json({ ...finished, output: null });
    }));
    const user = open();
    await confirmEmptying(user);

    expect(await screen.findByRole('button', { name: 'Emptying…' })).toBeDisabled();
    release();
    expect(await screen.findByText('The stored result was emptied.')).toBeInTheDocument();
  });

  it.each([
    ['runs', { ...finished, state: 'Running' }, 'oidc'],
    ['has no output', { ...finished, output: null }, 'oidc'],
    ['is read with an API key', finished, 'api-key'],
  ] as const)('is not offered while the request %s', async (_, request, mode) => {
    stored = request;
    if (mode === 'api-key') {
      Object.assign(session, { mode, client: createApiClient(() => 'key', undefined, undefined, API_BASE_URL) });
    }
    open();

    expect(await screen.findByRole('heading', { level: 1 })).toBeInTheDocument();
    expect(emptyButton()).not.toBeInTheDocument();
  });

  it('no longer points a failed change at an output which is gone', async () => {
    stored = { ...calls, state: 'Failed' };
    const user = open();
    expect(await screen.findByText('The run failed. The output says how far it got.')).toBeInTheDocument();

    await confirmEmptying(user);

    expect(await screen.findByText('The run failed.')).toBeInTheDocument();
  });
});
