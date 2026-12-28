import { describe, it, expect, vi, beforeAll, afterEach, afterAll } from 'vitest';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { http, HttpResponse } from 'msw';
import { setupServer } from 'msw/node';
import { BASE_URL } from '@/test/msw/handlers';
import type { Page, NodeDetails } from '@/types/divoid';
import {
  LIFECYCLE_STATUS_NODES,
  LIFECYCLE_TYPE_DOCS,
} from '@/features/vocabulary/lifecycleFixtures';
import { toast } from 'sonner';
import { TaskListView } from './TaskListView';

const taskFixtures: Page<NodeDetails> = {
  result: [
    { id: 30, type: 'task', name: 'Fix login', status: 'open' },
    { id: 33, type: 'task', name: 'Wait for review', status: 'blocked' },
    { id: 34, type: 'task', name: 'Untriaged', status: null },
  ],
  total: 3,
};

const tasksGroupFixture: Page<NodeDetails> = {
  result: [{ id: 99, type: 'documentation', name: 'Backlog', status: null }],
  total: 1,
};

let pathRequests: URL[] = [];
let vocabularyMode: 'lifecycle' | 'empty' | 'failing' = 'lifecycle';

const server = setupServer(
  http.get(`${BASE_URL}/nodes`, ({ request }) => {
    const url = new URL(request.url);
    if (url.searchParams.get('type') === 'status') {
      if (vocabularyMode === 'failing') return HttpResponse.json({ code: 'x', text: 'x' }, { status: 403 });
      return HttpResponse.json({
        result: vocabularyMode === 'empty' ? [] : LIFECYCLE_STATUS_NODES,
        total: 0,
      });
    }
    if (url.searchParams.get('type') === 'documentation') {
      return HttpResponse.json({
        result: vocabularyMode === 'lifecycle' ? LIFECYCLE_TYPE_DOCS : [],
        total: 0,
      });
    }
    if (url.searchParams.get('linkedto') && url.searchParams.get('name') === 'Backlog') {
      return HttpResponse.json(tasksGroupFixture);
    }
    if (url.searchParams.get('path')) {
      pathRequests.push(url);
      return HttpResponse.json(taskFixtures);
    }
    return HttpResponse.json({ result: [], total: 0 });
  }),
);

