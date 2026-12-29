import { afterAll, afterEach, beforeAll, describe, expect, it, vi } from 'vitest';
import { render, screen } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { http, HttpResponse } from 'msw';
import { setupServer } from 'msw/node';
import { ApiKeysPage } from './ApiKeysPage';

vi.mock('@/features/auth/AppSession', () => ({
  useAuth: () => ({ mode: 'oidc', isAuthenticated: true, user: { access_token: 'token' } }),
}));
vi.mock('@/lib/constants', async (original) => ({
  ...await original<typeof import('@/lib/constants')>(),
  API_BASE_URL: 'http://localhost/api',
}));

let requests: string[] = [];
const server = setupServer(
  http.get('http://localhost/api/users/me', ({ request }) => {
    requests.push(new URL(request.url).pathname);
    return HttpResponse.json({ code: 'unhandled', text: 'Broken' }, { status: 500 });
  }),
);

beforeAll(() => server.listen({ onUnhandledRequest: 'error' }));
afterEach(() => server.resetHandlers());
afterAll(() => server.close());

describe('ApiKeysPage with a browser login', () => {
  it('asks for nothing else when the rights cannot be checked', async () => {
    requests = [];
    render(
      <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
        <ApiKeysPage />
      </QueryClientProvider>,
    );

    expect(await screen.findByRole('alert')).toHaveTextContent('Your rights could not be checked.');
    expect(requests).toEqual(['/api/users/me']);
  });
});
