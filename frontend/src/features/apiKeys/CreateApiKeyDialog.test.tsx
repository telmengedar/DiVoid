import { afterAll, afterEach, beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { onlineManager, QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { http, HttpResponse } from 'msw';
import { setupServer } from 'msw/node';
import { toast } from 'sonner';
import type { ApiKeyDetails, ApiKeyParameters, UserDetails } from '@/types/divoid';
import { ApiKeysPage } from './ApiKeysPage';

vi.mock('@/features/auth/AppSession', () => ({
  useAuth: () => ({ mode: 'oidc', isAuthenticated: true, user: { access_token: 'token' } }),
}));
vi.mock('@/lib/constants', async (original) => ({
  ...await original<typeof import('@/lib/constants')>(),
  API_BASE_URL: 'http://localhost/api',
}));
vi.mock('sonner', () => ({ toast: { error: vi.fn(), success: vi.fn(), info: vi.fn() } }));

const base = 'http://localhost/api';
const secret = 'NEWID.very-secret-part';
const toni: UserDetails = {
  id: 1, name: 'Toni', email: null, enabled: true,
  createdAt: '2026-01-01T00:00:00', permissions: ['admin'], homeNodeId: null,
};
const namesake: UserDetails = { ...toni, id: 2, permissions: [] };
const retired: UserDetails = { ...toni, id: 3, name: 'Retired', enabled: false };

let stored: ApiKeyDetails[] = [];
let bodies: ApiKeyParameters[] = [];
let listings = 0;
let answerEnd: (asked: string | undefined) => string | undefined;

const answer = (body: ApiKeyParameters) => {
  const key: ApiKeyDetails = {
    id: 20, userId: body.userId, keyId: 'NEWID', permissions: body.permissions, enabled: true,
    createdAt: '2026-06-15T12:00:00Z', expiresAt: answerEnd(body.expiresAt),
  };
  stored = [key];
  return HttpResponse.json({ ...key, plaintextKey: secret });
};

const server = setupServer(
  http.get(`${base}/users/me`, () => HttpResponse.json(toni)),
  http.get(`${base}/users`, () => HttpResponse.json({ result: [toni, namesake, retired], total: 3 })),
  http.get(`${base}/apikeys`, () => {
    listings += 1;
    return HttpResponse.json({ result: stored, total: stored.length });
  }),
  http.post<never, ApiKeyParameters>(`${base}/apikeys`, async ({ request }) => {
    const body = await request.json();
    bodies.push(body);
    return answer(body);
  }),
);

beforeAll(() => server.listen({ onUnhandledRequest: 'error' }));
beforeEach(() => {
  stored = [];
  bodies = [];
  listings = 0;
  answerEnd = (asked) => asked;
});
afterEach(() => {
  cleanup();
  vi.useRealTimers();
  onlineManager.setOnline(true);
  server.resetHandlers();
  vi.clearAllMocks();
  vi.restoreAllMocks();
});
afterAll(() => server.close());

async function open() {
  const user = userEvent.setup();
  const queries = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const view = render(
    <QueryClientProvider client={queries}>
      <ApiKeysPage />
    </QueryClientProvider>,
  );
  const trigger = await screen.findByRole('button', { name: 'Create key' });
  await user.click(trigger);
  return { user, queries, trigger, leave: view.unmount };
}

type Opened = Awaited<ReturnType<typeof open>>;

const picker = () => screen.getByRole('combobox', { name: 'User' });
const submitButton = () => within(screen.getByRole('dialog')).getByRole('button', { name: /^Create .*key/ });
const right = (name: string) => screen.getByRole('checkbox', { name });
const keyField = () => screen.findByRole('textbox', { name: 'New API key' });

async function fill({ user }: Opened, userId = '1', rights = ['admin']) {
  await user.selectOptions(picker(), userId);
  for (const name of rights) await user.click(right(name));
}

async function create(opened: Opened) {
  await fill(opened);
  await opened.user.click(submitButton());
  return keyField();
}

const mutations = (opened: Opened) => opened.queries.getMutationCache().getAll();

const cached = (opened: Opened) => JSON.stringify([
  opened.queries.getQueryCache().getAll().map((query) => query.state),
  mutations(opened).map((mutation) => mutation.state),
]);

function gate() {
  let release = () => {};
  const opened = new Promise<void>((resolve) => { release = resolve; });
  return { opened, release: () => release() };
}

describe('creating an API key', () => {
  it('offers enabled users by name and id and the six rights, with nothing preselected', async () => {
    await open();

    expect(within(picker()).getAllByRole('option').map((option) => option.textContent))
      .toEqual(['Choose a user', 'Toni (id 1)', 'Toni (id 2)']);
    expect(picker()).toHaveValue('');
    const boxes = screen.getAllByRole('checkbox');
    expect(boxes.map((box) => box.closest('label')?.textContent))
      .toEqual(['admin', 'read', 'write', 'enroll', 'alert', 'message']);
    boxes.forEach((box) => expect(box).not.toBeChecked());
    expect(screen.getByRole('radio', { name: 'In one hour' })).toBeChecked();
    expect(screen.getByRole('dialog', { name: 'Create API key' }))
      .toHaveAccessibleDescription('The key is shown once, right after it has been created.');
  });

  it('names user and rights on the button before anything is sent', async () => {
    const opened = await open();
    await fill(opened, '2', ['write', 'read']);

    expect(submitButton()).toHaveAccessibleName('Create read, write key for Toni (id 2)');

    await opened.user.click(right('write'));
    await opened.user.selectOptions(picker(), '1');

    expect(submitButton()).toHaveAccessibleName('Create read key for Toni (id 1)');
    expect(bodies).toEqual([]);
  });

  it('cannot be submitted without a chosen user', async () => {
    const opened = await open();
    await opened.user.click(right('read'));

    expect(submitButton()).toBeDisabled();
    expect(submitButton()).toHaveAccessibleName('Create key');
    await opened.user.click(submitButton());
    expect(bodies).toEqual([]);

    await opened.user.selectOptions(picker(), '1');
    expect(submitButton()).toBeEnabled();
  });

  it('cannot be submitted without a right', async () => {
    const opened = await open();
    await opened.user.selectOptions(picker(), '1');

    expect(submitButton()).toBeDisabled();
    await opened.user.click(right('read'));
    expect(submitButton()).toBeEnabled();
  });

  it('creates a key with the message right alone', async () => {
    const opened = await open();
    await fill(opened, '1', ['message']);
    expect(submitButton()).toHaveAccessibleName('Create message key for Toni (id 1)');
    await opened.user.click(submitButton());

    expect(await keyField()).toHaveValue(secret);
    expect(bodies).toEqual([expect.objectContaining({ permissions: ['message'] })]);
  });

  it.each([
    [['message', 'read'], 'message'],
    [['write', 'message'], 'message'],
    [['admin', 'alert'], 'alert'],
    [['message', 'alert'], 'alert'],
  ])('refuses %j and says why until only one is left', async (rights, standalone) => {
    const opened = await open();
    await fill(opened, '1', rights);

    expect(screen.getByRole('alert')).toHaveTextContent(
      `The ${standalone} permission stands alone, it cannot be combined with another one.`,
    );
    expect(screen.getByRole('group', { name: 'Rights' }))
      .toHaveAccessibleDescription(screen.getByRole('alert').textContent);
    expect(submitButton()).toBeDisabled();
    expect(submitButton()).toHaveAccessibleName('Create key');
    await opened.user.click(submitButton());
    fireEvent.submit(submitButton());
    expect(mutations(opened)).toEqual([]);

    await opened.user.click(right(rights[0]));

    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
    expect(screen.getByRole('group', { name: 'Rights' })).not.toHaveAttribute('aria-describedby');
    expect(submitButton()).toBeEnabled();
  });

  it.each([
    [undefined, '2026-06-15T13:00:00.000Z'],
    ['In one day', '2026-06-16T12:00:00.000Z'],
    ['In 30 days', '2026-07-15T12:00:00.000Z'],
    ['Never', undefined],
  ])('sends the end chosen as %s, one hour unless changed', async (choice, expiresAt) => {
    vi.useFakeTimers({ toFake: ['Date'] });
    vi.setSystemTime(new Date('2026-06-15T12:00:00Z'));
    const opened = await open();
    if (choice) await opened.user.click(screen.getByRole('radio', { name: choice }));
    await create(opened);

    expect(bodies).toEqual([{ userId: 1, permissions: ['admin'], ...(expiresAt && { expiresAt }) }]);
  });

  it('shows the key once with user, rights and the end from the answer', async () => {
    answerEnd = () => '2999-03-04T05:06:07Z';
    const opened = await open();
    const field = await create(opened);

    expect(field).toHaveValue(secret);
    const dialog = screen.getByRole('dialog', { name: 'API key created' });
    expect(dialog).toHaveTextContent('UserToni (id 1)');
    expect(dialog).toHaveTextContent('Rightsadmin');
    expect(dialog).toHaveTextContent(`Ends${new Date('2999-03-04T05:06:07Z').toLocaleString()}`);
    expect(within(dialog).queryByRole('alert')).not.toBeInTheDocument();
    expect(await screen.findByRole('table', { hidden: true })).toHaveTextContent('NEWID');
  });

  it('warns when an asked end is missing from the answer', async () => {
    answerEnd = () => undefined;
    await create(await open());

    expect(screen.getByRole('dialog')).toHaveTextContent('Endsnever');
    expect(screen.getByRole('alert')).toHaveTextContent(/the service set none\. This key never ends/);
  });

  it('does not warn when no end was asked for', async () => {
    const opened = await open();
    await opened.user.click(screen.getByRole('radio', { name: 'Never' }));
    await create(opened);

    expect(screen.getByRole('dialog')).toHaveTextContent('Endsnever');
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });

  it('puts the focus on the selected key, where Enter copies nothing', async () => {
    const opened = await open();
    const field = await create(opened);

    expect(field).toHaveFocus();
    expect(field).toHaveProperty('selectionStart', 0);
    expect(field).toHaveProperty('selectionEnd', secret.length);

    await opened.user.keyboard('{Enter}{Enter}');

    expect(await navigator.clipboard.readText()).not.toBe(secret);
    expect(toast.success).not.toHaveBeenCalled();
  });

  it('copies the key without repeating it in the message', async () => {
    const opened = await open();
    await create(opened);
    await opened.user.click(screen.getByRole('button', { name: 'Copy' }));

    expect(await navigator.clipboard.readText()).toBe(secret);
    expect(toast.success).toHaveBeenCalledWith('Key copied.');
  });

  it('says so when the key cannot be copied', async () => {
    const opened = await open();
    await create(opened);
    vi.spyOn(navigator.clipboard, 'writeText').mockRejectedValue(new Error('denied'));
    await opened.user.click(screen.getByRole('button', { name: 'Copy' }));

    await waitFor(() => expect(toast.error)
      .toHaveBeenCalledWith('The key could not be copied. Select it and copy it by hand.'));
    expect(toast.success).not.toHaveBeenCalled();
  });

  it('keeps no copy of the key after closing', async () => {
    const logs = (['log', 'info', 'warn', 'error', 'debug'] as const)
      .map((level) => vi.spyOn(console, level));
    const opened = await open();
    await create(opened);
    expect(mutations(opened)).toHaveLength(1);
    expect(cached(opened)).toContain('NEWID');
    expect(cached(opened)).not.toContain('very-secret-part');

    await opened.user.click(screen.getByRole('button', { name: 'Done' }));

    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(screen.queryByDisplayValue(secret)).not.toBeInTheDocument();
    await waitFor(() => expect(mutations(opened)).toEqual([]));
    expect(cached(opened)).not.toContain('very-secret-part');
    const elsewhere = JSON.stringify([
      { ...localStorage }, { ...sessionStorage }, window.location.href, document.body.innerHTML,
      vi.mocked(toast.success).mock.calls, vi.mocked(toast.error).mock.calls,
      logs.map((log) => log.mock.calls),
    ]);
    expect(elsewhere).not.toContain('very-secret-part');
    await waitFor(() => expect(opened.trigger).toHaveFocus());

    await opened.user.click(opened.trigger);
    expect(picker()).toHaveValue('');
    expect(screen.queryByDisplayValue(secret)).not.toBeInTheDocument();
  });

  it('leaves no mutation behind when the page is left while the key is shown', async () => {
    const opened = await open();
    await create(opened);
    expect(mutations(opened)).toHaveLength(1);

    opened.leave();

    await waitFor(() => expect(mutations(opened)).toEqual([]));
  });

  it('keeps the shown key through Escape and outside clicks', async () => {
    const opened = await open();
    await create(opened);

    await opened.user.keyboard('{Escape}');
    const overlay = document.querySelector<HTMLElement>('.fixed.inset-0');
    if (!overlay) throw new Error('The dialog has no overlay.');
    await opened.user.click(overlay);
    expect(await keyField()).toHaveValue(secret);

    await opened.user.click(screen.getByRole('button', { name: 'Close dialog' }));
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  });

  it('can be left with Escape before anything is sent', async () => {
    const opened = await open();
    await opened.user.keyboard('{Escape}');

    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    await waitFor(() => expect(opened.trigger).toHaveFocus());
    expect(bodies).toEqual([]);
  });

  function holdAnswer() {
    const pending = gate();
    server.use(http.post<never, ApiKeyParameters>(`${base}/apikeys`, async ({ request }) => {
      const body = await request.json();
      bodies.push(body);
      await pending.opened;
      return answer(body);
    }));
    return pending;
  }

  it('leaves no mutation behind when the page is left before the answer arrives', async () => {
    const pending = holdAnswer();
    const opened = await open();
    await fill(opened);
    await opened.user.click(submitButton());
    await waitFor(() => expect(bodies).toHaveLength(1));

    opened.leave();
    pending.release();

    await waitFor(() => expect(mutations(opened)).toEqual([]));
    expect(cached(opened)).not.toContain('very-secret-part');
  });

  it('sends at once when the browser reports offline, never later', async () => {
    const opened = await open();
    await fill(opened);
    onlineManager.setOnline(false);
    await opened.user.click(submitButton());

    expect(await keyField()).toHaveValue(secret);
    expect(bodies).toHaveLength(1);
  });

  it('creates one key for two clicks that arrive before the next render', async () => {
    const opened = await open();
    await fill(opened);
    const button = submitButton();

    fireEvent.click(button);
    fireEvent.click(button);

    expect(await keyField()).toHaveValue(secret);
    expect(bodies).toHaveLength(1);
  });

  it('cannot be left or sent again while the key is being created', async () => {
    const pending = holdAnswer();
    const opened = await open();
    await fill(opened);
    await opened.user.click(submitButton());

    expect(await screen.findByRole('status')).toHaveTextContent('Creating…');
    expect(submitButton()).toBeDisabled();
    expect(screen.getByRole('button', { name: 'Cancel' })).toBeDisabled();
    expect(screen.getByRole('button', { name: 'Close dialog' })).toBeDisabled();
    await opened.user.keyboard('{Escape}');
    expect(screen.getByRole('dialog')).toBeInTheDocument();

    pending.release();
    expect(await keyField()).toHaveValue(secret);
    expect(bodies).toHaveLength(1);
  });

  it('warns that the key may exist when the request times out', async () => {
    const pending = holdAnswer();
    const opened = await open();
    await fill(opened);
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'], shouldAdvanceTime: true });
    fireEvent.click(submitButton());
    await waitFor(() => expect(bodies).toHaveLength(1));

    await act(() => vi.advanceTimersByTimeAsync(30_000));

    await waitFor(() => expect(toast.error).toHaveBeenCalledWith(
      'No answer arrived. The key may have been created; check the list before trying again.',
    ));
    pending.release();
  });

  it.each([
    [
      'badparameter: expiresAt must lie in the future.',
      () => HttpResponse.json(
        { code: 'badparameter', text: 'expiresAt must lie in the future.' },
        { status: 400 },
      ),
    ],
    [
      'No answer arrived. The key may have been created; check the list before trying again.',
      () => HttpResponse.error(),
    ],
  ])('keeps the form, reloads the list and reports "%s"', async (message, respond) => {
    server.use(http.post(`${base}/apikeys`, respond, { once: true }));
    const opened = await open();
    await fill(opened, '1', ['read', 'write']);
    const before = listings;
    await opened.user.click(submitButton());

    await waitFor(() => expect(toast.error).toHaveBeenCalledWith(message));
    expect(submitButton()).toBeEnabled();
    expect(picker()).toHaveValue('1');
    expect(screen.queryByRole('textbox', { name: 'New API key' })).not.toBeInTheDocument();
    await waitFor(() => expect(listings).toBe(before + 1));

    await opened.user.click(submitButton());

    expect(await keyField()).toHaveValue(secret);
  });
});
