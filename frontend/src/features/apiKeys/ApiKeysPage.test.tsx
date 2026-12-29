import { afterAll, afterEach, beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { http, HttpResponse } from 'msw';
import { setupServer } from 'msw/node';
import { toast } from 'sonner';
import { AppRoutes } from '@/app/routes';
import { ApiKeyProvider } from '@/features/auth/ApiKeyProvider';
import type { ApiKeyDetails, UserDetails } from '@/types/divoid';

vi.mock('sonner', () => ({ toast: { error: vi.fn(), success: vi.fn(), info: vi.fn() } }));
vi.mock('@/lib/constants', async (original) => ({
  ...await original<typeof import('@/lib/constants')>(),
  API_BASE_URL: 'http://localhost/api',
}));

const base = 'http://localhost/api';
const toni: UserDetails = {
  id: 1, name: 'Toni', email: null, enabled: true,
  createdAt: '2026-01-01T00:00:00', permissions: [], homeNodeId: null,
};
const mine: ApiKeyDetails = {
  id: 10, userId: 1, keyId: 'MINE', permissions: ['admin'], enabled: true,
  createdAt: '2026-01-01T08:00:00', lastUsedAt: '2026-02-01T09:00:00',
};
const other: ApiKeyDetails = { ...mine, id: 11, keyId: 'OTHER', lastUsedAt: null };
const orphan: ApiKeyDetails = { ...mine, id: 12, userId: 9, keyId: 'ORPHAN', permissions: ['read'] };
const waiting: ApiKeyDetails = {
  id: 13, userId: 1, keyId: 'TOKEN', permissions: ['read'], enabled: false,
  createdAt: '2026-01-01T08:00:00', enrollmentExpiresAt: '2999-01-01T00:00:00',
};

const keeper: UserDetails = { ...toni, id: 2, name: 'Keeper' };
const third: ApiKeyDetails = { ...mine, id: 14, userId: 2, keyId: 'THIRD' };

let people: UserDetails[] = [];
let permissions: string[] = [];
let stored: ApiKeyDetails[] = [];
let requests: string[] = [];
const server = setupServer(
  http.get(`${base}/users/me`, () => {
    requests.push('me');
    return HttpResponse.json({ ...toni, permissions });
  }),
  http.get(`${base}/users`, () => {
    requests.push('users');
    return HttpResponse.json({ result: people, total: people.length });
  }),
  http.get(`${base}/apikeys`, () => {
    requests.push('apikeys');
    return HttpResponse.json({ result: stored, total: stored.length });
  }),
  http.delete(`${base}/apikeys/:id`, ({ params }) => {
    requests.push(`delete ${params.id}`);
    stored = stored.filter((key) => key.id !== Number(params.id));
    return new HttpResponse(null, { status: 204 });
  }),
);

beforeAll(() => server.listen({ onUnhandledRequest: 'error' }));
beforeEach(() => {
  people = [toni, keeper];
  permissions = ['admin'];
  stored = [mine, other, orphan, waiting];
  requests = [];
});
afterEach(() => {
  cleanup();
  vi.useRealTimers();
  server.resetHandlers();
  vi.clearAllMocks();
});
afterAll(() => server.close());

async function open() {
  const user = userEvent.setup();
  render(
    <MemoryRouter initialEntries={['/api-keys']}>
      <ApiKeyProvider>
        <AppRoutes />
      </ApiKeyProvider>
    </MemoryRouter>,
  );
  await user.type(screen.getByLabelText('API key'), 'MINE.secret');
  await user.click(screen.getByRole('button', { name: 'Sign in' }));
  await screen.findByRole('heading', { name: 'API keys' });
  return user;
}

const endButton = (keyId: string) => screen.findByRole('button', { name: new RegExp(`^End key ${keyId} of`) });
const lastAdminWarning = /This is the last valid admin key/;
const ownKeyWarning = /You are signed in with this key/;
const deletes = () => requests.filter((request) => request.startsWith('delete'));
const confirmButton = () => screen.getByRole('button', { name: 'End key' });

async function confirm(user: ReturnType<typeof userEvent.setup>) {
  await waitFor(() => expect(confirmButton()).toBeEnabled());
  await user.click(confirmButton());
}

function gate() {
  let release = () => {};
  const opened = new Promise<void>((resolve) => { release = resolve; });
  return { opened, release: () => release() };
}

describe('ApiKeysPage', () => {
  it('names the user and shows an orphaned key', async () => {
    await open();

    const table = await screen.findByRole('table', { name: 'API keys' });
    const rows = within(table).getAllByRole('row').slice(1);
    expect(rows).toHaveLength(4);
    expect(within(rows[0]).getByRole('rowheader')).toHaveTextContent('Toni (id 1)');
    expect(rows[0]).toHaveTextContent('admin');
    expect(rows[0]).toHaveTextContent(new Date('2026-01-01T08:00:00Z').toLocaleString());
    expect(rows[0]).toHaveTextContent(new Date('2026-02-01T09:00:00Z').toLocaleString());
    expect(rows[0]).toHaveTextContent('never');
    expect(rows[0]).toHaveTextContent('MINE');
    expect(rows[0]).toHaveTextContent('valid');
    expect(within(rows[2]).getByRole('rowheader')).toHaveTextContent('Unknown user (9)');
    expect(rows[2]).toHaveTextContent('user disabled or missing');
    expect(rows[3]).toHaveTextContent('waiting for onboarding');
  });

  it('shows none for a key without rights, in the table and in the confirmation', async () => {
    stored = [{ ...mine, permissions: [] }];
    const user = await open();
    await user.click(await endButton('MINE'));

    expect(screen.getByRole('dialog')).toHaveTextContent('Rightsnone');
    expect(screen.getAllByText('none')).toHaveLength(2);
  });

  it('says so when there are no keys', async () => {
    stored = [];
    await open();

    expect(await screen.findByText('There are no API keys.')).toBeInTheDocument();
  });

  it('names the key in the confirmation and sends nothing on cancel', async () => {
    const user = await open();
    const trigger = await endButton('OTHER');
    await user.click(trigger);

    const dialog = screen.getByRole('dialog', { name: 'End API key' });
    expect(dialog).toHaveAccessibleDescription(/Toni \(id 1\).*admin.*OTHER.*never.*cannot be undone/);
    expect(dialog).not.toHaveTextContent(lastAdminWarning);
    expect(dialog).not.toHaveTextContent(ownKeyWarning);
    expect(dialog).not.toHaveTextContent('onboarding token');

    await user.click(screen.getByRole('button', { name: 'Cancel' }));
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    await waitFor(() => expect(trigger).toHaveFocus());
    expect(deletes()).toEqual([]);
  });

  it('ends the confirmed key and reloads the list', async () => {
    const user = await open();
    await user.click(await endButton('OTHER'));
    await confirm(user);

    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    await waitFor(() => expect(screen.queryByText('OTHER')).not.toBeInTheDocument());
    expect(screen.getByText('MINE')).toBeInTheDocument();
    expect(deletes()).toEqual(['delete 11']);
    expect(toast.success).toHaveBeenCalledWith('Key ended.');
  });

  it('treats a missing key as ended', async () => {
    server.use(http.delete(`${base}/apikeys/:id`, () => {
      stored = [mine];
      return HttpResponse.json({ code: 'data_entitynotfound', text: 'gone' }, { status: 404 });
    }));
    const user = await open();
    await user.click(await endButton('OTHER'));
    await confirm(user);

    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    await waitFor(() => expect(screen.queryByText('OTHER')).not.toBeInTheDocument());
    expect(toast.info).toHaveBeenCalledWith('This key was already gone. The list has been reloaded.');
    expect(toast.error).not.toHaveBeenCalled();
  });

  it.each([
    ['unhandled: Broken', () => HttpResponse.json({ code: 'unhandled', text: 'Broken' }, { status: 500 })],
    ['The key could not be ended.', () => HttpResponse.error()],
  ])('keeps the dialog open and reports "%s"', async (message, respond) => {
    server.use(http.delete(`${base}/apikeys/:id`, respond));
    const user = await open();
    await user.click(await endButton('OTHER'));
    await confirm(user);

    await waitFor(() => expect(toast.error).toHaveBeenCalledWith(message));
    expect(screen.getByRole('dialog', { name: 'End API key' })).toBeInTheDocument();
    expect(await screen.findByRole('button', { name: 'End key' })).toBeEnabled();
  });

  it('says that a waiting enrollment loses its token', async () => {
    const user = await open();
    await user.click(await endButton('TOKEN'));

    expect(screen.getByRole('dialog')).toHaveTextContent('This withdraws the onboarding token.');
  });

  it('warns about the last valid admin key', async () => {
    stored = [other, orphan];
    const user = await open();
    await user.click(await endButton('OTHER'));

    expect(screen.getByRole('dialog')).toHaveTextContent(lastAdminWarning);
    expect(screen.getByRole('dialog')).not.toHaveTextContent(ownKeyWarning);
  });

  it('warns about the key the caller is signed in with and signs out after ending it', async () => {
    server.use(http.get(`${base}/apikeys`, () => (stored.includes(mine)
      ? HttpResponse.json({ result: stored, total: stored.length })
      : HttpResponse.json({ code: 'unauthorized', text: 'API key not recognised' }, { status: 401 }))));
    const user = await open();
    await user.click(await endButton('MINE'));

    expect(screen.getByRole('dialog')).toHaveTextContent(ownKeyWarning);
    expect(screen.getByRole('dialog')).not.toHaveTextContent(lastAdminWarning);

    await confirm(user);
    expect(await screen.findByLabelText('API key')).toHaveValue('');
    expect(screen.queryByRole('table')).not.toBeInTheDocument();
  });

  it('sends no key or user request without admin', async () => {
    permissions = ['read', 'write', 'enroll'];
    const user = await open();

    expect(await screen.findByText('This page needs administrator rights.')).toBeInTheDocument();
    expect(requests).toEqual(['me']);

    await user.click(screen.getByRole('button', { name: 'User menu for Toni' }));
    expect(await screen.findByRole('menuitem', { name: 'Sign out' })).toBeInTheDocument();
    expect(screen.queryByRole('menuitem', { name: 'API keys' })).not.toBeInTheDocument();
  });

  it.each(['apikeys', 'users'])('says so when the %s cannot be loaded', async (path) => {
    server.use(http.get(`${base}/${path}`, () => HttpResponse.json({ code: 'unhandled', text: 'Broken' }, { status: 500 })));
    await open();

    expect(await screen.findByRole('alert')).toHaveTextContent(/The keys could not be loaded\..*Broken/);
    expect(screen.queryByRole('table')).not.toBeInTheDocument();
  });

  it('is reached from the user menu by an administrator', async () => {
    const user = await open();
    await user.click(screen.getByRole('button', { name: 'User menu for Toni' }));

    const item = await screen.findByRole('menuitem', { name: 'API keys' });
    expect(item).toHaveAttribute('href', '/api-keys');
  });

  it('shows each time in its own column', async () => {
    stored = [{ ...mine, expiresAt: '2998-03-04T05:06:07' }];
    await open();

    const row = (await screen.findByText('MINE')).closest('tr') as HTMLTableRowElement;
    const cells = within(row).getAllByRole('cell').map((cell) => cell.textContent);
    expect(cells.slice(1, 4)).toEqual(
      ['2026-01-01T08:00:00Z', '2026-02-01T09:00:00Z', '2998-03-04T05:06:07Z'].map((time) => new Date(time).toLocaleString()),
    );
  });

  it('does not speak of an onboarding token for a switched-off key', async () => {
    stored = [{ ...other, enabled: false }];
    const user = await open();
    await user.click(await endButton('OTHER'));

    expect(screen.getByRole('dialog')).toHaveTextContent('OTHER');
    expect(screen.getByRole('dialog')).not.toHaveTextContent('onboarding token');
  });

  it('does not count the admin key of a disabled user', async () => {
    people = [toni, { ...keeper, enabled: false }];
    stored = [other, third];
    const user = await open();
    await user.click(await endButton('OTHER'));

    expect(screen.getByRole('dialog')).toHaveTextContent(lastAdminWarning);
  });

  it('finds admin anywhere in the rights', async () => {
    stored = [{ ...other, permissions: ['read', 'admin'] }, { ...third, permissions: ['read', 'admin'] }];
    const user = await open();
    await user.click(await endButton('OTHER'));
    await waitFor(() => expect(confirmButton()).toBeEnabled());
    expect(screen.getByRole('dialog')).not.toHaveTextContent(lastAdminWarning);

    await user.click(screen.getByRole('button', { name: 'Cancel' }));
    stored = [stored[0]];
    await user.click(await endButton('OTHER'));
    expect(await screen.findByText(lastAdminWarning)).toBeInTheDocument();
  });

  it('warns when the other admin key was ended elsewhere since the list was loaded', async () => {
    stored = [other, third];
    const user = await open();
    const trigger = await endButton('OTHER');
    stored = [other];
    await user.click(trigger);

    expect(await screen.findByText(lastAdminWarning)).toBeInTheDocument();
  });

  it('warns when the owner of the other admin key was disabled since the list was loaded', async () => {
    stored = [other, third];
    const user = await open();
    const trigger = await endButton('OTHER');
    people = [toni, { ...keeper, enabled: false }];
    await user.click(trigger);

    expect(await screen.findByText(lastAdminWarning)).toBeInTheDocument();
  });

  it('warns as soon as the reloaded list shows the other admin key has run out', async () => {
    vi.useFakeTimers({ toFake: ['Date', 'setInterval', 'clearInterval'] });
    vi.setSystemTime(new Date('2026-06-15T12:00:00Z'));
    stored = [other, { ...third, expiresAt: '2026-06-15T12:00:20' }];
    const user = await open();
    const trigger = await endButton('OTHER');

    vi.setSystemTime(new Date('2026-06-15T12:00:26Z'));
    await user.click(trigger);

    expect(await screen.findByText(lastAdminWarning)).toBeInTheDocument();
  });

  it('warns when the other admin key runs out while the confirmation is open', async () => {
    vi.useFakeTimers({ toFake: ['Date'] });
    vi.setSystemTime(new Date('2026-06-15T12:00:00Z'));
    stored = [other, { ...third, expiresAt: '2026-06-15T12:00:20' }];
    const user = await open();
    await user.click(await endButton('OTHER'));
    await waitFor(() => expect(confirmButton()).toBeEnabled());
    expect(screen.getByRole('dialog')).not.toHaveTextContent(lastAdminWarning);
    const sent = requests.length;

    vi.setSystemTime(new Date('2026-06-15T12:00:26Z'));

    expect(await screen.findByText(lastAdminWarning, undefined, { timeout: 3000 })).toBeInTheDocument();
    expect(screen.getByText('ended')).toBeInTheDocument();
    expect(requests).toHaveLength(sent);
  });

  it('drops the warning when the key being ended has run out itself', async () => {
    vi.useFakeTimers({ toFake: ['Date'] });
    vi.setSystemTime(new Date('2026-06-15T12:00:00Z'));
    stored = [{ ...other, expiresAt: '2026-06-15T12:00:20' }];
    const user = await open();
    await user.click(await endButton('OTHER'));
    expect(screen.getByRole('dialog')).toHaveTextContent(lastAdminWarning);

    vi.setSystemTime(new Date('2026-06-15T12:00:26Z'));

    await waitFor(() => expect(screen.getByRole('dialog')).not.toHaveTextContent(lastAdminWarning), { timeout: 3000 });
  });

  it.each(['apikeys', 'users'])('holds the confirmation back while the %s reload', async (path) => {
    const user = await open();
    const trigger = await endButton('OTHER');
    const reload = gate();
    server.use(http.get(`${base}/${path}`, async () => {
      await reload.opened;
      return HttpResponse.json({ result: path === 'users' ? people : stored, total: 0 });
    }));
    await user.click(trigger);

    expect(confirmButton()).toBeDisabled();

    reload.release();
    await waitFor(() => expect(confirmButton()).toBeEnabled());
  });

  it('disables the confirm button and says so while the key is being ended', async () => {
    const answer = gate();
    server.use(http.delete(`${base}/apikeys/:id`, async () => {
      await answer.opened;
      return new HttpResponse(null, { status: 204 });
    }));
    const user = await open();
    await user.click(await endButton('OTHER'));
    await confirm(user);

    expect(await screen.findByRole('button', { name: 'Ending…' })).toBeDisabled();

    answer.release();
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
  });

  it('keeps the table and the confirmation when a reload fails', async () => {
    const user = await open();
    const trigger = await endButton('OTHER');
    server.use(http.get(`${base}/users`, () => HttpResponse.json({ code: 'unhandled', text: 'Broken' }, { status: 500 })));
    await user.click(trigger);

    expect(await screen.findByText(/These warnings may be out of date/)).toBeInTheDocument();
    expect(screen.getByRole('dialog', { name: 'End API key' })).toBeInTheDocument();
    expect(screen.getByRole('table', { hidden: true })).toHaveTextContent('OTHER');
    expect(screen.getByRole('alert', { hidden: true })).toHaveTextContent(/The list could not be reloaded\..*Broken/);
    expect(confirmButton()).toBeEnabled();
  });
});
