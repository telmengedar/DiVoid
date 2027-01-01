import { afterAll, afterEach, beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { http, HttpResponse } from 'msw';
import { setupServer } from 'msw/node';
import { AppRoutes } from '@/app/routes';
import { API_BASE_URL } from '@/lib/constants';
import type { ScriptRequestDetails } from '@/types/divoid';
import { QUERY_DECLARATION, UPDATE_DECLARATION } from './scriptRequestFixtures';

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

const QUERY = "SELECT id, \"state\"\nFROM campaign\nWHERE name = E'line\\'s'\n  AND note = 'two\nlines\tand a tab'\nLIMIT 5";
const FIXED = "DiVoid runs exactly this query. The query is the agent's and is not checked.";

const waiting: ScriptRequestDetails = {
  id: 7,
  kind: 'postgres',
  path: '/script-requests/7',
  script: 'mamgo-reading',
  declaration: QUERY_DECLARATION,
  text: QUERY,
  checksum: 'abc123',
  parameters: {},
  shipped: false,
  reason: 'count the campaigns',
  requesterId: 2,
  subject: '[agent]',
  createdAt: '2026-12-30T14:00:00.0000000',
  expiresAt: '2026-12-31T14:00:00.0000000',
  state: 'Waiting',
};

let stored: ScriptRequestDetails;
let decisions: { verb: string; body: string }[];

const url = (path: string) => `${API_BASE_URL}${path}`;
const server = setupServer(
  http.get(url('/users/me'), () => HttpResponse.json({ id: 1, name: 'Releaser', permissions: ['read'] })),
  http.get(url('/script-requests/7'), () => HttpResponse.json(stored)),
  http.post(url('/script-requests/7/:verb'), async ({ params, request }) => {
    decisions.push({ verb: String(params.verb), body: await request.text() });
    stored = { ...waiting, state: 'Running', decidedBy: 1, decidedAt: '2026-12-30T14:05:00' };
    return HttpResponse.json(stored);
  }),
);

beforeAll(() => server.listen({ onUnhandledRequest: 'error' }));
beforeEach(() => {
  stored = waiting;
  decisions = [];
});
afterEach(() => {
  cleanup();
  server.resetHandlers();
});
afterAll(() => server.close());

async function open() {
  render(
    <QueryClientProvider client={new QueryClient()}>
      <MemoryRouter initialEntries={['/script-requests/7']}>
        <AppRoutes />
      </MemoryRouter>
    </QueryClientProvider>,
  );
  await screen.findByRole('heading', { level: 1 });
  return userEvent.setup();
}

const region = (name: string) => screen.getByRole('region', { name });
const code = () => region('Query').querySelector('pre') as HTMLPreElement;
const precedes = (first: Node, second: Node) =>
  Boolean(first.compareDocumentPosition(second) & Node.DOCUMENT_POSITION_FOLLOWING);
const sentence = (text: string) => screen.getByText((_, node) => node?.tagName === 'P' && node.textContent === text);
const cells = () => screen.getAllByRole('row').map((row) => [...row.children].map((cell) => cell.textContent));

describe('a reading query before a decision', () => {
  it('shows database and query before the reason, then the buttons', async () => {
    await open();

    const headline = screen.getByRole('heading', { level: 1 });
    expect(headline.textContent).toBe('Reads from mamgo production');
    const order = [
      headline,
      sentence('Database mamgo on db.example.test:5432'),
      region('Query'),
      sentence(FIXED),
      region("The agent's words"),
      screen.getByRole('button', { name: 'Yes, run it' }),
      screen.getByRole('button', { name: 'No' }),
    ];
    order.slice(1).forEach((node, index) => expect(precedes(order[index], node)).toBe(true));
    expect(within(region("The agent's words")).getByText('Reason').nextElementSibling?.textContent).toBe(
      'count the campaigns',
    );
    expect(screen.queryByRole('region', { name: 'Result' })).not.toBeInTheDocument();
    expect(screen.queryByText(/What is guaranteed/)).not.toBeInTheDocument();
  });

  it('never folds the query, however long, and keeps the user and the limits folded', async () => {
    const long = `SELECT ${'column_name, '.repeat(150)}id\n${'\n'.repeat(50)}FROM t`;
    stored = { ...waiting, text: long };
    await open();

    expect(code().textContent).toBe(long);
    expect(code().closest('details')).toBeNull();
    expect(code()).toHaveClass('whitespace-break-spaces', 'wrap-anywhere');
    expect(code().className).not.toMatch(/max-h|overflow|truncate|line-clamp/);
    const details = screen.getByText('Details', { selector: 'summary' }).closest('details');
    expect(details).not.toHaveAttribute('open');
    for (const [term, value] of [
      ['Database user', 'divoid_read'],
      ['Time limit', '1 minute'],
      ['Row limit', '200 rows'],
      ['Size limit', '32768 bytes'],
      ['Asked by', 'User id 2 ([agent])'],
    ]) {
      expect(screen.getByText(term).closest('details')).toBe(details);
      expect(screen.getByText(term).nextElementSibling?.textContent).toBe(value);
    }
  });

  it('does not call a query checked', async () => {
    await open();

    expect(sentence(FIXED)).toBeInTheDocument();
    expect(screen.queryByText('Checked script:')).not.toBeInTheDocument();
    expect(screen.queryByText('Not a checked script:')).not.toBeInTheDocument();
  });

  it('sets text values apart from query words and marks line breaks and tabs inside them only', async () => {
    await open();

    expect(code().textContent).toBe(QUERY);
    const values = [...code().querySelectorAll('[data-sql="value"]')];
    expect(values.map((value) => value.textContent)).toEqual(["E'line\\'s'", "'two\nlines\tand a tab'"]);
    values.forEach((value) => expect(value).toHaveClass('bg-sky-200', 'dark:bg-sky-700'));
    expect(region('Query').querySelector('p')?.textContent).toBe(
      'Shaded: a text value. Dotted underline: a quoted name. ↵ and ⇥ mark a line break and a tab inside them.',
    );
    expect(code().querySelector('[data-sql="name"]')?.textContent).toBe('"state"');
    expect(code().querySelector('[data-sql="name"]')).toHaveClass('underline', 'decoration-dotted');
    code().querySelectorAll('[data-sql="code"]').forEach((part) => expect(part).not.toHaveClass('bg-sky-200'));
    const marks = [...code().querySelectorAll('[data-mark]')];
    expect(marks.map((mark) => mark.className.match(/content-\['(.)'\]/)?.[1])).toEqual(['↵', '⇥']);
    marks.forEach((mark) => expect(values[1]).toContainElement(mark as HTMLElement));
  });

  it('names invisible and direction characters in the query, the reason and the database', async () => {
    stored = {
      ...waiting,
      text: "SELECT '\u202E' FROM t\u00A0",
      reason: 'a\u200Bb',
      declaration: QUERY_DECLARATION.replace('mamgo production', 'mamgo\u200F production')
        .replace('"Database":"mamgo"', '"Database":"mam\u200Bgo"')
        .replace('db.example.test', 'db.exam\u202Eple.test'),
    };
    await open();

    expect(code().textContent).toBe("SELECT '[U+202E]' FROM t[U+00A0]");
    expect(screen.getByText('Reason').nextElementSibling?.textContent).toBe('a[U+200B]b');
    expect(screen.getByRole('heading', { level: 1 }).textContent).toBe('Reads from mamgo[U+200F] production');
    expect(sentence('Database mam[U+200B]go on db.exam[U+202E]ple.test:5432')).toBeInTheDocument();
  });

  it('sends the checksum with the Yes and says that the query is running', async () => {
    const user = await open();
    await user.click(screen.getByRole('button', { name: 'Yes, run it' }));

    expect(await screen.findByText('Released. The query is running.')).toBeInTheDocument();
    expect(decisions.map(({ verb, body }) => [verb, JSON.parse(body)])).toEqual([['approval', { checksum: 'abc123' }]]);
    expect(screen.queryByRole('button', { name: /^Yes/ })).not.toBeInTheDocument();
  });

  it('says beside the Yes what it does and takes the time limit from the request', async () => {
    stored = { ...waiting, declaration: QUERY_DECLARATION.replace('"TimeLimitSeconds":60', '"TimeLimitSeconds":90') };
    await open();

    expect(screen.getByText(/Yes runs exactly this query once\./)).toBeInTheDocument();
    expect(screen.getByText('Time limit').nextElementSibling?.textContent).toBe('90 seconds');
  });

  it('says when a Yes was not taken', async () => {
    server.use(http.post(url('/script-requests/7/:verb'), () =>
      HttpResponse.json({ code: 'script_request_target_changed', text: 'The access changed.' }, { status: 409 })));
    const user = await open();
    await user.click(screen.getByRole('button', { name: 'Yes, run it' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('The decision was not accepted. The access changed.');
  });

  it('offers no Yes when the database has no host', async () => {
    stored = { ...waiting, declaration: QUERY_DECLARATION.replace('"Host":"db.example.test",', '') };
    await open();

    expect(screen.getByRole('region', { name: 'Request as stored' })).toHaveTextContent('FROM campaign');
    expect(screen.queryByRole('button', { name: /^Yes/ })).not.toBeInTheDocument();
  });

  it('calls the access by its name when it has no description', async () => {
    stored = { ...waiting, declaration: QUERY_DECLARATION.replace('"Description":"mamgo production",', '') };
    await open();

    expect(screen.getByRole('heading', { level: 1 }).textContent).toBe('Reads from mamgo-reading');
  });

  it('offers no Yes for a login which may change data when no change is stated', async () => {
    stored = { ...waiting, declaration: QUERY_DECLARATION.replace('"Rights":"read"', '"Rights":"change"') };
    await open();

    expect(screen.getByRole('region', { name: 'Request as stored' })).toHaveTextContent('FROM campaign');
    expect(screen.getByRole('button', { name: 'No' })).toBeEnabled();
    expect(screen.queryByRole('button', { name: /^Yes/ })).not.toBeInTheDocument();
    expect(screen.queryByText(/Reads from/)).not.toBeInTheDocument();
  });
});

describe('a reading query after a decision', () => {
  const succeeded = (output: string) => {
    stored = { ...waiting, state: 'Succeeded', output, decidedBy: 1, decidedAt: '2026-12-30T14:05:00' };
  };

  it('shows the result as a table with texts in quotes and everything else bare, and says when it was cut', async () => {
    succeeded('["id","note","open","empty"]\n[123456789012345678901,"a\\nb",true,null]\n[2,"null",false,"cut after 9 rows"]\ncut after 2 rows');
    await open();

    expect(screen.getByRole('status')).toHaveTextContent('The query ran and succeeded.');
    expect(cells()).toEqual([
      ['id', 'note', 'open', 'empty'],
      ['123456789012345678901', '"a\\nb"', 'true', 'null'],
      ['2', '"null"', 'false', '"cut after 9 rows"'],
    ]);
    expect(screen.getByText('"null"').closest('code')).toHaveClass('bg-sky-100');
    expect(screen.getByText('null', { selector: 'code' })).not.toHaveClass('bg-sky-100');
    expect(sentence('Not the whole result: cut after 2 rows.')).toBeInTheDocument();
    expect(screen.getByRole('group', { name: 'Result table' })).toHaveAttribute('tabindex', '0');
    expect(screen.getByRole('group', { name: 'Result table' })).toHaveClass('overflow-x-auto');
    expect(screen.getByText('Decided by').nextElementSibling).toHaveTextContent('User id 1');
    expect(screen.queryByRole('button', { name: /^(Yes|No)/ })).not.toBeInTheDocument();
  });

  it('names invisible characters a database returned', async () => {
    succeeded('["a\u200Bb"]\n["\u202Exyz"]');
    await open();

    expect(cells()).toEqual([['a[U+200B]b'], ['"[U+202E]xyz"']]);
    expect(screen.queryByText(/Not the whole result/)).not.toBeInTheDocument();
  });

  it('does not take a last row which holds the words of the cut for the cut', async () => {
    succeeded('["a"]\n["cut after 9 rows"]');
    await open();

    expect(cells()).toEqual([['a'], ['"cut after 9 rows"']]);
    expect(screen.queryByText(/Not the whole result/)).not.toBeInTheDocument();
  });

  it.each([
    ['rows', '[]\n[]\n[]', 'The result has no columns, so its rows hold no values.', 0],
    ['no rows', '[]', 'The result has no columns.', 1],
  ])('says that a result with %s has no columns', async (_, output, said, noRows) => {
    succeeded(output);
    await open();

    expect(sentence(said)).toBeInTheDocument();
    expect(screen.queryByRole('table')).not.toBeInTheDocument();
    expect(screen.queryAllByText('No rows.')).toHaveLength(noRows);
  });

  it('does not say that nothing was kept of a cut result whose header has no columns', async () => {
    succeeded('[]\ncut after 200 rows');
    await open();

    expect(sentence('Not the whole result: cut after 200 rows.')).toBeInTheDocument();
    expect(sentence('The result has no columns.')).toBeInTheDocument();
  });

  it('says when a whole result has no rows', async () => {
    succeeded('["id"]');
    await open();

    expect(cells()).toEqual([['id']]);
    expect(screen.getByText('No rows.')).toBeInTheDocument();
  });

  it('says that nothing could be kept when only the cut is left', async () => {
    succeeded('cut after 0 rows');
    await open();

    expect(sentence('Not the whole result: cut after 0 rows. Nothing of it could be kept.')).toBeInTheDocument();
    expect(screen.queryByRole('table')).not.toBeInTheDocument();
    expect(screen.queryByText('No rows.')).not.toBeInTheDocument();
  });

  it('keeps the header of a result cut before its first row without calling it empty', async () => {
    succeeded('["id"]\ncut after 0 rows');
    await open();

    expect(sentence('Not the whole result: cut after 0 rows.')).toBeInTheDocument();
    expect(cells()).toEqual([['id']]);
    expect(screen.queryByText('No rows.')).not.toBeInTheDocument();
  });

  it.each([
    ['is not JSON', 'something else'],
    ['has a line which is no list', '["a"]\n{"a":1}'],
    ['holds a list as a value', '["a"]\n[[1]]'],
  ])('shows an output which %s as it is', async (_, output) => {
    succeeded(output);
    await open();

    expect(region('Output').querySelector('pre')?.textContent).toBe(output);
    expect(screen.queryByRole('table')).not.toBeInTheDocument();
  });

  it('shows the error of a failed query in a frame which says it may repeat the query, on no lines of its own', async () => {
    const error = 'error 42501: permission denied for table applicant\nRights to read are given per column.';
    stored = { ...waiting, state: 'Failed', output: error };
    await open();

    expect(screen.getByRole('status')).toHaveTextContent('The query failed.');
    const box = region('Error');
    expect(box.querySelector('p')?.textContent).toBe(
      "The error as it was recorded. It can repeat words of the agent's query, so nothing in it says that the query was checked.",
    );
    expect(box.querySelector('pre')?.textContent).toBe(error.replace('\n', ''));
    expect(box.querySelector('pre [data-mark]')).toHaveClass("after:content-['_↵_']");
    expect(screen.queryByRole('table')).not.toBeInTheDocument();
  });

  it('names invisible characters in an error', async () => {
    stored = { ...waiting, state: 'Failed', output: 'error 22P02: "a\u202Eb"' };
    await open();

    expect(region('Error').querySelector('pre')?.textContent).toBe('error 22P02: "a[U+202E]b"');
  });

  it.each([
    ['Refused', 'Refused. The query did not run.'],
    ['Expired', 'Expired without a decision. The query did not run.'],
    ['Unknown', 'Nobody knows how far the run got. There is no result.'],
    ['Withdrawn', 'Withdrawn by the requester. The query did not run.'],
  ] as const)('says what became of a request which is %s', async (state, outcome) => {
    stored = { ...waiting, state };
    await open();

    expect(screen.getByRole('status')).toHaveTextContent(outcome);
    expect(code().textContent).toBe(QUERY);
    expect(screen.queryByRole('region', { name: /^(Result|Error|Output)$/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^(Yes|No)/ })).not.toBeInTheDocument();
  });
});

describe('a changing query', () => {
  const STATEMENT = "UPDATE public.item\nSET state = 'closed'\nWHERE id IN (4, 5)";
  const GUARANTEE = 'Rows and values may be worked out from other tables. What is guaranteed: this table and this number of rows.';
  const EFFECT = 'Changes exactly 85 rows in public.item, otherwise nothing changes.';

  const changing = (more: Partial<ScriptRequestDetails> = {}, declaration = UPDATE_DECLARATION) => {
    stored = { ...waiting, script: 'mamgo-changing', text: STATEMENT, declaration, ...more };
  };

  it('says what changes, shows the whole statement and what is guaranteed before the reason, and never that it reads', async () => {
    changing();
    await open();

    const headline = screen.getByRole('heading', { level: 1 });
    expect(headline.textContent).toBe('Changes data in mamgo production');
    const order = [
      headline,
      sentence('Database mamgo on db.example.test:5432'),
      sentence(EFFECT),
      region('Query'),
      sentence(FIXED),
      sentence(GUARANTEE),
      region("The agent's words"),
      screen.getByRole('button', { name: 'Yes, run it' }),
    ];
    order.slice(1).forEach((node, index) => expect(precedes(order[index], node)).toBe(true));
    expect(code().textContent).toBe(STATEMENT);
    expect(code().closest('details')).toBeNull();
    expect(code().querySelector('[data-sql="value"]')?.textContent).toBe("'closed'");
    expect(screen.queryByText(/Reads from/)).not.toBeInTheDocument();
    expect(screen.getByText('Database user').nextElementSibling?.textContent).toBe('divoid_change');
    expect(screen.queryByText('Row limit')).not.toBeInTheDocument();
    expect(screen.queryByText('Size limit')).not.toBeInTheDocument();
  });

  it.each([
    ['insert', 3, 'Adds exactly 3 rows in public.item, otherwise nothing changes.'],
    ['update', 1, 'Changes exactly 1 row in public.item, otherwise nothing changes.'],
    ['delete', 12000, 'Deletes exactly 12000 rows in public.item, otherwise nothing changes.'],
  ])('names what an %s does and what is guaranteed for it', async (kind, rows, effect) => {
    changing({}, UPDATE_DECLARATION.replace('"Kind":"update"', `"Kind":"${kind}"`).replace('"Rows":85', `"Rows":${rows}`));
    await open();

    expect(sentence(effect)).toBeInTheDocument();
    expect(sentence(GUARANTEE)).toBeInTheDocument();
  });

  it('names invisible characters in the table', async () => {
    changing({}, UPDATE_DECLARATION.replace('public.item', 'public.it\u200Bem'));
    await open();

    expect(sentence('Changes exactly 85 rows in public.it[U+200B]em, otherwise nothing changes.')).toBeInTheDocument();
  });

  it('sends the checksum with the Yes', async () => {
    changing();
    const user = await open();
    await user.click(screen.getByRole('button', { name: 'Yes, run it' }));

    await screen.findByText('Released. The query is running.');
    expect(decisions.map(({ verb, body }) => [verb, JSON.parse(body)])).toEqual([['approval', { checksum: 'abc123' }]]);
  });

  it.each([
    ['Succeeded', 'The query ran and succeeded.', '85 rows changed in public.item'],
    [
      'Failed',
      'The query failed.',
      'Nothing changed. Stated: 85 rows changed in public.item and nothing else.\nThe statement reported 2 and would have changed: 2 rows changed in public.item',
    ],
    [
      'Unknown',
      'Nobody knows how far the run got. Look at the target before asking again.',
      'The commit was sent and no answer came. The change may or may not have happened.',
    ],
  ] as const)('shows the output of a change which is %s as it is written', async (state, outcome, output) => {
    changing({ state, output });
    await open();

    expect(screen.getByRole('status')).toHaveTextContent(outcome);
    expect(region('Output').querySelector('pre')?.textContent).toBe(output);
    expect(sentence(EFFECT)).toBeInTheDocument();
    expect(screen.queryByRole('region', { name: /^(Result|Error)$/ })).not.toBeInTheDocument();
    expect(screen.queryByText(GUARANTEE)).not.toBeInTheDocument();
  });

  it('says to look at the target when nothing was recorded of an unknown run', async () => {
    changing({ state: 'Unknown' });
    await open();

    expect(screen.getByRole('status')).toHaveTextContent('Look at the target before asking again.');
    expect(screen.queryByRole('region', { name: 'Output' })).not.toBeInTheDocument();
  });

  it.each([
    ['is absent', UPDATE_DECLARATION.replace(/,"Change":\{[^}]*\}/, '')],
    ['is of another kind', UPDATE_DECLARATION.replace('"Kind":"update"', '"Kind":"truncate"')],
    ['names no table', UPDATE_DECLARATION.replace('"Table":"public.item",', '')],
    ['names no row count', UPDATE_DECLARATION.replace(',"Rows":85', '')],
    ['states no rows', UPDATE_DECLARATION.replace('"Rows":85', '"Rows":0')],
    ['states a number too large to be exact', UPDATE_DECLARATION.replace('"Rows":85', '"Rows":9007199254740993')],
    ['says more than this page knows', UPDATE_DECLARATION.replace('"Rows":85', '"Rows":85,"Cascade":true')],
    ['comes with a login which only reads', UPDATE_DECLARATION.replace('"Rights":"change"', '"Rights":"read"')],
  ])('offers no Yes when the stated change %s', async (_, declaration) => {
    expect(declaration).not.toBe(UPDATE_DECLARATION);
    changing({}, declaration);
    await open();

    expect(region('Request as stored')).toHaveTextContent('UPDATE public.item');
    expect(screen.getByRole('button', { name: 'No' })).toBeEnabled();
    expect(screen.queryByRole('button', { name: /^Yes/ })).not.toBeInTheDocument();
  });
});
