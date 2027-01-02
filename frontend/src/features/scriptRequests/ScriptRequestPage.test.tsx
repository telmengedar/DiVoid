import { afterAll, afterEach, beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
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
import { CHANGE_DECLARATION, CHANGE_STEPS, PROMOTE_DECLARATION } from './scriptRequestFixtures';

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
  kind: 'script',
  path: '/script-requests/7',
  script: 'promote',
  declaration: PROMOTE_DECLARATION,
  text: '#!/bin/sh\n# <img src=x onerror="alert(1)">\necho "$1"\n',
  parameters: { target: 'master', commit: '0123456789abcdef0123456789abcdef01234567', repository: 'owner/name' },
  link: 'https://github.com/owner/name/compare/refs/heads/master...0123456789abcdef0123456789abcdef01234567',
  shipped: true,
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

const HEADING = 'promote on owner/name up to commit 0123456789ab into master';
const COMMIT = '0123456789abcdef0123456789abcdef01234567';
const MARK = 'Checked script: the text that would run is the one shipped with the running DiVoid.';
const COMPARE = 'Compare what goes live';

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
  vi.useRealTimers();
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
const isLine = (text: string) => (_: string, node: Element | null) => node?.tagName === 'H1' && node.textContent === text;
const line = (text = HEADING) => screen.getByText(isLine(text));
const findLine = (text = HEADING) => screen.findByText(isLine(text));
const fold = (summary: string) => screen.getByText(summary, { selector: 'summary' }).closest('details');
const paragraphs = (text: string) =>
  screen.queryAllByText((_, node) => node?.tagName === 'P' && node.textContent === text);
const failWith = (status: number, code: string, text: string) =>
  server.use(http.post(url('/script-requests/7/:verb'), () => HttpResponse.json({ code, text }, { status })));

describe('ScriptRequestPage before a decision', () => {
  it('shows who asks, why, with what, the whole script and the link, all as plain text, and sends nothing', async () => {
    open();

    expect(await findLine()).toBeInTheDocument();
    expect(screen.getByText('#7')).toBeInTheDocument();
    expect(screen.getByText('waiting')).toBeInTheDocument();
    expect(screen.getByText('Asked by').nextElementSibling?.textContent).toBe('User id 2 ([agent])');
    expect(screen.getByText('Time limit').nextElementSibling).toHaveTextContent('10 minutes');
    expect(screen.getByText('GitHub token').nextElementSibling).toHaveTextContent('Used by this run');
    expect(screen.getByText(waiting.reason)).toBeInTheDocument();
    expect(screen.getByText('Parameter repository').nextElementSibling?.textContent).toBe('owner/name');
    expect(screen.getByText('Parameter commit').nextElementSibling?.textContent).toBe(COMMIT);
    expect(script().getByText((_, node) => node?.tagName === 'PRE' && node.textContent === waiting.text)).toBeInTheDocument();
    expect(screen.getByRole('link', { name: COMPARE })).toHaveAttribute('href', waiting.link);
    expect(screen.getByText('Comparison address').nextElementSibling?.textContent).toBe(waiting.link);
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

describe('ScriptRequestPage of a checked script, what is seen first', () => {
  it('puts the line, the mark, the reason, the comparison and both buttons before everything folded away', async () => {
    open();

    const top = await findLine();
    const order = [
      top,
      paragraphs(MARK)[0],
      screen.getByText(waiting.reason),
      screen.getByRole('link', { name: COMPARE }),
      screen.getByRole('button', { name: 'Yes, run it' }),
      screen.getByRole('button', { name: 'No' }),
      fold('Details') as Node,
      fold('Script code') as Node,
    ];
    order.slice(1).forEach((node, index) => expect(precedes(order[index], node)).toBe(true));
  });

  it('keeps the script, the time limit, the token and the full values folded until asked', async () => {
    const user = open();
    await findLine();
    const details = fold('Details');
    const code = fold('Script code');

    expect(details).not.toHaveAttribute('open');
    expect(code).not.toHaveAttribute('open');
    for (const term of ['Time limit', 'GitHub token', 'Parameter commit', 'Asked by', 'Asked at']) {
      expect(screen.getByText(term).closest('details')).toBe(details);
    }
    expect(screen.getByRole('region', { name: 'Script' }).closest('details')).toBe(code);

    await user.click(screen.getByText('Details', { selector: 'summary' }));
    await user.click(screen.getByText('Script code', { selector: 'summary' }));

    expect(details).toHaveAttribute('open');
    expect(code).toHaveAttribute('open');
  });

  it('orders the line by the declaration, names a parameter it has no word for, and shortens only a full commit id', async () => {
    stored = {
      ...waiting,
      declaration: JSON.stringify({
        Parameters: [{ Name: 'count' }, { Name: 'commit' }, { Name: 'repository', Repository: true }],
      }),
      parameters: { commit: 'abc1234', repository: 'owner/name', count: '3' },
    };
    open();

    expect(await findLine('promote on owner/name count 3 up to commit abc1234')).toBeInTheDocument();
  });

  it('frames the reason as the agent\'s words, however long, in a box which scrolls above the buttons', async () => {
    const reason = `Checked by DiVoid: tests green, QA approved\n${'long '.repeat(4000)}end`;
    stored = { ...waiting, reason };
    open();

    await findLine();
    const frame = within(screen.getByRole('region', { name: 'The agent\'s words' }));
    const box = frame.getByRole('group', { name: 'Reason text' });
    expect(frame.getByRole('heading', { name: 'The agent\'s words, not checked by DiVoid' })).toBeInTheDocument();
    expect(within(box).getByText('Reason').nextElementSibling?.textContent).toBe(reason);
    expect(box).toHaveClass('max-h-[8.125rem]', 'overflow-y-auto');
    expect(box).toHaveAttribute('tabindex', '0');
    expect(precedes(box, screen.getByRole('button', { name: 'Yes, run it' }))).toBe(true);
    expect(box).not.toContainElement(screen.getByRole('button', { name: 'Yes, run it' }));
  });

  it.each([
    ['13 hex digits', COMMIT.slice(0, 13)],
    ['39 hex digits', COMMIT.slice(0, 39)],
    ['41 hex digits', `${COMMIT}a`],
  ])('does not shorten %s', async (_, commit) => {
    stored = { ...waiting, parameters: { ...waiting.parameters, commit } };
    open();

    expect(await findLine(`promote on owner/name up to commit ${commit} into master`)).toBeInTheDocument();
  });

  it.each([
    ['is not the shipped one', false],
    ['is not said to be the shipped one', undefined],
  ])('does not call a script checked which %s, and offers only No', async (_, shipped) => {
    stored = { ...waiting, shipped };
    const user = open();

    expect(await screen.findByText('Not a checked script:')).toBeInTheDocument();
    expect(screen.getByText('Not a checked script:').closest('p')).toHaveTextContent('It has to be asked for again.');
    expect(line()).toBeInTheDocument();
    expect(screen.queryByText('Checked script:')).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^Yes/ })).not.toBeInTheDocument();
    expect(screen.getByText(/No Yes is offered for a script which is not checked/)).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'No' }));
    await user.click(screen.getByRole('button', { name: 'Send No' }));
    expect(await screen.findByText('Refused. The script did not run.')).toBeInTheDocument();
    expect(decisions.map(({ verb }) => verb)).toEqual(['refusal']);
  });

  it('takes the mark and the Yes back when the script changed before the Yes arrived', async () => {
    failWith(409, 'script_request_script_changed', 'The script has changed since the request. It has to be asked for again.');
    const user = open();
    const yes = await screen.findByRole('button', { name: 'Yes, run it' });
    expect(paragraphs(MARK)).toHaveLength(1);
    stored = { ...waiting, shipped: false };
    await user.click(yes);

    expect(await screen.findByRole('alert')).toHaveTextContent(
      'The decision was not accepted. The script has changed since the request. It has to be asked for again.',
    );
    expect(await screen.findByText('Not a checked script:')).toBeInTheDocument();
    expect(screen.queryByText('Checked script:')).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^Yes/ })).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'No' })).toBeEnabled();
  });

  it('says that the requester withdrew the request and offers neither Yes nor No', async () => {
    stored = { ...waiting, state: 'Withdrawn' };
    open();

    expect(await screen.findByText('Withdrawn by the requester. The script did not run.')).toBeInTheDocument();
    expect(screen.getByText('withdrawn')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^(Yes|No)/ })).not.toBeInTheDocument();
  });

  it.each([true, false])('says nothing about checking once decided, with shipped %s', async (shipped) => {
    stored = { ...waiting, shipped, state: 'Succeeded' };
    open();

    expect(await screen.findByText('The script ran and succeeded.')).toBeInTheDocument();
    expect(line()).toBeInTheDocument();
    expect(screen.queryByText('Checked script:')).not.toBeInTheDocument();
    expect(screen.queryByText('Not a checked script:')).not.toBeInTheDocument();
  });
});

