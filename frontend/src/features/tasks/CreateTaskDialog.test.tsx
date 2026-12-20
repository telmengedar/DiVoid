import { describe, it, expect, vi, beforeAll, afterEach, afterAll } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { http, HttpResponse } from 'msw';
import { setupServer } from 'msw/node';
import { BASE_URL } from '@/test/msw/handlers';
import { LIFECYCLE_STATUS_NODES, LIFECYCLE_TYPE_DOCS } from '@/features/vocabulary/lifecycleFixtures';
import { CreateTaskDialog } from './CreateTaskDialog';

let vocabularyEmpty = false;
let createBodies: Record<string, unknown>[] = [];

const server = setupServer(
  http.get(`${BASE_URL}/nodes`, ({ request }) => {
    const type = new URL(request.url).searchParams.get('type');
    if (vocabularyEmpty) return HttpResponse.json({ result: [], total: 0 });
    return HttpResponse.json({
      result: type === 'status' ? LIFECYCLE_STATUS_NODES : LIFECYCLE_TYPE_DOCS,
      total: 0,
    });
  }),
  http.post(`${BASE_URL}/nodes`, async ({ request }) => {
    const body = (await request.json()) as Record<string, unknown>;
    createBodies.push(body);
    return HttpResponse.json({ id: 500, type: 'task', name: body.name, status: body.status ?? null });
  }),
  http.post(`${BASE_URL}/nodes/:id/links`, () => HttpResponse.json({})),
);

beforeAll(() => server.listen({ onUnhandledRequest: 'warn' }));
afterEach(() => {
  server.resetHandlers();
  vocabularyEmpty = false;
  createBodies = [];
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

function renderDialog(tasksGroupId: number | undefined) {
  const queryClient = new QueryClient({
    defaultOptions: { queries: { retry: false }, mutations: { retry: false } },
  });
  return render(
    <QueryClientProvider client={queryClient}>
      <CreateTaskDialog open onOpenChange={vi.fn()} tasksGroupId={tasksGroupId} />
    </QueryClientProvider>,
  );
}

describe('CreateTaskDialog status field', () => {
  it('CreateTaskDialog defaults the status to the first declared status and offers the others', async () => {
    renderDialog(99);

    const status = screen.getByLabelText('Status') as HTMLInputElement;
    await waitFor(() => {
      expect(status.value).toBe('new');
    });
    const options = document.querySelectorAll('#create-task-status-options option');
    expect([...options].map((o) => o.getAttribute('value'))).toEqual([
      'new',
      'open',
      'in-progress',
      'cancelled',
      'closed',
    ]);
  });

  it('CreateTaskDialog saves a free-text status that is not declared', async () => {
    const user = userEvent.setup();
    renderDialog(99);
    await waitFor(() => {
      expect((screen.getByLabelText('Status') as HTMLInputElement).value).toBe('new');
    });

    await user.type(screen.getByLabelText(/Name/), 'Wait for review');
    await user.clear(screen.getByLabelText('Status'));
    await user.type(screen.getByLabelText('Status'), 'blocked');
    await user.click(screen.getByRole('button', { name: 'Create task' }));

    await waitFor(() => {
      expect(createBodies).toHaveLength(1);
    });
    expect(createBodies[0]).toEqual({ type: 'task', name: 'Wait for review', status: 'blocked' });
  });

  it('CreateTaskDialog leaves the status unset when the vocabulary is empty', async () => {
    vocabularyEmpty = true;
    const user = userEvent.setup();
    renderDialog(99);

    await user.type(screen.getByLabelText(/Name/), 'First task');
    expect((screen.getByLabelText('Status') as HTMLInputElement).value).toBe('');
    await user.click(screen.getByRole('button', { name: 'Create task' }));

    await waitFor(() => {
      expect(createBodies).toHaveLength(1);
    });
    expect(createBodies[0]).toEqual({ type: 'task', name: 'First task' });
  });

  it('CreateTaskDialog names the configured tasks group when the project has none', () => {
    renderDialog(undefined);

    expect(screen.getByTestId('no-tasks-group-message')).toHaveTextContent('Backlog');
  });
});
