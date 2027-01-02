import { describe, it, expect, vi, beforeAll, afterEach, afterAll, beforeEach } from 'vitest';
import { render, screen, fireEvent, waitFor } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { http, HttpResponse } from 'msw';
import { setupServer } from 'msw/node';
import { toast } from 'sonner';
import { BASE_URL } from '@/test/msw/handlers';
import { WorkspaceCanvas } from './WorkspaceCanvas';

vi.mock('@xyflow/react', async (importOriginal) => {
  const actual = await importOriginal<typeof import('@xyflow/react')>();
  return {
    ...actual,
    ReactFlow: () => <div data-testid="mock-reactflow" />,
  };
});

vi.mock('@/features/auth/AppSession', () => ({
  useAuth: vi.fn(() => ({
    isAuthenticated: true,
    user: { access_token: 'test-token' },
    signinRedirect: vi.fn(),
    signinSilent: vi.fn().mockResolvedValue(undefined),
  })),
}));

vi.mock('@/lib/constants', async (importOriginal) => {
  const actual = await importOriginal<typeof import('@/lib/constants')>();
  const { BASE_URL: url } = await import('@/test/msw/handlers');
  return { ...actual, API_BASE_URL: url };
});

vi.mock('sonner', () => ({
  toast: { error: vi.fn(), success: vi.fn(), info: vi.fn(), warning: vi.fn() },
}));

let uploads = 0;
let deletions = 0;

const server = setupServer(
  http.get(`${BASE_URL}/nodes`, () => HttpResponse.json({ result: [], total: 0 })),
  http.get(`${BASE_URL}/types`, () => HttpResponse.json({ result: [], total: 0 })),
  http.post(`${BASE_URL}/nodes`, () =>
    HttpResponse.json({ id: 7, type: 'documentation', name: 'notes.md', status: null }),
  ),
  http.post(`${BASE_URL}/nodes/7/content`, () => {
    uploads += 1;
    return new HttpResponse(null, { status: 204 });
  }),
  http.delete(`${BASE_URL}/nodes/7`, () => {
    deletions += 1;
    return new HttpResponse(null, { status: 204 });
  }),
);

beforeAll(() => server.listen({ onUnhandledRequest: 'warn' }));
afterAll(() => server.close());
beforeEach(() => {
  sessionStorage.clear();
  uploads = 0;
  deletions = 0;
});
afterEach(() => {
  vi.useRealTimers();
  server.resetHandlers();
  vi.clearAllMocks();
});

function drop() {
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <WorkspaceCanvas onPeek={() => {}} />
    </QueryClientProvider>,
  );
  const file = new File(['# notes'], 'notes.md', { type: 'text/markdown' });
  fireEvent.drop(screen.getByTestId('mock-reactflow'), { dataTransfer: { files: [file] } });
}

describe('file drop on the canvas', () => {
  it('confirms a complete drop', async () => {
    drop();

    await waitFor(() => expect(toast.success).toHaveBeenCalledWith('Created node "notes.md"'));
    expect(uploads).toBe(1);
    expect(toast.error).not.toHaveBeenCalled();
  });

  it.each([400, 403, 413])('says that the node exists without content after a %i, and keeps the node', async (status) => {
    server.use(
      http.post(`${BASE_URL}/nodes/7/content`, () =>
        HttpResponse.json({ code: 'badparameter', text: 'File too large.' }, { status }),
      ),
    );

    drop();

    await waitFor(() => expect(toast.error).toHaveBeenCalledWith(
      'Could not upload the content of "notes.md". File too large. The node exists without content.',
    ));
    expect(toast.error).toHaveBeenCalledTimes(1);
    expect(toast.success).not.toHaveBeenCalled();
    expect(deletions).toBe(0);
  });

  it.each([500, 502, 504])('does not claim the node is empty after a %i', async (status) => {
    server.use(
      http.post(`${BASE_URL}/nodes/7/content`, () =>
        HttpResponse.json({ code: 'unhandled', text: 'Upstream failed.' }, { status }),
      ),
    );

    drop();

    await waitFor(() => expect(toast.error).toHaveBeenCalledWith(
      'Could not upload the content of "notes.md". Upstream failed. The node exists, but may be without content.',
    ));
    expect(deletions).toBe(0);
  });

  it('does not claim the node is empty when no answer arrives', async () => {
    server.use(http.post(`${BASE_URL}/nodes/7/content`, () => HttpResponse.error()));

    drop();

    await waitFor(() => expect(toast.error).toHaveBeenCalledWith(
      'Could not upload the content of "notes.md". No answer arrived. The node exists, but may be without content.',
    ));
    expect(deletions).toBe(0);
  });

  it('reports an upload ended by the timeout', async () => {
    let asked = false;
    server.use(
      http.post(`${BASE_URL}/nodes/7/content`, async () => {
        asked = true;
        await new Promise(() => {});
      }),
    );
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'], shouldAdvanceTime: true });

    drop();
    await waitFor(() => expect(asked).toBe(true));
    await vi.advanceTimersByTimeAsync(30_000);

    await waitFor(() => expect(toast.error).toHaveBeenCalledWith(
      'Could not upload the content of "notes.md". The request timed out after 30 seconds. '
        + 'The node exists, but may be without content.',
    ));
  });

  it('reports a failed node creation once and uploads nothing', async () => {
    server.use(
      http.post(`${BASE_URL}/nodes`, () =>
        HttpResponse.json({ code: 'badparameter', text: 'No name.' }, { status: 400 }),
      ),
    );

    drop();

    await waitFor(() => expect(toast.error).toHaveBeenCalledWith('badparameter: No name.'));
    await new Promise((resolve) => setTimeout(resolve, 50));
    expect(toast.error).toHaveBeenCalledTimes(1);
    expect(uploads).toBe(0);
  });
});
