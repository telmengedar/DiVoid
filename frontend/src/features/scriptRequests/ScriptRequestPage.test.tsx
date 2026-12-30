import { afterAll, afterEach, beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, useNavigate } from 'react-router-dom';
import { QueryClient, QueryClientProvider, onlineManager } from '@tanstack/react-query';
import { http, HttpResponse } from 'msw';
import { setupServer } from 'msw/node';
import { AppRoutes } from '@/app/routes';
import { createApiClient } from '@/lib/api';
import { API_BASE_URL } from '@/lib/constants';
import type { ScriptRequestDetails, UserDetails } from '@/types/divoid';
import { parseApiTime } from '@/features/apiKeys/apiKeyRows';

const session = vi.hoisted(() => ({
  mode: 'oidc',
  isAuthenticated: true,
  isLoading: false,
  user: { access_token: 'browser-token', profile: { name: 'Releaser' } },
  signinRedirect: () => Promise.resolve(),
  signinSilent: () => Promise.resolve(null),
}));

vi.mock('@/features/auth/AppSession', () => ({ useAuth: () => session }));
vi.mock('@/components/layout', () => ({ AppShell: ({ children }: { children: React.ReactNode }) => <>{children}</> }));

const waiting: ScriptRequestDetails = {
  id: 7,
  script: 'promote',
  text: '#!/bin/sh\n# <img src=x onerror="alert(1)">\necho "$1"\n',
  parameters: { repository: 'owner/name', target: 'master' },
  link: 'https://github.com/owner/name/compare/master...abc',
  reason: '<script>alert("reason")</script>',
  requesterId: 2,
  subject: '[agent]',
  createdAt: '2026-12-30T14:00:00.0000000',
  expiresAt: '2026-12-31T14:00:00.0000000',
  state: 'Waiting',
};

const me: UserDetails = {
  id: 1, name: 'Releaser', email: null, enabled: true,
  createdAt: '2026-01-01T00:00:00Z', permissions: ['read'], homeNodeId: null,
};

let stored: ScriptRequestDetails;
let decisions: { verb: string; body: string; authorization: string | null }[];
let userReads: number;

const url = (path: string) => `${API_BASE_URL}${path}`;
const server = setupServer(
  http.get(url('/users/me'), () => HttpResponse.json(me)),
  http.get(url('/users/:id'), ({ params }) => {
    userReads += 1;
    return HttpResponse.json({ ...me, id: Number(params.id), name: params.id === '2' ? 'Agent' : 'Releaser' });
  }),
  http.get(url('/script-requests/7'), () => HttpResponse.json(stored)),
  http.post(url('/script-requests/7/:verb'), async ({ params, request }) => {
    const body = await request.text();
    decisions.push({ verb: String(params.verb), body, authorization: request.headers.get('Authorization') });
    stored = params.verb === 'approval'
      ? { ...waiting, state: 'Running', decidedBy: 1, decidedAt: '2026-12-30T14:05:00' }
      : { ...waiting, state: 'Refused', decidedBy: 1, decidedAt: '2026-12-30T14:05:00', refusal: JSON.parse(body).reason };
    return HttpResponse.json(stored);
  }),
);

beforeAll(() => server.listen({ onUnhandledRequest: 'error' }));
beforeEach(() => {
  stored = waiting;
  decisions = [];
  userReads = 0;
  session.mode = 'oidc';
  me.permissions = ['read'];
});
afterEach(() => {
  cleanup();
  server.resetHandlers();
  onlineManager.setOnline(true);
});
afterAll(() => server.close());

function open(path = '/script-requests/7') {
  const queryClient = new QueryClient();
  render(
    <QueryClientProvider client={queryClient}>
      <MemoryRouter initialEntries={[path]}>
        <AppRoutes />
      </MemoryRouter>
    </QueryClientProvider>,
  );
  return userEvent.setup();
}

const script = () => within(screen.getByRole('region', { name: 'Script' }));
const failWith = (status: number, code: string, text: string) =>
  server.use(http.post(url('/script-requests/7/:verb'), () => HttpResponse.json({ code, text }, { status })));