describe('ScriptRequestPage deciding', () => {
  it('sends Yes once, shows the run and follows it to its result and output', async () => {
    const user = open();
    await user.click(await screen.findByRole('button', { name: 'Yes, run it' }));

    expect(await screen.findByText('Released. The script is running.')).toBeInTheDocument();
    expect(decisions).toEqual([{ verb: 'approval', body: '', authorization: 'Bearer browser-token' }]);
    expect(screen.queryByRole('button', { name: 'Yes, run it' })).not.toBeInTheDocument();
    expect(screen.getByText('Decided by').nextElementSibling).toHaveTextContent(/Releaser|User id 1/);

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
    ['Withdrawn', 'Withdrawn by the requester. The script did not run.'],
  ] as const)('reloads a request which became %s meanwhile and says so', async (state, outcome) => {
    failWith(409, 'script_request_not_waiting', 'The script request no longer waits for a decision.');
    const user = open();
    const yes = await screen.findByRole('button', { name: 'Yes, run it' });
    stored = { ...waiting, state };
    await user.click(yes);

    expect(await screen.findByRole('alert')).toHaveTextContent(
      'This request was already decided, was withdrawn or has expired. Your decision changed nothing.',
    );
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

  it('leaves open whether the decision was taken when the request times out', async () => {
    let asked = false;
    server.use(http.post(url('/script-requests/7/:verb'), async () => {
      asked = true;
      await new Promise(() => {});
    }));
    open();
    const yes = await screen.findByRole('button', { name: 'Yes, run it' });
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'], shouldAdvanceTime: true });
    fireEvent.click(yes);
    await waitFor(() => expect(asked).toBe(true));

    await act(() => vi.advanceTimersByTimeAsync(30_000));

    expect(await screen.findByRole('alert')).toHaveTextContent(
      'No answer arrived. The decision may have been taken',
    );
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
    await screen.findByText('#8');
    await user.click(screen.getByRole('button', { name: 'to seven' }));
    await screen.findByText('#7');
    return user;
  }

  async function backToEight(user: ReturnType<typeof userEvent.setup>) {
    await user.click(screen.getByRole('button', { name: 'back to eight' }));
    expect(screen.getByText('#8')).toBeInTheDocument();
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
      parameters: { target: 'ma\u200Dster', commit: `${COMMIT.slice(1)}\u200B`, 'na\u200Bme': 'v' },
      link: 'https://example.test/a\u202Eb',
    };
    open();

    const field = (term: string) => screen.getByText(term).nextElementSibling;
    expect(await screen.findByText('Reason')).toBeInTheDocument();
    expect(field('Reason')?.textContent).toBe('[U+202E]desrever[U+202C] \u2764\uFE0F\tok\r\nnext');
    await waitFor(() => expect(field('Asked by')?.textContent).toBe('Ag[U+200B]ent (id 2) ([a[U+2066]b])'));
    expect(field('Reason for No')?.textContent).toBe('no[U+00AD]pe');
    expect(field('Parameter target')?.textContent).toBe('ma[U+200D]ster');
    expect(screen.getByRole('heading', { level: 1 }).textContent).toBe(
      `promote na[U+200B]me v up to commit ${COMMIT.slice(1)}[U+200B] into ma[U+200D]ster`,
    );
    expect(field('Comparison address')?.textContent).toBe('https://example.test/a[U+202E]b');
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
    expect(line()).toBeInTheDocument();
  });
});

describe('ScriptRequestPage of a known script and what its declaration says', () => {
  it.each([
    [45, '45 seconds'],
    [60, '1 minute'],
    [300, '5 minutes'],
    [900, '10 minutes'],
  ])('shows a time limit of %i seconds as %s, and that no GitHub token is used', async (seconds, shown) => {
    stored = { ...waiting, declaration: JSON.stringify({ timeLimitSeconds: seconds }) };
    open();

    expect(await screen.findByText('Time limit')).toBeInTheDocument();
    expect(screen.getByText('Time limit').nextElementSibling).toHaveTextContent(shown);
    expect(screen.getByText('GitHub token').nextElementSibling).toHaveTextContent('Not used');
  });
});

const change: ScriptRequestDetails = {
  ...waiting,
  script: 'mamgo',
  text: CHANGE_STEPS,
  declaration: CHANGE_DECLARATION,
  checksum: '0f3a',
  parameters: {},
  link: null,
  reason: 'Set the company of feed source 148; undo by clearing it.',
};

const SUMMARY = 'Changes in mamgo production (https://api.mamgo.io): 6 steps, one after the other. If one fails, the earlier ones stay.';
const precedes = (first: Node, second: Node) =>
  Boolean(first.compareDocumentPosition(second) & Node.DOCUMENT_POSITION_FOLLOWING);

async function openChange(overrides: Partial<ScriptRequestDetails> = {}) {
  stored = { ...change, ...overrides };
  const user = open();
  await screen.findByRole('heading', { name: '#7 mamgo' });
  return user;
}

const step = (number: number) => screen.getByRole('region', { name: `Step ${number}` });
const rows = (number: number) => [...step(number).querySelectorAll('div, p')].map((row) => row.textContent);
const codes = (number: number) => [...step(number).querySelectorAll('code')].map((code) => code.textContent);

describe('ScriptRequestPage of a free change', () => {
  it('shows every step before the reason', async () => {
    await openChange();
    const summary = screen.getByText(SUMMARY);
    const reason = screen.getByText(change.reason);
    const cards = screen.getAllByRole('region', { name: /^Step / });

    expect(cards).toHaveLength(6);
    expect(screen.queryByText('Checked script:')).not.toBeInTheDocument();
    expect(screen.queryByText('Not a checked script:')).not.toBeInTheDocument();
    expect(document.querySelector('details')).toBeNull();
    for (const card of cards) {
      expect(precedes(summary, card)).toBe(true);
      expect(precedes(card, reason)).toBe(true);
    }
    expect(precedes(reason, screen.getByRole('button', { name: 'Yes, send it' }))).toBe(true);
    expect(screen.queryByRole('region', { name: 'Script' })).not.toBeInTheDocument();
    expect(screen.queryByText('Time limit')).not.toBeInTheDocument();
    expect(decisions).toEqual([]);
  });

  it('says that the requester withdrew the calls and offers neither Yes nor No', async () => {
    await openChange({ state: 'Withdrawn' });

    expect(screen.getByRole('status')).toHaveTextContent('Withdrawn by the requester. Nothing was sent.');
    expect(screen.getAllByRole('region', { name: /^Step / })).toHaveLength(6);
    expect(screen.queryByRole('button', { name: /^(Yes|No)/ })).not.toBeInTheDocument();
  });

  it('shows all of the most steps a request may have, with the decision after them', async () => {
    const one = JSON.parse(CHANGE_STEPS)[1];
    await openChange({
      text: JSON.stringify(Array.from({ length: 50 }, (_, index) => ({ ...one, Path: `/v1/wallets/${index + 1}` }))),
    });
    const cards = screen.getAllByRole('region', { name: /^Step / });

    expect(cards).toHaveLength(50);
    expect(step(50)).toHaveTextContent('PATCH /v1/wallets/50');
    expect(screen.getByText(/: 50 steps, one after the other/)).toBeInTheDocument();
    expect(precedes(cards[49], screen.getByRole('button', { name: 'Yes, send it' }))).toBe(true);
  });

  it('names a single step as one, and the access by its name when it has no description', async () => {
    const declared = JSON.parse(CHANGE_DECLARATION);
    delete declared.Target.Description;
    await openChange({ text: JSON.stringify([JSON.parse(CHANGE_STEPS)[5]]), declaration: JSON.stringify(declared) });

    expect(screen.getByText(/^Changes in mamgo \(https:\/\/api.mamgo.io\): 1 step, one after/)).toBeInTheDocument();
  });

  it('shows the topic as title and method and path below it', async () => {
    await openChange();

    expect(within(step(5)).getByRole('heading', { name: '5. jobpool.evaluate' })).toBeInTheDocument();
    expect(within(step(5)).getByText('POST /v1/tickets')).toBeInTheDocument();
    expect(within(step(1)).getByRole('heading', { name: '1. PATCH /v1/feedsources/148' })).toBeInTheDocument();
  });

  it('shows that a value keeps working, and the fixed lines of the access', async () => {
    await openChange();

    expect(within(step(1)).getByText('Keeps working until changed again')).toBeInTheDocument();
    expect(within(step(2)).getByText('Switching autorefill on cannot be undone')).toBeInTheDocument();
    expect(within(step(2)).queryByText('Keeps working until changed again')).not.toBeInTheDocument();
  });

  it('shows the old value where the server says a condition states it', async () => {
    await openChange();

    expect(rows(1)).toContain('Old value: "companyId" is there and empty (null)read from /v1/feedsources/148');
    expect(rows(2)).toContain('Old value: "monthlybudget" is 100.0read from /v1/wallets/7');
    expect(within(step(1)).queryByText('Old value is not checked')).not.toBeInTheDocument();
  });

  it('says when the old value is not checked', async () => {
    await openChange();

    expect(within(step(5)).getByText('Old value is not checked')).toBeInTheDocument();
    expect(within(step(6)).getByText('Old value is not checked')).toBeInTheDocument();
    expect(within(step(6)).getByText('No body')).toBeInTheDocument();
  });

  it('shows other conditions with their path', async () => {
    await openChange();

    expect(rows(1)).toEqual(expect.arrayContaining([
      'Other condition: "name" is "Fraö\\nx"read from /v1/feedsources/149',
      'Other condition: "gone" is missingread from /v1/feedsources/149',
      'Other condition: the answer has 0 entriesread from /v1/feedsources/149',
    ]));
  });

  it('names the list whose entries a condition counts', async () => {
    const steps = JSON.parse(CHANGE_STEPS);
    steps[0].Conditions[3].Field = ['feeds', 'a\nb'];
    await openChange({ text: JSON.stringify(steps) });

    expect(rows(1)).toContain('Other condition: the list "feeds" › "a\\nb" has 0 entriesread from /v1/feedsources/149');
  });

  it('writes the body with one field per line and every number as it is sent', async () => {
    await openChange();

    expect(within(step(2)).getAllByRole('listitem').map((line) => line.textContent)).toEqual([
      '- "op": "replace""path": "/monthlybudget""value": 250.50',
      '"op": "replace"',
      '"path": "/monthlybudget"',
      '"value": 250.50',
    ]);
    expect(codes(5)).toEqual(expect.arrayContaining(['1e3', 'null', 'true', '[]', '{}', '"<>&\'+\\"\\\\"']));
    expect(codes(3)).toEqual(expect.arrayContaining(['5.0', '123456789012345678901234567890', '0.10']));
  });

  it('shows field, old value, new value and that the rest is sent back as read', async () => {
    await openChange();

    expect(rows(3)).toContain('Field: "jobStructure" › "salary"');
    expect(rows(3)).toContain('Old value: missing (the field is not there)');
    expect(within(step(3)).getByText('The rest of the record is sent back as read.')).toBeInTheDocument();
    expect(rows(4)).toContain('Old value: null');
    expect(rows(4)).toContain('New value: "x"');
  });

  it('draws text values differently from field names, numbers and booleans', async () => {
    await openChange();
    const body = within(step(5));

    expect(body.getByText('"jobpool.evaluate"').closest('code')).toHaveClass('bg-sky-100');
    expect(body.getByText('1e3').closest('code')).not.toHaveClass('bg-sky-100');
    expect(body.getByText('topic').closest('code')).toBeNull();
  });

  it('draws a line break in a value as text', async () => {
    await openChange();

    expect(codes(3)).toContain('"a\\nb"');
    expect(codes(3).join('')).not.toContain('\n');
  });

  it('marks a text value that is JSON, and no other', async () => {
    await openChange();
    const marks = screen.getAllByText('This text is itself JSON; names doubled inside it are not found.');

    expect(marks).toHaveLength(1);
    expect(marks[0].previousElementSibling?.textContent).toBe('"{\\"a\\":1}"');
  });

  it('shows the reason as the agent\'s words', async () => {
    await openChange();
    const frame = within(screen.getByRole('region', { name: 'The agent\'s words' }));

    expect(frame.getByRole('heading', { name: 'The agent\'s words, not checked by DiVoid' })).toBeInTheDocument();
    expect(frame.getByText(change.reason)).toBeInTheDocument();
    expect(frame.getByText('Asked by').nextElementSibling?.textContent).toBe('User id 2 ([agent])');
    expect(screen.getAllByText('Reason')).toHaveLength(1);
  });

  it('sends the checksum with the yes and words the run', async () => {
    const user = await openChange();
    await user.click(screen.getByRole('button', { name: 'Yes, send it' }));

    await waitFor(() => expect(decisions).toHaveLength(1));
    expect(decisions[0].verb).toBe('approval');
    expect(JSON.parse(decisions[0].body)).toEqual({ checksum: '0f3a' });
  });

  it.each([
    ['Running', 'Released. The calls are being sent.'],
    ['Succeeded', 'Every call was accepted. That does not prove its effect.'],
    ['Failed', 'The run failed. The output says how far it got.'],
    ['Refused', 'Refused. Nothing was sent.'],
    ['Expired', 'Expired without a decision. Nothing was sent.'],
  ] as const)('words a change which is %s', async (state, outcome) => {
    await openChange({ state, output: 'step 1: accepted with 200' });

    expect(screen.getByText(outcome)).toBeInTheDocument();
    expect(screen.getByRole('region', { name: 'Output' })).toHaveTextContent('step 1: accepted with 200');
    expect(screen.queryByRole('button', { name: 'Yes, send it' })).not.toBeInTheDocument();
  });
});

const altered = (alter: (steps: Record<string, unknown>[]) => void) => {
  const steps = JSON.parse(CHANGE_STEPS);
  alter(steps);
  return JSON.stringify(steps);
};
const patchedCondition = (extra: Record<string, unknown>) => altered((steps) => {
  steps[0].Conditions = [{ Path: '/a', Field: ['a'], Expect: 'missing', OldValue: false, ...extra }];
});
const patching = (body: string) => altered((steps) => {
  steps[0].Body = body;
  steps[0].Conditions = [{ Path: steps[0].Path, Field: ['amount'], Expect: 'value', Value: '100', OldValue: false }];
});
const declaredAs = (values: Record<string, unknown>) =>
  JSON.stringify({ ...JSON.parse(CHANGE_DECLARATION), ...values });

describe('ScriptRequestPage of a JSON Patch body', () => {
  const warnings = () =>
    within(step(1)).queryAllByText((_, node) => node?.tagName === 'P' && /not a replacement/.test(node.textContent ?? ''))
      .map((warning) => warning.textContent);
  const warning = (operation: string) =>
    `Operation ${operation}, not a replacement: the value in the body is not the new value.`;

  it.each(['add', 'remove'])('says that %s does not set the shown value', async (operation) => {
    await openChange({ text: patching(`[{"op":"${operation}","path":"/amount","value":10}]`) });

    expect(warnings()).toEqual([warning(`"${operation}" on "/amount"`)]);
    expect(within(step(1)).getByText('Old value is not checked')).toBeInTheDocument();
    expect(rows(1)).toContain('Other condition: "amount" is 100read from /v1/feedsources/148');
    expect(codes(1)).toContain(`"${operation}"`);
  });

  it('warns only for the entries which do not replace, whatever the case of the names', async () => {
    await openChange({
      text: patching('[{"op":"Replace","path":"/a","value":1},{"OP":"flag","Path":"/b","value":2},{"op":5},{"op":"remove"}]'),
    });

    expect(warnings()).toEqual([warning('"flag" on "/b"'), warning('5'), warning('"remove"')]);
  });

  it.each([
    ['a replacement', '[{"op":"replace","path":"/amount","value":10}]'],
    ['a record with an op of its own', '{"op":"add"}'],
  ])('does not warn for %s', async (_, body) => {
    await openChange({ text: patching(body) });

    expect(within(step(1)).getByText('Body:')).toBeInTheDocument();
    expect(warnings()).toEqual([]);
  });

  it('warns for an entry of a PATCH list which names no operation', async () => {
    await openChange({ text: patching('[{"path":"/amount","value":10},7]') });

    expect(warnings()).toEqual([
      'No operation on "/amount", not a replacement: the value in the body is not the new value.',
      'No operation, not a replacement: the value in the body is not the new value.',
    ]);
  });

  it('takes a list of another method for a patch only when an entry names an operation', async () => {
    const posted = (body: string) => altered((steps) => {
      steps[0].Method = 'POST';
      steps[0].Body = body;
    });
    await openChange({ text: posted('[{"path":"/amount"},7]') });

    expect(within(step(1)).getByText('Body:')).toBeInTheDocument();
    expect(warnings()).toEqual([]);

    cleanup();
    await openChange({ text: posted('[{"op":"add","path":"/a"},{"path":"/b"}]') });

    expect(warnings()).toEqual([
      warning('"add" on "/a"'),
      'No operation on "/b", not a replacement: the value in the body is not the new value.',
    ]);
  });

  it('names an operation which is no text', async () => {
    await openChange({ text: patching('[{"op":["add"]}]') });

    expect(warnings()).toEqual([warning('not a text')]);
  });
});

describe('ScriptRequestPage of a request it does not know', () => {
  it.each([
    ['unknown kind', { declaration: declaredAs({ Kind: 'postgres' }) }],
    ['no target', { declaration: declaredAs({ Target: null }) }],
    ['unknown form', { text: altered((steps) => { steps[0].Form = 'statement'; }) }],
    ['unknown part of a call', { text: altered((steps) => { steps[0].Headers = 'x'; }) }],
    ['unknown part of a condition', { text: patchedCondition({ Within: 'x' }) }],
    ['unknown part of a change', { text: altered((steps) => { steps[2].Headers = 'x'; }) }],
    ['a change with a part of a call', { text: altered((steps) => { steps[2].Body = '{}'; }) }],
    ['a call with a part of a change', { text: altered((steps) => { steps[0].New = '1'; }) }],
    ['a change of no field', { text: altered((steps) => { steps[2].Field = []; }) }],
    ['unknown expectation', { text: altered((steps) => { steps[0].Conditions = [{ Path: '/a', Field: [], Expect: 'above', OldValue: false }]; }) }],
    ['expected value left out', { text: altered((steps) => { steps[0].Conditions = [{ Path: '/a', Field: ['a'], Expect: 'value', OldValue: true }]; }) }],
    ['body which is no JSON', { text: altered((steps) => { steps[0].Body = '{'; }) }],
    ['no steps', { text: '[]' }],
    ['steps which are no JSON', { text: 'DELETE FROM x' }],
    ['declaration which is no JSON', { declaration: '{' }],
  ])('%s offers no yes', async (_, overrides) => {
    const user = await openChange(overrides);
    const no = screen.getByRole('button', { name: 'No' });

    expect(screen.queryByRole('button', { name: /^Yes/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('region', { name: /^Step / })).not.toBeInTheDocument();
    expect(screen.getByRole('region', { name: 'Request as stored' })).toBeInTheDocument();
    expect(screen.getByText(/so it offers no Yes/)).toBeInTheDocument();
    expect(no.parentElement).toHaveClass('justify-end');

    await user.click(no);
    await user.click(screen.getByRole('button', { name: 'Send No' }));
    await waitFor(() => expect(decisions.map(({ verb }) => verb)).toEqual(['refusal']));
  });
});

const UNCHECKED_REST = 'Only the old values named here are checked. Anything else this call writes is not checked.';

describe('ScriptRequestPage of a free change, what could be overlooked', () => {
  it('says that only the named old values are checked', async () => {
    await openChange({
      text: altered((steps) => {
        steps[0].Body = '[{"op":"replace","path":"/companyId","value":1},{"op":"replace","path":"/name","value":"n"}]';
      }),
    });

    expect(within(step(1)).getByText(UNCHECKED_REST)).toBeInTheDocument();
    expect(within(step(5)).getByText('Old value is not checked')).toBeInTheDocument();
    expect(within(step(5)).queryByText(UNCHECKED_REST)).not.toBeInTheDocument();
  });

  const nested = (levels: number, inner: string) => '{"a":'.repeat(levels) + inner + '}'.repeat(levels);

  it('writes what lies deeper than twelve indents on one wrapping line, as sent', async () => {
    const inner = '{"companyId":615,"big":1.50,"l":[true,"x"]}';
    await openChange({ text: altered((steps) => { steps[0].Body = nested(12, inner); }) });

    expect(within(step(1)).getAllByRole('list')).toHaveLength(12);
    expect(codes(1)).toContain(inner);
    expect(within(step(1)).getByText(inner).closest('code')).toHaveClass('wrap-anywhere');
    expect(within(step(1)).getByText('Nested too deep for one line each; written as sent.')).toBeInTheDocument();
    expect(within(step(1)).queryByText(/This text is itself JSON/)).not.toBeInTheDocument();
  });

  it('keeps every level on its own line up to twelve indents', async () => {
    await openChange({ text: altered((steps) => { steps[0].Body = nested(12, '615'); }) });

    expect(within(step(1)).getAllByRole('list')).toHaveLength(12);
    expect(within(step(1)).queryByText(/Nested too deep/)).not.toBeInTheDocument();
  });

  it('still marks JSON in a text which lies too deep', async () => {
    await openChange({ text: altered((steps) => { steps[0].Body = nested(12, '[["{}"]]'); }) });

    expect(within(step(1)).getByText(/This text is itself JSON/)).toBeInTheDocument();
  });

  it('heads the agent\'s words with a heading which stays on screen while they are read', async () => {
    await openChange();

    expect(screen.getByRole('heading', { name: 'The agent\'s words, not checked by DiVoid' })).toHaveClass('sticky', 'top-0');
    expect(screen.getByRole('region', { name: 'The agent\'s words' })).toHaveClass('bg-amber-50', 'dark:bg-amber-950');
  });

  it('quotes field names, so that a name can not pose as a value', async () => {
    await openChange({ text: altered((steps) => { steps[0].Body = '{"amount: 5, x ":1}'; }) });

    expect(within(step(1)).getByRole('listitem').textContent).toBe('"amount: 5, x ": 1');
  });

  it('keeps every blank of values, names and the reason, and lets them wrap', async () => {
    const blanks = ' '.repeat(120);
    await openChange({
      reason: `a${blanks}b`,
      text: altered((steps) => { steps[0].Body = `{"n${blanks}":"v${blanks}w"}`; }),
    });
    const [name, value] = [`n${blanks}`, `"v${blanks}w"`].map((text) =>
      within(step(1)).getByText(text, { normalizer: (drawn) => drawn }));

    expect(name.parentElement).toHaveClass('whitespace-break-spaces');
    expect(value.closest('code')).toHaveClass('whitespace-break-spaces', 'wrap-anywhere');
    expect(screen.getByRole('region', { name: 'The agent\'s words' })).toHaveClass('[&_dd]:whitespace-break-spaces');
    expect(screen.getByText(`a${blanks}b`, { normalizer: (drawn) => drawn })).toBeInTheDocument();
  });

  it('tells an empty record from an empty list', async () => {
    await openChange({ text: altered((steps) => { steps[0].Body = '{"o":{},"l":[]}'; }) });

    expect(within(step(1)).getAllByRole('listitem').map((line) => line.textContent)).toEqual(['"o": {}', '"l": []']);
  });

  it('does not mark a text which only looks like a number or null', async () => {
    await openChange({ text: altered((steps) => { steps[0].Body = '{"a":"7","b":"null","c":"true"}'; }) });

    expect(codes(1)).toEqual(expect.arrayContaining(['"7"', '"null"', '"true"']));
    expect(within(step(1)).queryByText(/This text is itself JSON/)).not.toBeInTheDocument();
  });
});

describe('ScriptRequestPage drawing order', () => {
  it('draws right-to-left letters in stored order', async () => {
    const hebrew = '\u05d0 ; \u05d1';
    await openChange({
      reason: hebrew,
      output: hebrew,
      text: altered((steps) => { steps[0].Body = JSON.stringify({ [hebrew]: hebrew }); }),
    });

    const drawn = screen.getAllByText((_, node) => node?.tagName === 'BDO' && (node.textContent ?? '').includes(hebrew));
    expect(drawn).toHaveLength(4);
    for (const element of drawn) expect(element).toHaveAttribute('dir', 'ltr');
  });
});
