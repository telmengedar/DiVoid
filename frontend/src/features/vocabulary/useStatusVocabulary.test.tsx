import { describe, it, expect, vi, beforeAll, afterEach, afterAll } from 'vitest';
import { renderHook, waitFor, act } from '@testing-library/react';
import {
  QueryClient,
  QueryClientProvider,
  focusManager,
  onlineManager,
  useQuery,
} from '@tanstack/react-query';
import type { ReactNode } from 'react';
import { http, HttpResponse } from 'msw';
import { setupServer } from 'msw/node';
import { BASE_URL } from '@/test/msw/handlers';
import { toast } from 'sonner';
import { LIFECYCLE_STATUS_NODES, LIFECYCLE_TYPE_DOCS } from './lifecycleFixtures';
import { useStatusVocabulary } from './useStatusVocabulary';

let requests: URL[] = [];
let failStatus: number | null = null;
let failuresLeft = 0;

const server = setupServer(
  http.get(`${BASE_URL}/nodes`, ({ request }) => {
    const url = new URL(request.url);
    requests.push(url);
    if (failStatus !== null && failuresLeft > 0 && url.searchParams.get('type') === 'status') {
      failuresLeft -= 1;
      return HttpResponse.json({ code: 'x', text: 'x' }, { status: failStatus });
    }
    return HttpResponse.json({
      result: url.searchParams.get('type') === 'status' ? LIFECYCLE_STATUS_NODES : LIFECYCLE_TYPE_DOCS,
      total: 0,
    });
  }),
);

beforeAll(() => server.listen({ onUnhandledRequest: 'warn' }));
afterEach(() => {
  server.resetHandlers();
  requests = [];
  failStatus = null;
  failuresLeft = 0;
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
}));

vi.mock('sonner', () => ({
  toast: { error: vi.fn(), success: vi.fn(), warning: vi.fn(), info: vi.fn() },
}));

function wrapperFor(queryClient: QueryClient) {
  return function Wrapper({ children }: { children: ReactNode }) {
    return <QueryClientProvider client={queryClient}>{children}</QueryClientProvider>;
  };
}

const wrapper = wrapperFor(new QueryClient({ defaultOptions: { queries: { retry: false } } }));