describe('ScriptRequestPage before a decision', () => {
  it('shows who asks, why, with what, the whole script and the link, all as plain text, and sends nothing', async () => {
    open();

    expect(await screen.findByRole('heading', { name: '#7 promote' })).toBeInTheDocument();
    expect(screen.getByText('waiting')).toBeInTheDocument();
    expect(screen.getByText('User id 2 ([agent])', { normalizer: (text) => text })).toBeInTheDocument();
    expect(screen.getByText(waiting.reason)).toBeInTheDocument();
    expect(screen.getByText('owner/name')).toBeInTheDocument();
    expect(screen.getByText('Parameter target')).toBeInTheDocument();
    expect(script().getByText((_, node) => node?.tagName === 'PRE' && node.textContent === waiting.text)).toBeInTheDocument();
    expect(screen.getByRole('link', { name: waiting.link ?? '' })).toHaveAttribute('href', waiting.link);
    expect(screen.getByText(parseApiTime(waiting.createdAt).toLocaleString())).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Yes, run it' })).toBeEnabled();
    expect(screen.getByRole('button', { name: 'No' })).toBeEnabled();
    expect(document.querySelector('img, script')).toBeNull();
    expect(decisions).toEqual([]);
    expect(userReads).toBe(0);
  });

  it('names the requester for a session which may read users', async () => {
    me.permissions = ['admin', 'read'];
    open();

    expect(await screen.findByText('Agent (id 2)', { exact: false })).toBeInTheDocument();
  });

  it('offers no decision to a session with an API key and says why', async () => {
    Object.assign(session, { mode: 'api-key', client: createApiClient(() => 'key', undefined, undefined, API_BASE_URL) });
    open();

    expect(await screen.findByText(/A session with an API key cannot/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Yes, run it' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'No' })).not.toBeInTheDocument();
  });
});

describe('ScriptRequestPage deciding', () => {
  it('sends Yes once, shows the run and follows it to its result and output', async () => {
    const user = open();
    await user.click(await screen.findByRole('button', { name: 'Yes, run it' }));

    expect(await screen.findByText('Released. The script is running.')).toBeInTheDocument();
    expect(decisions).toEqual([{ verb: 'approval', body: '', authorization: 'Bearer browser-token' }]);
    expect(screen.queryByRole('button', { name: 'Yes, run it' })).not.toBeInTheDocument();
    expect(screen.getByText(/Releaser|User id 1/, { selector: 'dd' })).toBeInTheDocument();

    stored = { ...stored, state: 'Succeeded', exitCode: 0, output: 'done <b>not markup</b>', finishedAt: '2026-12-30T14:06:00' };

    expect(await screen.findByText('The script ran and succeeded.', {}, { timeout: 6_000 })).toBeInTheDocument();
    expect(screen.getByRole('region', { name: 'Output' })).toHaveTextContent('done <b>not markup</b>');
    expect(screen.getByText('Exit code').nextElementSibling).toHaveTextContent('0');
    expect(screen.getByText('Ended at')).toBeInTheDocument();
  }, 10_000);

  it('asks for an optional reason before No and sends it', async () => {
    const user = open();
    await user.click(await screen.findByRole('button', { name: 'No' }));
    expect(decisions).toEqual([]);
    await user.click(screen.getByRole('button', { name: 'Cancel' }));
    await user.click(screen.getByRole('button', { name: 'No' }));
    await user.type(screen.getByLabelText('Reason (optional)'), '  not today ');
    await user.click(screen.getByRole('button', { name: 'Send No' }));

    expect(await screen.findByText('Refused. The script did not run.')).toBeInTheDocument();
    expect(decisions.map(({ verb, body }) => [verb, JSON.parse(body)])).toEqual([['refusal', { reason: 'not today' }]]);
    expect(screen.getByText('Reason for No').nextElementSibling).toHaveTextContent('not today');
  });

  it('sends No without a reason', async () => {
    const user = open();
    await user.click(await screen.findByRole('button', { name: 'No' }));
    await user.click(screen.getByRole('button', { name: 'Send No' }));

    expect(await screen.findByText('Refused. The script did not run.')).toBeInTheDocument();
    expect(JSON.parse(decisions[0].body)).toEqual({});
    expect(screen.queryByText('Reason for No')).not.toBeInTheDocument();
  });

  it('keeps the request waiting and says so when the runner is busy', async () => {
    failWith(409, 'script_runner_busy', 'No script can be started now.');
    const user = open();
    await user.click(await screen.findByRole('button', { name: 'Yes, run it' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('Busy: no script can be started now');
    expect(screen.getByRole('button', { name: 'Yes, run it' })).toBeEnabled();
  });

  it.each([
    ['Expired', 'Expired without a decision. The script did not run.'],
    ['Failed', 'The script ran and failed.'],
    ['Unknown', 'Nobody knows how far the run got. Look at the target before asking again.'],
  ] as const)('reloads a request which became %s meanwhile and says so', async (state, outcome) => {
    failWith(409, 'script_request_not_waiting', 'The script request no longer waits for a decision.');
    const user = open();
    const yes = await screen.findByRole('button', { name: 'Yes, run it' });
    stored = { ...waiting, state };
    await user.click(yes);

    expect(await screen.findByRole('alert')).toHaveTextContent('already decided or has expired');
    expect(await screen.findByText(outcome)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Yes, run it' })).not.toBeInTheDocument();
  });

  it.each([
    [403, 'authorization_missingscope', 'The user is not on the release list', 'You are not allowed to decide this request. The user is not on the release list'],
    [400, 'badparameter', 'Reason is too long', 'The decision was not accepted. Reason is too long'],
  ])('words a %i answer', async (status, code, text, message) => {
    failWith(status, code, text);
    const user = open();
    await user.click(await screen.findByRole('button', { name: 'Yes, run it' }));

    expect(await screen.findByRole('alert')).toHaveTextContent(message);
    expect(screen.getByText('waiting')).toBeInTheDocument();
  });

  it('sends a decision taken offline at once instead of queueing it, and says when no answer arrives', async () => {
    server.use(http.post(url('/script-requests/7/:verb'), () => HttpResponse.error()));
    const user = open();
    const yes = await screen.findByRole('button', { name: 'Yes, run it' });
    onlineManager.setOnline(false);
    await user.click(yes);

    expect(await screen.findByRole('alert')).toHaveTextContent('No answer arrived');
  });

  it('cannot be pressed twice while the decision is on its way', async () => {
    let release = () => {};
    server.use(http.post(url('/script-requests/7/:verb'), async () => {
      decisions.push({ verb: 'approval', body: '', authorization: null });
      await new Promise<void>((resolve) => { release = resolve; });
      return HttpResponse.json({ ...waiting, state: 'Running' });
    }));
    const user = open();
    const yes = await screen.findByRole('button', { name: 'Yes, run it' });
    await user.click(yes);

    expect(await screen.findByText('Sending your decision…')).toBeInTheDocument();
    expect(yes).toBeDisabled();
    expect(screen.getByRole('button', { name: 'No' })).toBeDisabled();
    await user.click(yes);
    release();
    expect(await screen.findByText('waiting')).toBeInTheDocument();
    await waitFor(() => expect(decisions).toHaveLength(1));
  });
});

describe('ScriptRequestPage changing to another request', () => {
  function Jump() {
    const navigate = useNavigate();
    return (
      <>
        <button type="button" onClick={() => navigate('/script-requests/7')}>to seven</button>
        <button type="button" onClick={() => navigate(-1)}>back to eight</button>
      </>
    );
  }

  async function onSevenAfterEight() {
    server.use(http.get(url('/script-requests/8'), () => HttpResponse.json({ ...waiting, id: 8 })));
    render(
      <QueryClientProvider client={new QueryClient()}>
        <MemoryRouter initialEntries={['/script-requests/8']}>
          <Jump />
          <AppRoutes />
        </MemoryRouter>
      </QueryClientProvider>,
    );
    const user = userEvent.setup();
    await screen.findByRole('heading', { name: '#8 promote' });
    await user.click(screen.getByRole('button', { name: 'to seven' }));
    await screen.findByRole('heading', { name: '#7 promote' });
    return user;
  }

  async function backToEight(user: ReturnType<typeof userEvent.setup>) {
    await user.click(screen.getByRole('button', { name: 'back to eight' }));
    expect(screen.getByRole('heading', { name: '#8 promote' })).toBeInTheDocument();
  }

  it('takes neither the open No form nor the typed reason along', async () => {
    const user = await onSevenAfterEight();
    await user.click(screen.getByRole('button', { name: 'No' }));
    await user.type(screen.getByLabelText('Reason (optional)'), 'for seven');
    await backToEight(user);

    expect(screen.queryByLabelText('Reason (optional)')).not.toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'No' }));
    expect(screen.getByLabelText('Reason (optional)')).toHaveValue('');
  });

  it('takes no error along', async () => {
    failWith(409, 'script_runner_busy', 'No script can be started now.');
    const user = await onSevenAfterEight();
    await user.click(screen.getByRole('button', { name: 'Yes, run it' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('Busy');
    await backToEight(user);

    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });

  it('takes no pending decision along', async () => {
    server.use(http.post(url('/script-requests/7/:verb'), () => new Promise<never>(() => {})));
    const user = await onSevenAfterEight();
    await user.click(screen.getByRole('button', { name: 'Yes, run it' }));
    expect(await screen.findByText('Sending your decision…')).toBeInTheDocument();
    await backToEight(user);

    expect(screen.queryByText('Sending your decision…')).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Yes, run it' })).toBeEnabled();
  });
});

describe('ScriptRequestPage text from others', () => {
  it('names what would be invisible or reorder it, in every place, and leaves ordinary text alone', async () => {
    me.permissions = ['admin', 'read'];
    server.use(http.get(url('/users/:id'), () => HttpResponse.json({ ...me, id: 2, name: 'Ag\u200Bent' })));
    stored = {
      ...waiting,
      state: 'Refused',
      reason: '\u202Edesrever\u202C \u2764\uFE0F\tok\r\nnext',
      subject: '[a\u2066b]',
      refusal: 'no\u00ADpe',
      output: 'a\u001Bb\u2028c',
      text: 'echo \u{E0041}hi\u200F\n',
      parameters: { target: 'ma\u200Dster' },
    };
    open();

    const field = (term: string) => screen.getByText(term).nextElementSibling;
    expect(await screen.findByText('Reason')).toBeInTheDocument();
    expect(field('Reason')?.textContent).toBe('[U+202E]desrever[U+202C] \u2764\uFE0F\tok\r\nnext');
    await waitFor(() => expect(field('Asked by')?.textContent).toBe('Ag[U+200B]ent (id 2) ([a[U+2066]b])'));
    expect(field('Reason for No')?.textContent).toBe('no[U+00AD]pe');
    expect(field('Parameter target')?.textContent).toBe('ma[U+200D]ster');
    expect(screen.getByRole('region', { name: 'Output' }).querySelector('pre')?.textContent).toBe('a[U+001B]b[U+2028]c');
    expect(script().getByText('[U+E0041]').closest('pre')?.textContent).toBe('echo [U+E0041]hi[U+200F]\n');
  });
});

describe('ScriptRequestPage against a second tap', () => {
  it('puts Send No where Yes was and Cancel where No was', async () => {
    const user = open();
    const yes = await screen.findByRole('button', { name: 'Yes, run it' });
    const row = yes.parentElement;
    expect([...(row?.children ?? [])].map((button) => button.textContent)).toEqual(['Yes, run it', 'No']);
    expect(row).toHaveClass('flex', 'justify-between');

    await user.click(screen.getByRole('button', { name: 'No' }));

    const formRow = screen.getByRole('button', { name: 'Send No' }).parentElement;
    expect([...(formRow?.children ?? [])].map((button) => button.textContent)).toEqual(['Send No', 'Cancel']);
    expect(formRow).toHaveClass('flex', 'justify-between');
  });

  it('cannot send No twice while it is on its way', async () => {
    server.use(http.post(url('/script-requests/7/:verb'), () => new Promise<never>(() => {})));
    const user = open();
    await user.click(await screen.findByRole('button', { name: 'No' }));
    await user.click(screen.getByRole('button', { name: 'Send No' }));

    expect(await screen.findByText('Sending your decision…')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Send No' })).toBeDisabled();
  });

  it('asks again on every visit, although the app keeps other data for five minutes', async () => {
    let reads = 0;
    server.use(http.get(url('/script-requests/7'), () => {
      reads += 1;
      return HttpResponse.json(stored);
    }));
    server.use(http.get(url('/script-requests'), () => HttpResponse.json({ result: [stored], total: 1 })));
    let lists = 0;
    server.events.on('request:start', ({ request }) => {
      if (new URL(request.url).search.includes('state=Waiting')) lists += 1;
    });
    render(
      <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { staleTime: 5 * 60_000 } } })}>
        <MemoryRouter initialEntries={['/script-requests']}>
          <AppRoutes />
        </MemoryRouter>
      </QueryClientProvider>,
    );
    const user = userEvent.setup();
    const openFromList = async () => user.click((await screen.findAllByRole('link', { name: /#7 promote/ }))[0]);

    await openFromList();
    await waitFor(() => expect(reads).toBe(1));
    await user.click(await screen.findByRole('link', { name: 'All script requests' }));
    await waitFor(() => expect(lists).toBe(2));
    await openFromList();
    await waitFor(() => expect(reads).toBe(2));
    server.events.removeAllListeners();
  });
});

describe('ScriptRequestPage without a request', () => {
  it('says that there is none or the feature is off on 404', async () => {
    server.use(http.get(url('/script-requests/7'), () => new HttpResponse(null, { status: 404 })));
    open();

    expect(await screen.findByRole('alert')).toHaveTextContent('There is no script request 7, or script requests are not switched on');
  });

  it('reports another failure to load', async () => {
    server.use(http.get(url('/script-requests/7'), () =>
      HttpResponse.json({ code: 'unhandled', text: 'Something broke' }, { status: 500 })));
    open();

    expect(await screen.findByRole('alert')).toHaveTextContent('The request could not be loaded. Something broke');
  });

  it('refuses an address which is no request id without asking the service', async () => {
    open('/script-requests/abc');

    expect(await screen.findByRole('alert')).toHaveTextContent('not a script request address');
  });

  it('keeps the shown request and says so when a reload fails', async () => {
    failWith(409, 'script_runner_busy', 'No script can be started now.');
    const user = open();
    const yes = await screen.findByRole('button', { name: 'Yes, run it' });
    server.use(http.get(url('/script-requests/7'), () =>
      HttpResponse.json({ code: 'unhandled', text: 'Something broke' }, { status: 500 })));
    await user.click(yes);

    expect(await screen.findByText('The request could not be reloaded. Something broke')).toBeInTheDocument();
    expect(screen.getByRole('heading', { name: '#7 promote' })).toBeInTheDocument();
  });
});
