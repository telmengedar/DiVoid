// @vitest-environment happy-dom
import { describe, it, expect, vi, beforeAll, beforeEach, afterEach, afterAll } from 'vitest';
import { render, renderHook, screen, waitFor, fireEvent, act } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { http, HttpResponse } from 'msw';
import { setupServer } from 'msw/node';
import {
  BASE_URL,
  viewportPageWithFilterFixtures,
  typeCatalogPage,
} from '@/test/msw/handlers';
import { LIFECYCLE_STATUS_NODES, LIFECYCLE_TYPE_DOCS, lifecycleVocabulary } from '@/features/vocabulary/lifecycleFixtures';
import {
  EMPTY_STATUS_VOCABULARY,
  type StatusVocabulary,
} from '@/features/vocabulary/statusVocabulary';
import type { Page, PositionedNodeDetails } from '@/types/divoid';
import { useWorkspaceFilters } from './useWorkspaceFilters';

let viewportNodes: PositionedNodeDetails[] = viewportPageWithFilterFixtures.result;
let declaresStatuses = true;
let vocabularyGate: Promise<void> = Promise.resolve();
const viewportQueries: URLSearchParams[] = [];

function filterViewportPage(url: URL): Page<PositionedNodeDetails> {
  const typeParam = url.searchParams.get('type');
  const statusParam = url.searchParams.get('status');
  const nostatus = url.searchParams.get('nostatus') === 'true';

  let results = [...viewportNodes];

  if (typeParam) {
    const types = typeParam.split(',');
    results = results.filter((n) => n.type && types.includes(n.type));
  }

  if (statusParam || nostatus) {
    const statuses = statusParam ? statusParam.split(',') : [];
    results = results.filter((n) => {
      if (n.status === null) return nostatus;
      return statuses.includes(n.status);
    });
  }

  return { result: results, total: results.length };
}

function holdVocabulary() {
  let release = () => {};
  vocabularyGate = new Promise<void>((resolve) => {
    release = resolve;
  });
  return () => release();
}

async function nodesResponse(request: Request) {
  const url = new URL(request.url);
  if (url.searchParams.get('bounds')) {
    viewportQueries.push(url.searchParams);
    return HttpResponse.json(filterViewportPage(url));
  }
  await vocabularyGate;
  const type = url.searchParams.get('type');
  const declared =
    type === 'status' ? LIFECYCLE_STATUS_NODES : type === 'documentation' ? LIFECYCLE_TYPE_DOCS : [];
  const result = declaresStatuses ? declared : [];
  return HttpResponse.json({ result, total: result.length });
}

const server = setupServer(
  http.get(`${BASE_URL}/users/me`, () =>
    HttpResponse.json({
      id: 1, name: 'Toni', email: 'toni@mamgo.io', enabled: true,
      createdAt: '2026-01-01T00:00:00Z', permissions: ['read', 'write'],
    }),
  ),
  http.get(`${BASE_URL}/nodes`, ({ request }) => nodesResponse(request)),
  http.get(`${BASE_URL}/types`, () => HttpResponse.json(typeCatalogPage)),
  http.patch(`${BASE_URL}/nodes/:id`, () => new HttpResponse(null, { status: 204 })),
  http.post(`${BASE_URL}/nodes`, () =>
    HttpResponse.json({ id: 99, type: 'task', name: 'New node', status: 'open' }),
  ),
);

beforeAll(() => server.listen({ onUnhandledRequest: 'warn' }));
beforeEach(() => {
  viewportNodes = viewportPageWithFilterFixtures.result;
  declaresStatuses = true;
  vocabularyGate = Promise.resolve();
  viewportQueries.length = 0;
});
afterEach(() => {
  server.resetHandlers();
  sessionStorage.clear();
});
afterAll(() => server.close());

vi.mock('@/features/auth/AppSession', () => ({
  useAuth: vi.fn(() => ({
    isAuthenticated: true,
    user: { access_token: 'test-token' },
    signinRedirect: vi.fn(),
    signinSilent: vi.fn().mockResolvedValue(undefined),
  })),
}));

