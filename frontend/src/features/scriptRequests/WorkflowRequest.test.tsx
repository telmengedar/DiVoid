import { afterAll, afterEach, beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { http, HttpResponse } from 'msw';
import { setupServer } from 'msw/node';
import { AppRoutes } from '@/app/routes';
import { API_BASE_URL } from '@/lib/constants';
import type { ScriptDifferenceLine, ScriptFileDifference, ScriptRequestDetails } from '@/types/divoid';
import { WORKFLOW_DECLARATION } from './scriptRequestFixtures';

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

const same = (text: string): ScriptDifferenceLine => ({ kind: 'Same', text, noNewline: false });
const added = (text: string): ScriptDifferenceLine => ({ kind: 'Added', text, noNewline: false });
const removed = (text: string): ScriptDifferenceLine => ({ kind: 'Removed', text, noNewline: false });
const unchanged = (prefix: string, count: number) => Array.from({ length: count }, (_, index) => same(`${prefix} ${index + 1}`));

const build: ScriptFileDifference = {
  path: '.github/workflows/build.yml',
  change: 'Changed',
  lines: [
    ...unchanged('head', 10),
    removed('      run: npm test'),
    added('      run: npm run test:ci'),
    ...unchanged('middle', 7),
    added('second change'),
    ...unchanged('tail', 500),
  ],
};

const waiting: ScriptRequestDetails = {
  id: 7,
  kind: 'script',
  path: '/script-requests/7',
  script: 'workflow',
  declaration: WORKFLOW_DECLARATION,
  text: '#!/usr/bin/env bash\n',
  parameters: { repository: 'owner/name', target: 'dev' },
  files: [build],
  checksum: 'a'.repeat(64),
  shipped: true,
  reason: 'run the quick tests in CI',
  requesterId: 2,
  createdAt: '2026-12-30T14:00:00.0000000',
  expiresAt: '2026-12-31T14:00:00.0000000',
  state: 'Waiting',
};

const NOT_CHECKED = "The workflow content is the agent's and is not checked.";
const WARNING =
  'GitHub may start this workflow right after the Yes. A Yes allows this content on every branch of the repository.';
const UNREADABLE = 'The changed files are missing or cannot be read.';
const NORMAL_FILE = 'Every file is written as a normal file: an executable bit it had is lost.';
const MISMATCH = 'Your Yes did not match the stored request, so nothing ran. Read the request again before deciding.';

let stored: ScriptRequestDetails;
let approvals: string[];

const url = (path: string) => `${API_BASE_URL}${path}`;
const server = setupServer(
  http.get(url('/users/me'), () => HttpResponse.json({ id: 1, name: 'Releaser', permissions: ['read'] })),
  http.get(url('/script-requests/7'), () => HttpResponse.json(stored)),
  http.post(url('/script-requests/7/approval'), async ({ request }) => {
    approvals.push(await request.text());
    stored = { ...stored, state: 'Succeeded' };
    return HttpResponse.json(stored);
  }),
);

beforeAll(() => server.listen({ onUnhandledRequest: 'error' }));
beforeEach(() => {
  stored = waiting;
  approvals = [];
});
afterEach(() => {
  cleanup();
  server.resetHandlers();
});
afterAll(() => server.close());

async function open(request: ScriptRequestDetails = waiting) {
  stored = request;
  render(
    <QueryClientProvider client={new QueryClient()}>
      <MemoryRouter initialEntries={['/script-requests/7']}>
        <AppRoutes />
      </MemoryRouter>
    </QueryClientProvider>,
  );
  await screen.findByText('#7');
  return userEvent.setup();
}

const headline = () => screen.getByRole('heading', { level: 1 }).textContent;
const file = (path = build.path) => within(screen.getByRole('region', { name: `File ${path}` }));
const rows = (path?: string) => file(path).getAllByRole('listitem').map((row) => row.textContent);
const yes = () => screen.queryByRole('button', { name: 'Yes, run it' });
const precedes = (first: Node, second: Node) =>
  Boolean(first.compareDocumentPosition(second) & Node.DOCUMENT_POSITION_FOLLOWING);

describe('a waiting workflow change', () => {
  it('shows repository and target first', async () => {
    await open();

    expect(headline()).toBe('Changes what GitHub runs in owner/name, directly on dev.');
    const order = [
      screen.getByRole('heading', { level: 1 }),
      screen.getByText('Checked script:'),
      screen.getByText(NOT_CHECKED),
      screen.getByRole('region', { name: `File ${build.path}` }),
      screen.getByText(WARNING),
      screen.getByText(NORMAL_FILE),
      screen.getByText(waiting.reason),
      screen.getByRole('button', { name: 'Yes, run it' }),
      screen.getByRole('button', { name: 'No' }),
    ];
    order.slice(1).forEach((node, index) => expect(precedes(order[index], node)).toBe(true));
  });

  it('says that a branch is not live yet', async () => {
    await open({ ...waiting, parameters: { repository: 'owner/name', target: 'workflow/faster-ci' } });

    expect(headline()).toBe(
      'Changes what GitHub runs in owner/name, on branch workflow/faster-ci; it goes live only with a merge.',
    );
    expect(headline()).not.toContain('directly');
  });

  it('shows every changed line with its sign and a colour, and only the surroundings of the rest', async () => {
    await open();

    expect(rows()).toEqual([
      'Show 7 unchanged lines',
      ' head 8',
      ' head 9',
      ' head 10',
      '−Removed:       run: npm test',
      '+Added:       run: npm run test:ci',
      ...[1, 2, 3, 4, 5, 6, 7].map((n) => ` middle ${n}`),
      '+Added: second change',
      ' tail 1',
      ' tail 2',
      ' tail 3',
      'Show 200 of 497 unchanged lines',
    ]);
    const row = (text: string) => file().getByText(text, { normalizer: (value) => value }).closest('li');
    expect(row('      run: npm test')).toHaveClass('bg-red-100');
    expect(row('      run: npm run test:ci')).toHaveClass('bg-emerald-100');
    expect(file().getByText('Changed file')).toBeInTheDocument();
  });

  it('builds folded lines only when asked, a step at a time, down to the last one', async () => {
    const user = await open();
    expect(file().queryByText('tail 500')).not.toBeInTheDocument();
    expect(rows()).toHaveLength(18);

    await user.click(file().getByRole('button', { name: 'Show 200 of 497 unchanged lines' }));

    expect(file().getByText('tail 203')).toBeInTheDocument();
    expect(file().queryByText('tail 204')).not.toBeInTheDocument();

    await user.click(file().getByRole('button', { name: 'Show 200 of 297 unchanged lines' }));
    await user.click(file().getByRole('button', { name: 'Show 97 unchanged lines' }));

    expect(file().getByText('tail 500')).toBeInTheDocument();
    expect(file().queryByRole('button', { name: /tail|200|97/ })).not.toBeInTheDocument();
  });

  it('does not fold a single unchanged line', async () => {
    const lines = [same('first'), ...unchanged('near', 3), added('x'), ...unchanged('after', 3), same('last')];
    await open({ ...waiting, files: [{ ...build, lines }] });

    expect(rows()).toHaveLength(9);
    expect(file().getByText('first')).toBeInTheDocument();
    expect(file().getByText('last')).toBeInTheDocument();
    expect(file().queryByRole('button')).not.toBeInTheDocument();
  });

  it('shows every added line of a long new file, and names a deleted one', async () => {
    const path = '.github/workflows/new.yml';
    const lines = Array.from({ length: 450 }, (_, index) => added(`step ${index + 1}`));
    const gone: ScriptFileDifference = { path: '.github/workflows/old.yml', change: 'Deleted', lines: [removed('on: push')] };
    await open({ ...waiting, files: [{ path, change: 'Added', lines }, gone] });

    expect(rows(path)).toHaveLength(450);
    expect(file(path).getByText('New file')).toBeInTheDocument();
    expect(file(gone.path).getByText('Deleted file')).toBeInTheDocument();
    expect(rows(gone.path)).toEqual(['−Removed: on: push']);
  });

  it('names invisible characters, keeps blanks and says when a final line feed is missing', async () => {
    const lines = [removed('  a  '), { ...added('  a\u200B  \r'), noNewline: true }];
    await open({ ...waiting, files: [{ ...build, lines }] });

    expect(rows()).toEqual([
      '−Removed:   a[U+0020][U+0020]',
      '+Added:   a[U+200B][U+0020][U+0020][U+000D]No newline at end of file',
    ]);
  });

  it('tells apart lines which differ only in a tab or in blanks at the end', async () => {
    const lines = [removed('run:  make'), added('run:\t make'), removed('end'), added('end ')];
    await open({ ...waiting, files: [{ ...build, lines }] });

    expect(rows()).toEqual([
      '−Removed: run:  make',
      '+Added: run:[U+0009] make',
      '−Removed: end',
      '+Added: end[U+0020]',
    ]);
  });

  it('does not call the workflow content checked', async () => {
    await open();

    expect(screen.getByText(NOT_CHECKED)).toBeInTheDocument();
    expect(screen.getByText('Checked script:').parentElement?.textContent).toBe(
      'Checked script: the text that would run is the one shipped with the running DiVoid.',
    );
  });

  it('sends the checksum with the Yes and keeps showing what was released', async () => {
    const user = await open();

    await user.click(screen.getByRole('button', { name: 'Yes, run it' }));

    expect(await screen.findByText('The script ran and succeeded.')).toBeInTheDocument();
    expect(approvals).toEqual([JSON.stringify({ checksum: waiting.checksum })]);
    expect(file().getByText('second change')).toBeInTheDocument();
    expect(screen.queryByText(WARNING)).not.toBeInTheDocument();
    expect(screen.queryByText(NOT_CHECKED)).not.toBeInTheDocument();
  });

  const refuseOnce = (reload: () => void) =>
    server.use(
      http.post(
        url('/script-requests/7/approval'),
        async ({ request }) => {
          approvals.push(await request.text());
          reload();
          return HttpResponse.json({ code: 'script_request_checksum', text: 'no match' }, { status: 409 });
        },
        { once: true },
      ),
    );

  it('loads the request again after a Yes which did not match, and offers Yes for what is shown then', async () => {
    const user = await open();
    const checksum = 'b'.repeat(64);
    refuseOnce(() => {
      stored = { ...waiting, checksum, files: [{ ...build, lines: [added('other content')] }] };
    });

    await user.click(screen.getByRole('button', { name: 'Yes, run it' }));

    expect(await screen.findByText(MISMATCH)).toBeInTheDocument();
    expect(file().getByText('other content')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Yes, run it' }));
    expect(await screen.findByText('The script ran and succeeded.')).toBeInTheDocument();
    expect(approvals).toEqual([JSON.stringify({ checksum: waiting.checksum }), JSON.stringify({ checksum })]);
  });

  it('offers no Yes after a mismatch while the request cannot be loaded again', async () => {
    const user = await open();
    refuseOnce(() => {
      server.use(http.get(url('/script-requests/7'), () => HttpResponse.json({ text: 'down' }, { status: 500 })));
    });

    await user.click(screen.getByRole('button', { name: 'Yes, run it' }));

    expect(await screen.findByText(MISMATCH)).toBeInTheDocument();
    expect(screen.getByText(/No Yes is offered until the request has been loaded again/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'No' })).toBeEnabled();
    expect(yes()).not.toBeInTheDocument();
  });

  it('keeps offering Yes after it failed for another reason, even while the request cannot be loaded again', async () => {
    const user = await open();
    server.use(
      http.post(url('/script-requests/7/approval'), () => {
        server.use(http.get(url('/script-requests/7'), () => HttpResponse.json({ text: 'down' }, { status: 500 })));
        return HttpResponse.json({ code: 'script_runner_busy', text: 'busy' }, { status: 503 });
      }),
    );

    await user.click(screen.getByRole('button', { name: 'Yes, run it' }));

    expect(await screen.findByText(/The request could not be reloaded/)).toBeInTheDocument();
    expect(screen.getByText(/^Busy: no script can be started now/)).toBeInTheDocument();
    expect(yes()).toBeEnabled();
  });

  it.each([
    ['no files', undefined],
    ['an empty list', []],
    ['a file without lines', [{ ...build, lines: [] }]],
    ['a change it does not know', [{ ...build, change: 'Renamed' }]],
    ['a line of a kind it does not know', [{ ...build, lines: [{ kind: 'Moved', text: 'x' }] }]],
    ['a line without text', [{ ...build, lines: [{ kind: 'Added' }] }]],
  ])('offers only No for %s', async (_, files) => {
    await open({ ...waiting, files: files as ScriptFileDifference[] | undefined });

    expect(screen.getByRole('alert')).toHaveTextContent(UNREADABLE);
    expect(screen.getByRole('button', { name: 'No' })).toBeEnabled();
    expect(screen.getByText(/No Yes is offered while the changed files cannot be shown/)).toBeInTheDocument();
    expect(yes()).not.toBeInTheDocument();
  });

  it('offers no Yes for a script which is not checked, whatever its files', async () => {
    await open({ ...waiting, shipped: false });

    await waitFor(() => expect(screen.getByText(/No Yes is offered for a script which is not checked/)).toBeInTheDocument());
    expect(yes()).not.toBeInTheDocument();
  });
});