describe('useStatusVocabulary', () => {
  it('useStatusVocabulary is not settled while the read is paused offline', async () => {
    onlineManager.setOnline(false);
    try {
      const { result } = renderHook(() => useStatusVocabulary(), { wrapper: wrapperFor(new QueryClient()) });

      expect(result.current.isLoading).toBe(false);
      expect(result.current.isSettled).toBe(false);

      act(() => onlineManager.setOnline(true));
      await waitFor(() => expect(result.current.isSettled).toBe(true));
    } finally {
      onlineManager.setOnline(true);
    }
  });

  it('useStatusVocabulary reads the status nodes with link details and the type documentation nodes', async () => {
    const { result } = renderHook(() => useStatusVocabulary(), { wrapper });

    expect(result.current.isLoading).toBe(true);
    await waitFor(() => {
      expect(result.current.isLoading).toBe(false);
    });

    expect(result.current.vocabulary.forType('task').ordered).toEqual([
      'new',
      'open',
      'in-progress',
      'cancelled',
      'closed',
    ]);
    const statusRead = requests.find((u) => u.searchParams.get('type') === 'status');
    expect(statusRead?.searchParams.get('fields')).toBe('id,name,linkDetails');
    const docRead = requests.find((u) => u.searchParams.get('type') === 'documentation');
    expect(docRead?.searchParams.get('name')).toBe('type: %');
    expect(requests).toHaveLength(2);
  });

  it('useStatusVocabulary settles to the empty vocabulary without retry on a client error', async () => {
    failStatus = 403;
    failuresLeft = 10;
    const { result } = renderHook(() => useStatusVocabulary(), { wrapper: wrapperFor(new QueryClient()) });

    await waitFor(() => {
      expect(result.current.isLoading).toBe(false);
    });

    expect(result.current.vocabulary.forType('task').ordered).toEqual([]);
    expect(requests).toHaveLength(2);
    expect(toast.error).not.toHaveBeenCalled();
  });

  it('useStatusVocabulary retries a transient read failure before settling', async () => {
    failStatus = 503;
    failuresLeft = 1;
    const { result } = renderHook(() => useStatusVocabulary(), { wrapper: wrapperFor(new QueryClient()) });

    expect(result.current.isLoading).toBe(true);
    await waitFor(
      () => {
        expect(result.current.isLoading).toBe(false);
      },
      { timeout: 4000 },
    );

    expect(result.current.vocabulary.forType('task').ordered).toContain('open');
    expect(requests).toHaveLength(4);
  });

  it('useStatusVocabulary settles to empty after two retries of a persistent server error', async () => {
    failStatus = 500;
    failuresLeft = 100;
    const { result } = renderHook(() => useStatusVocabulary(), { wrapper: wrapperFor(new QueryClient()) });

    await waitFor(
      () => {
        expect(result.current.isLoading).toBe(false);
      },
      { timeout: 4000 },
    );

    expect(result.current.vocabulary.forType('task').ordered).toEqual([]);
    expect(requests).toHaveLength(6);
  });

  it('useStatusVocabulary reads the vocabulary once across several consumer mounts', async () => {
    const client = new QueryClient();
    const first = renderHook(() => useStatusVocabulary(), { wrapper: wrapperFor(client) });
    await waitFor(() => {
      expect(first.result.current.isLoading).toBe(false);
    });
    first.unmount();

    const second = renderHook(() => useStatusVocabulary(), { wrapper: wrapperFor(client) });
    const third = renderHook(() => useStatusVocabulary(), { wrapper: wrapperFor(client) });

    expect(second.result.current.vocabulary.forType('task').ordered).toContain('open');
    expect(third.result.current.isLoading).toBe(false);
    expect(client.isFetching()).toBe(0);
    await new Promise((resolve) => setTimeout(resolve, 300));
    expect(client.isFetching()).toBe(0);
    expect(requests).toHaveLength(2);
  });

  it('useStatusVocabulary is not read again when every node query is invalidated', async () => {
    const client = new QueryClient();
    let nodeReads = 0;
    const { result } = renderHook(
      () => {
        useQuery({ queryKey: ['nodes', 'probe'], queryFn: () => ++nodeReads });
        return useStatusVocabulary();
      },
      { wrapper: wrapperFor(client) },
    );
    await waitFor(() => {
      expect(result.current.isLoading).toBe(false);
    });

    await act(async () => {
      await client.invalidateQueries({ queryKey: ['nodes'] });
    });

    expect(nodeReads).toBe(2);
    expect(client.isFetching()).toBe(0);
    expect(requests).toHaveLength(2);
  });

  describe('later in the session', () => {
    afterEach(() => {
      vi.useRealTimers();
      focusManager.setFocused(undefined);
      onlineManager.setOnline(true);
    });

    it('useStatusVocabulary does not read again for a mount long after the first read', async () => {
      vi.useFakeTimers({ shouldAdvanceTime: true });
      const client = new QueryClient();
      const first = renderHook(() => useStatusVocabulary(), { wrapper: wrapperFor(client) });
      await waitFor(() => {
        expect(first.result.current.isLoading).toBe(false);
      });

      await act(async () => {
        await vi.advanceTimersByTimeAsync(2 * 60 * 60 * 1000);
      });
      focusManager.setFocused(false);
      focusManager.setFocused(true);
      onlineManager.setOnline(false);
      onlineManager.setOnline(true);
      const later = renderHook(() => useStatusVocabulary(), { wrapper: wrapperFor(client) });

      expect(later.result.current.vocabulary.forType('task').ordered).toContain('open');
      expect(client.isFetching()).toBe(0);
      await act(async () => {
        await vi.advanceTimersByTimeAsync(1000);
      });
      expect(requests).toHaveLength(2);
    });

    it('useStatusVocabulary keeps the result while no consumer is mounted', async () => {
      vi.useFakeTimers({ shouldAdvanceTime: true });
      const client = new QueryClient();
      const first = renderHook(() => useStatusVocabulary(), { wrapper: wrapperFor(client) });
      await waitFor(() => {
        expect(first.result.current.isLoading).toBe(false);
      });
      first.unmount();

      await act(async () => {
        await vi.advanceTimersByTimeAsync(2 * 60 * 60 * 1000);
      });
      const later = renderHook(() => useStatusVocabulary(), { wrapper: wrapperFor(client) });

      expect(later.result.current.isLoading).toBe(false);
      expect(later.result.current.vocabulary.forType('task').ordered).toContain('open');
      await act(async () => {
        await vi.advanceTimersByTimeAsync(1000);
      });
      expect(requests).toHaveLength(2);
    });
  });
});