vi.mock('@/lib/constants', () => ({
  API_BASE_URL: BASE_URL,
  API: {
    USERS: { ME: '/users/me' },
    NODES: {
      LIST: '/nodes',
      DETAIL: (id: number) => `/nodes/${id}`,
      CONTENT: (id: number) => `/nodes/${id}/content`,
      LINKS: (id: number) => `/nodes/${id}/links`,
      UNLINK: (s: number, t: number) => `/nodes/${s}/links/${t}`,
      ADJACENCY: '/nodes/links',
    },
    HEALTH: '/health',
    TYPES: '/types',
  },
  ROUTES: {
    HOME: '/',
    SEARCH: '/search',
    NODE_DETAIL: (id: number) => `/nodes/${id}`,
    WORKSPACE: '/workspace',
    TASKS: '/tasks',
    PROJECT_TASKS: (id: number) => `/tasks/${id}`,
  },
}));

vi.mock('sonner', () => ({ toast: { error: vi.fn(), success: vi.fn() } }));

vi.mock('next-themes', () => ({
  useTheme: vi.fn(() => ({ resolvedTheme: 'dark', setTheme: vi.fn() })),
}));

function makeQC() {
  return new QueryClient({
    defaultOptions: {
      queries:   { retry: false, staleTime: 0 },
      mutations: { retry: false },
    },
  });
}

let WorkspacePage: typeof import('./WorkspacePage').WorkspacePage;

beforeAll(async () => {
  const mod = await import('./WorkspacePage');
  WorkspacePage = mod.WorkspacePage;
});

function renderPage() {
  return render(
    <MemoryRouter initialEntries={['/workspace']}>
      <QueryClientProvider client={makeQC()}>
        <WorkspacePage />
      </QueryClientProvider>
    </MemoryRouter>,
  );
}

async function findNode(name: string) {
  return screen.findByText(name, {}, { timeout: 5000 });
}

async function openFilter(label: 'Type' | 'Status') {
  fireEvent.click(screen.getByRole('button', { name: new RegExp(`${label} filter`, 'i') }));
  return screen.findByRole('dialog', { name: `${label} filter options` });
}

function checkbox(name: string) {
  return screen.getByRole('checkbox', { name });
}

function offeredStatuses(dialog: HTMLElement) {
  return [...dialog.querySelectorAll('[role="checkbox"]')].map((c) => c.getAttribute('aria-label'));
}

function renderFilters(liveTypeValues: string[], vocabulary: StatusVocabulary) {
  return renderHook(() =>
    useWorkspaceFilters({ liveTypeValues, vocabulary, vocabularySettled: true }),
  );
}