beforeAll(() => server.listen({ onUnhandledRequest: 'warn' }));
afterEach(() => {
  server.resetHandlers();
  pathRequests = [];
  vocabularyMode = 'lifecycle';
  sessionStorage.clear();
  vi.clearAllMocks();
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

vi.mock('@/lib/constants', async (importOriginal) => ({
  ...(await importOriginal<typeof import('@/lib/constants')>()),
  API_BASE_URL: BASE_URL,
  TASKS_GROUP_NAME: 'Backlog',
}));

vi.mock('sonner', () => ({
  toast: { error: vi.fn(), success: vi.fn(), warning: vi.fn(), info: vi.fn() },
}));

function renderView() {
  const queryClient = new QueryClient({
    defaultOptions: { queries: { retry: false }, mutations: { retry: false } },
  });
  return render(
    <MemoryRouter>
      <QueryClientProvider client={queryClient}>
        <TaskListView projectId={20} />
      </QueryClientProvider>
    </MemoryRouter>,
  );
}

describe('TaskListView status filter', () => {
  it('TaskListView All pill omits the status parameter', async () => {
    const user = userEvent.setup();
    renderView();

    await waitFor(() => {
      expect(pathRequests.length).toBeGreaterThan(0);
    });
    expect(pathRequests[0].searchParams.get('status')).toBe('new,open,in-progress');

    const allPill = screen.getByRole('button', { name: 'All' });
    expect(allPill).toHaveAttribute('aria-pressed', 'false');
    await user.click(allPill);

    await waitFor(() => {
      expect(pathRequests.some((u) => !u.searchParams.has('status'))).toBe(true);
    });
    expect(allPill).toHaveAttribute('aria-pressed', 'true');
    expect(screen.getByRole('button', { name: 'open' })).toHaveAttribute('aria-pressed', 'false');
  });

  it('offers a status seen in the fetched tasks as a pill and remembers it', async () => {
    renderView();

    const blockedPill = await screen.findByRole('button', { name: 'blocked' });
    expect(blockedPill).toHaveAttribute('aria-pressed', 'false');
    expect(
      within(screen.getByTestId('status-filter-pills'))
        .getAllByRole('button')
        .map((b) => b.textContent),
    ).toEqual(['All', 'new', 'open', 'in-progress', 'cancelled', 'closed', 'blocked']);
    await waitFor(() =>
      expect(JSON.parse(sessionStorage.getItem('divoid.tasks.statusFilter.known') ?? '[]')).toEqual([
        'open',
        'blocked',
      ]),
    );
  });

  it('shows every fetched task on the board, off-list and status-less ones included', async () => {
    sessionStorage.setItem('divoid.tasks.view.20', 'board');
    sessionStorage.setItem('divoid.tasks.statusFilter', '[]');
    renderView();

    await screen.findByTestId('kanban-card-34');
    const columns = screen
      .getAllByTestId(/^kanban-(column|no-status-column)/)
      .filter((el) => el.getAttribute('data-kanban-column') === 'true')
      .map((el) => el.getAttribute('data-testid'));
    expect(columns).toEqual([
      'kanban-column-new',
      'kanban-column-open',
      'kanban-column-in-progress',
      'kanban-column-cancelled',
      'kanban-column-closed',
      'kanban-column-blocked',
      'kanban-no-status-column',
    ]);
    expect(screen.getByTestId('kanban-column-blocked')).toContainElement(
      screen.getByTestId('kanban-card-33'),
    );
    expect(screen.getByTestId('kanban-no-status-column')).toContainElement(
      screen.getByTestId('kanban-card-34'),
    );
  });

  it('TaskListView queries the configured tasks group name in the path', async () => {
    renderView();

    await waitFor(() => {
      expect(pathRequests.length).toBeGreaterThan(0);
    });
    expect(pathRequests[0].searchParams.get('path')).toBe('[id:20]/[name:Backlog]/[type:task]');
  });

  it('TaskListView finds the tasks group by its configured name so the create dialog offers the form', async () => {
    const user = userEvent.setup();
    renderView();

    await user.click(await screen.findByTestId('new-task-button'));

    expect(await screen.findByLabelText('Status')).toBeInTheDocument();
    expect(screen.queryByTestId('no-tasks-group-message')).not.toBeInTheDocument();
  });

  it('TaskListView reads the vocabulary before it asks for tasks', async () => {
    renderView();

    await waitFor(() => {
      expect(pathRequests.length).toBeGreaterThan(0);
    });
    expect(pathRequests.every((u) => u.searchParams.get('status') === 'new,open,in-progress')).toBe(
      true,
    );
  });

  it('task views work with an empty vocabulary: All default, columns and pills from the data', async () => {
    vocabularyMode = 'empty';
    sessionStorage.setItem('divoid.tasks.view.20', 'board');
    renderView();

    await screen.findByTestId('kanban-card-34');
    expect(pathRequests.length).toBeGreaterThan(0);
    expect(pathRequests.every((u) => !u.searchParams.has('status'))).toBe(true);
    expect(screen.getByRole('button', { name: 'All' })).toHaveAttribute('aria-pressed', 'true');
    expect(
      screen
        .getAllByTestId(/^kanban-(column|no-status-column)/)
        .filter((el) => el.getAttribute('data-kanban-column') === 'true')
        .map((el) => el.getAttribute('data-testid')),
    ).toEqual(['kanban-column-blocked', 'kanban-column-open', 'kanban-no-status-column']);
    expect(
      within(screen.getByTestId('status-filter-pills'))
        .getAllByRole('button')
        .map((b) => b.textContent),
    ).toEqual(['All', 'blocked', 'open']);
  });

  it('task views fall back to the data when the vocabulary read fails, without a toast', async () => {
    vocabularyMode = 'failing';
    renderView();

    await screen.findByRole('button', { name: 'blocked' });
    expect(pathRequests.every((u) => !u.searchParams.has('status'))).toBe(true);
    expect(screen.getByRole('button', { name: 'All' })).toHaveAttribute('aria-pressed', 'true');
    expect(toast.error).not.toHaveBeenCalled();
  });
});
