import { afterAll, afterEach, beforeAll, describe, expect, it, vi } from 'vitest';
import { cleanup, render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { http, HttpResponse } from 'msw';
import { setupServer } from 'msw/node';
import { AppRoutes } from '@/app/routes';
import { API_BASE_URL } from '@/lib/constants';
import type { ScriptRequestDetails, ScriptRequestState } from '@/types/divoid';

vi.mock('@/features/auth/AppSession', () => ({
  useAuth: () => ({
    mode: 'oidc',
    isAuthenticated: true,
    isLoading: false,
    user: { access_token: 'browser-token' },
    signinRedirect: () => Promise.resolve(),
    signinSilent: () => Promise.resolve(null),
  }),
}));
vi.mock('@/components/layout', () => ({ AppShell: ({ children }: { children: React.ReactNode }) => <>{children}</> }));

function request(id: number, state: ScriptRequestState): ScriptRequestDetails {
  return {
    id, kind: 'script', path: `/script-requests/${id}`, script: 'promote', text: 'echo', declaration: '{}', parameters: {}, reason: `reason <b>${id}</b>`, requesterId: 2,
    createdAt: '2026-12-30T14:00:00', expiresAt: '2026-12-31T14:00:00', state,
  };
}

const url = (path: string) => `${API_BASE_URL}${path}`;
let queries: string[] = [];
const server = setupServer(
  http.get(url('/script-requests'), ({ request: incoming }) => {
    const search = new URL(incoming.url).search;
    queries.push(search);
    if (search.includes('state=Waiting')) return HttpResponse.json({ result: [request(9, 'Waiting')], total: 1 });
    return search.includes('continue=1')
      ? HttpResponse.json({ result: [request(3, 'Refused')], total: 2 })
      : HttpResponse.json({ result: [request(5, 'Succeeded')], total: 2, continue: 1 });
  }),
  http.get(url('/script-requests/9'), () => HttpResponse.json(request(9, 'Waiting'))),
  http.get(url('/users/me'), () => HttpResponse.json({ id: 1, permissions: ['read'] })),
);

beforeAll(() => server.listen({ onUnhandledRequest: 'error' }));
afterEach(() => {
  cleanup();
  server.resetHandlers();
  queries = [];
});
afterAll(() => server.close());

function open() {
  render(
    <QueryClientProvider client={new QueryClient()}>
      <MemoryRouter initialEntries={['/script-requests']}>
        <AppRoutes />
      </MemoryRouter>
    </QueryClientProvider>,
  );
  return userEvent.setup();
}

const region = (name: string) => within(screen.getByRole('region', { name }));

describe('ScriptRequestsPage', () => {
  it('lists waiting requests apart from the others and loads older ones on demand', async () => {
    const user = open();

    expect(await screen.findByRole('link', { name: /#9 promote/ })).toHaveAttribute('href', '/script-requests/9');
    expect(region('Waiting for a decision').getByText('reason <b>9</b>')).toBeInTheDocument();
    expect(await region('Running and finished').findByText('succeeded')).toBeInTheDocument();
    expect(queries).toContain('?state=Waiting&count=50');
    expect(queries).toContain('?state=Running,Succeeded,Failed,Unknown,Refused,Expired,Withdrawn&count=50');

    await user.click(screen.getByRole('button', { name: 'Load older' }));

    expect(await region('Running and finished').findByRole('link', { name: /#3 promote/ })).toBeInTheDocument();
    expect(region('Running and finished').getByRole('link', { name: /#5 promote/ })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Load older' })).not.toBeInTheDocument();
  });

  it('keeps a withdrawn request under those which no longer wait', async () => {
    server.use(http.get(url('/script-requests'), ({ request: incoming }) => {
      const states = new URL(incoming.url).searchParams.get('state')?.split(',') ?? [];
      const result = states.includes('Withdrawn') ? [request(4, 'Withdrawn')] : [];
      return HttpResponse.json({ result, total: result.length });
    }));
    open();

    expect(await screen.findByText('Nothing is waiting.')).toBeInTheDocument();
    const entry = await region('Running and finished').findByRole('link', { name: /#4 promote/ });
    expect(within(entry).getByText('withdrawn')).toHaveClass('bg-muted', 'text-muted-foreground');
  });

  it('names hidden characters in the reason of a list entry', async () => {
    server.use(http.get(url('/script-requests'), () =>
      HttpResponse.json({ result: [{ ...request(9, 'Waiting'), reason: 'a\u200Bb' }], total: 1 })));
    open();

    const [entry] = await screen.findAllByRole('link', { name: /#9 promote/ });
    expect(entry).toHaveTextContent('a[U+200B]b');
  });

  it('opens a request from the list', async () => {
    const user = open();
    await user.click(await screen.findByRole('link', { name: /#9 promote/ }));

    expect(await screen.findByRole('heading', { name: 'promote' })).toBeInTheDocument();
    expect(screen.getByText('#9')).toBeInTheDocument();
  });

  it('says so when nothing is there', async () => {
    server.use(http.get(url('/script-requests'), () => HttpResponse.json({ result: [], total: 0 })));
    open();

    expect(await screen.findByText('Nothing is waiting.')).toBeInTheDocument();
    expect(await screen.findByText('Nothing has been decided yet.')).toBeInTheDocument();
  });

  it('says that the feature is off instead of showing lists on 404', async () => {
    server.use(http.get(url('/script-requests'), () => new HttpResponse(null, { status: 404 })));
    open();

    expect(await screen.findByText('Script requests are not switched on for this installation.')).toBeInTheDocument();
    expect(screen.queryByRole('region')).not.toBeInTheDocument();
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });

  it('reports a failure to load', async () => {
    server.use(http.get(url('/script-requests'), () =>
      HttpResponse.json({ code: 'unhandled', text: 'Something broke' }, { status: 500 })));
    open();

    const alerts = await screen.findAllByText('The list could not be loaded. Something broke');
    expect(alerts).toHaveLength(2);
  });
});