describe('WorkspaceFilters type filter', () => {
  it('deselecting task type hides task nodes; re-selecting shows them again', async () => {
    renderPage();
    await findNode('First task');

    await openFilter('Type');
    await waitFor(() => expect(checkbox('task')).toBeChecked());

    fireEvent.click(checkbox('task'));
    expect(checkbox('task')).not.toBeChecked();
    await waitFor(() => expect(screen.queryByText('First task')).not.toBeInTheDocument(), {
      timeout: 5000,
    });
    expect(await findNode('Some doc')).toBeInTheDocument();

    fireEvent.click(checkbox('task'));
    expect(await findNode('First task')).toBeInTheDocument();
  });

  it('checks every catalog type by default, including ones no frontend list names, and narrows nothing', async () => {
    renderPage();
    await findNode('First task');
    await openFilter('Type');

    await waitFor(() => expect(checkbox('product')).toBeChecked());
    expect(checkbox('task')).toBeChecked();
    expect(checkbox('untyped')).toBeChecked();
    expect(screen.getByRole('button', { name: /type filter/i })).toHaveAccessibleName(
      'Type filter — 6 of 6 selected',
    );
    expect(viewportQueries.every((q) => !q.has('type') && !q.has('notype'))).toBe(true);
  });

  it('type-absent /types entries map to the untyped checkbox', async () => {
    server.use(
      http.get(`${BASE_URL}/types`, () =>
        HttpResponse.json({ result: [{ id: 29, count: 1 }], total: 1 }),
      ),
    );
    renderPage();
    await findNode('First task');
    await openFilter('Type');

    await waitFor(() => expect(checkbox('untyped')).toBeInTheDocument());
    expect(screen.queryByRole('checkbox', { name: 'task' })).not.toBeInTheDocument();
  });

  it('WorkspaceCanvas does not narrow by type while the type catalog loads', async () => {
    sessionStorage.setItem('divoid.workspace.typeFilter', JSON.stringify(['task']));
    server.use(http.get(`${BASE_URL}/types`, () => new Promise<never>(() => {})));

    renderPage();
    await findNode('Some doc');

    expect(viewportQueries.length).toBeGreaterThan(0);
    expect(viewportQueries.every((q) => !q.has('type') && !q.has('notype'))).toBe(true);
    const dialog = await openFilter('Type');
    expect(dialog).toHaveTextContent('Loading types…');
    expect(dialog.querySelectorAll('[role="checkbox"]')).toHaveLength(0);
  });

  it('does not narrow by type and says so when the type catalog fails', async () => {
    sessionStorage.setItem('divoid.workspace.typeFilter', JSON.stringify(['task']));
    server.use(http.get(`${BASE_URL}/types`, () => new HttpResponse(null, { status: 500 })));

    renderPage();
    await findNode('Some doc');

    const dialog = await openFilter('Type');
    await waitFor(() => expect(dialog).toHaveTextContent('No types available'));
    expect(viewportQueries.every((q) => !q.has('type'))).toBe(true);
    expect(screen.getByRole('button', { name: /type filter/i })).toHaveAccessibleName(
      'Type filter — 0 of 0 selected',
    );
  });

  it('narrows the query to a persisted type selection once the catalog is loaded', async () => {
    sessionStorage.setItem('divoid.workspace.typeFilter', JSON.stringify(['task']));
    sessionStorage.setItem(
      'divoid.workspace.typeFilter.known',
      JSON.stringify(['bug', 'documentation', 'product', 'session-log', 'task']),
    );

    renderPage();

    await waitFor(() => expect(viewportQueries[viewportQueries.length - 1]?.get('type')).toBe('task'), {
      timeout: 5000,
    });
  });

  it('restores a persisted type selection and reports it as active', () => {
    sessionStorage.setItem('divoid.workspace.typeFilter', JSON.stringify(['documentation']));
    sessionStorage.setItem('divoid.workspace.typeFilter.known', JSON.stringify(['documentation', 'task']));

    const { result } = renderFilters(['documentation', 'task'], EMPTY_STATUS_VOCABULARY);

    expect(result.current.selectedTypes).toEqual(['documentation']);
    expect(result.current.queryTypes).toEqual(['documentation']);
    expect(result.current.typeFilterActive).toBe(true);
  });

  it('previously-deselected types stay deselected after live catalog refresh', () => {
    sessionStorage.setItem('divoid.workspace.typeFilter', JSON.stringify(['documentation']));
    sessionStorage.setItem(
      'divoid.workspace.typeFilter.known',
      JSON.stringify(['task', 'documentation', 'bug']),
    );

    const { result } = renderFilters(
      ['task', 'documentation', 'bug', 'product', 'meeting'],
      EMPTY_STATUS_VOCABULARY,
    );

    expect(result.current.selectedTypes).toEqual(['documentation', 'product', 'meeting']);
  });

  it('keeps one entry for a persisted type the known list has not recorded yet', () => {
    sessionStorage.setItem('divoid.workspace.typeFilter', JSON.stringify(['task']));

    const { result } = renderFilters(['task', 'product'], EMPTY_STATUS_VOCABULARY);

    expect(result.current.selectedTypes).toEqual(['task', 'product']);
  });

  it('keeps a type unchecked from the default state unchecked after a remount', () => {
    const first = renderFilters(['task', 'bug'], EMPTY_STATUS_VOCABULARY);

    act(() => first.result.current.toggleType('bug'));
    first.unmount();
    const second = renderFilters(['task', 'bug'], EMPTY_STATUS_VOCABULARY);

    expect(second.result.current.selectedTypes).toEqual(['task', '__untyped__']);
    expect(second.result.current.typeFilterActive).toBe(true);
  });

  it('is not active while the catalog is unavailable, whatever was persisted', () => {
    sessionStorage.setItem('divoid.workspace.typeFilter', JSON.stringify(['task']));

    const { result } = renderFilters([], EMPTY_STATUS_VOCABULARY);

    expect(result.current.selectedTypes).toEqual(['task']);
    expect(result.current.typeFilterActive).toBe(false);
  });

  it('is not active while everything is checked', () => {
    const { result } = renderFilters(['task'], EMPTY_STATUS_VOCABULARY);

    expect(result.current.selectedTypes).toEqual(['task', '__untyped__']);
    expect(result.current.queryTypes).toEqual([]);
    expect(result.current.typeFilterActive).toBe(false);
  });
});

