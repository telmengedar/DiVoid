import { afterAll, beforeAll, describe, expect, it, vi } from 'vitest';
import { renderHook, waitFor } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { http, HttpResponse } from 'msw';
import { setupServer } from 'msw/node';
import type { ReactNode } from 'react';
import { useEndApiKey } from './useApiKeys';

vi.mock('@/features/auth/AppSession', () => ({
  useAuth: () => ({ mode: 'oidc', isAuthenticated: true, user: { access_token: 'token' } }),
}));
vi.mock('@/lib/constants', async (original) => ({
  ...await original<typeof import('@/lib/constants')>(),
  API_BASE_URL: 'http://localhost/api',
}));
vi.mock('sonner', () => ({ toast: { error: vi.fn(), success: vi.fn(), info: vi.fn() } }));

const server = setupServer(
  http.delete('http://localhost/api/apikeys/:id', () => new HttpResponse(null, { status: 204 })),
);

beforeAll(() => server.listen({ onUnhandledRequest: 'error' }));
afterAll(() => server.close());

describe('useEndApiKey', () => {
  it('makes every cached view of the keys stale and no other', async () => {
    const queries = new QueryClient();
    const views = [['apikeys', 'list'], ['apikeys', 'detail', 11], ['users', 'list']];
    views.forEach((key) => queries.setQueryData(key, {}));
    const stale = () => views.map((key) => queries.getQueryState(key)?.isInvalidated);
    const { result } = renderHook(() => useEndApiKey(), {
      wrapper: ({ children }: { children: ReactNode }) => (
        <QueryClientProvider client={queries}>{children}</QueryClientProvider>
      ),
    });
    expect(stale()).toEqual([false, false, false]);

    result.current.mutate(11);

    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(stale()).toEqual([true, true, false]);
  });
});