describe('WorkspaceFilters status filter', () => {
  it('closed task is hidden without user interaction, and no request goes out unfiltered first', async () => {
    renderPage();
    await findNode('First task');

    expect(screen.queryByText('Closed task')).not.toBeInTheDocument();
    expect(viewportQueries.length).toBeGreaterThan(0);
    expect(viewportQueries.map((q) => q.get('status'))).toEqual(
      viewportQueries.map(() => 'new,open,in-progress'),
    );
    expect(viewportQueries.every((q) => q.get('nostatus') === 'true')).toBe(true);
  });

  it('offers the declared statuses in lifecycle order, then "no status"', async () => {
    renderPage();
    await findNode('First task');

    const dialog = await openFilter('Status');

    expect(offeredStatuses(dialog)).toEqual([
      'new',
      'open',
      'in-progress',
      'cancelled',
      'closed',
      'no status',
    ]);
    expect(checkbox('closed')).not.toBeChecked();
    expect(checkbox('open')).toBeChecked();
    fireEvent.click(checkbox('closed'));
    expect(await findNode('Closed task')).toBeInTheDocument();
  });

  it('shows every node and checks nothing when the graph declares no statuses', async () => {
    declaresStatuses = false;
    viewportNodes = [
      ...viewportPageWithFilterFixtures.result,
      { id: 6, type: 'task', name: 'Stuck task', status: 'blocked', x: 0, y: 0, links: [] },
    ];

    renderPage();

    await findNode('Closed task');
    expect(viewportQueries.every((q) => !q.has('status') && !q.has('nostatus'))).toBe(true);
    const dialog = await openFilter('Status');
    await waitFor(() =>
      expect(offeredStatuses(dialog)).toEqual(['blocked', 'closed', 'open', 'no status']),
    );
    expect(dialog.querySelectorAll('[aria-checked="true"]')).toHaveLength(0);
  });

  it('useWorkspaceFilters adds a status seen in the viewport to the options', () => {
    const { result, unmount } = renderFilters(['task'], lifecycleVocabulary);

    act(() => result.current.recordSeenStatuses(['blocked', 'open']));

    expect(result.current.statusOptions).toEqual([
      'new',
      'open',
      'in-progress',
      'cancelled',
      'closed',
      'blocked',
      '__nostatus__',
    ]);
    unmount();
    expect(renderFilters(['task'], lifecycleVocabulary).result.current.statusOptions).toContain(
      'blocked',
    );
  });

  it('useWorkspaceFilters does not preselect a status first seen in the viewport', () => {
    const { result } = renderFilters(['task'], lifecycleVocabulary);

    act(() => result.current.recordSeenStatuses(['blocked']));

    expect(result.current.statusOptions).toContain('blocked');
    expect(result.current.selectedStatuses).toEqual(['new', 'open', 'in-progress', '__nostatus__']);
    expect(result.current.statusFilterActive).toBe(false);
  });

  it('accepts and offers a persisted status outside the vocabulary', () => {
    sessionStorage.setItem('divoid.workspace.statusFilter', JSON.stringify(['fixed']));

    const { result } = renderFilters(['task'], lifecycleVocabulary);

    expect(result.current.selectedStatuses).toEqual(['fixed']);
    expect(result.current.statusOptions).toContain('fixed');
    expect(result.current.statusFilterActive).toBe(true);
  });

  it('toggles from the default selection and persists the result', () => {
    const { result } = renderFilters(['task'], lifecycleVocabulary);

    act(() => result.current.toggleStatus('closed'));
    act(() => result.current.toggleStatus('new'));

    expect(result.current.selectedStatuses).toEqual(['open', 'in-progress', '__nostatus__', 'closed']);
    expect(JSON.parse(sessionStorage.getItem('divoid.workspace.statusFilter') ?? 'null')).toEqual(
      result.current.selectedStatuses,
    );
    expect(result.current.statusFilterActive).toBe(true);
  });

  it('takes no status click before the vocabulary settles, so the default survives it', async () => {
    sessionStorage.setItem('divoid.workspace.statusFilter.known', JSON.stringify(['open', 'closed']));
    const release = holdVocabulary();
    renderPage();

    const dialog = await openFilter('Status');
    expect(dialog).toHaveTextContent('Loading statuses…');
    expect(offeredStatuses(dialog)).toEqual([]);
    expect(screen.getByRole('status')).toHaveTextContent('Loading nodes…');
    expect(viewportQueries).toHaveLength(0);

    release();
    await findNode('First task');
    expect(screen.queryByText('Loading nodes…')).not.toBeInTheDocument();
    fireEvent.click(checkbox('closed'));

    expect(JSON.parse(sessionStorage.getItem('divoid.workspace.statusFilter') ?? 'null')).toEqual([
      'new',
      'open',
      'in-progress',
      '__nostatus__',
      'closed',
    ]);
  });

  it('queries and offers a persisted selection without waiting for the vocabulary', async () => {
    sessionStorage.setItem('divoid.workspace.statusFilter', JSON.stringify(['closed']));
    holdVocabulary();
    renderPage();

    await findNode('Closed task');

    expect(viewportQueries.map((q) => q.get('status'))).toEqual(viewportQueries.map(() => 'closed'));
    expect(screen.queryByText('Loading nodes…')).not.toBeInTheDocument();
    expect(offeredStatuses(await openFilter('Status'))).toEqual(['closed', 'no status']);
  });

  it('is active once a status is added to the default selection', () => {
    const { result } = renderFilters(['task'], lifecycleVocabulary);
    expect(result.current.statusFilterActive).toBe(false);

    act(() => result.current.toggleStatus('closed'));

    expect(result.current.statusFilterActive).toBe(true);
  });

  it('preselects nothing when every declared status is terminal', () => {
    const terminalOnly: StatusVocabulary = {
      ...EMPTY_STATUS_VOCABULARY,
      acrossTypes: { ordered: ['done'], terminal: new Set(['done']) },
    };

    const { result } = renderFilters(['task'], terminalOnly);

    expect(result.current.selectedStatuses).toEqual([]);
    expect(result.current.statusOptions).toEqual(['done', '__nostatus__']);
  });

  it('closed task renders when the backend ignores the status filter', async () => {
    server.use(
      http.get(`${BASE_URL}/nodes`, ({ request }) =>
        new URL(request.url).searchParams.get('bounds')
          ? HttpResponse.json(viewportPageWithFilterFixtures)
          : HttpResponse.json({ result: [], total: 0 }),
      ),
    );

    renderPage();

    expect(await findNode('Closed task')).toBeInTheDocument();
  });
});
