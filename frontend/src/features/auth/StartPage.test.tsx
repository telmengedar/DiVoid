import { afterAll, afterEach, beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { MemoryRouter, useLocation, useNavigate } from 'react-router-dom';
import { delay, http, HttpResponse } from 'msw';
import { setupServer } from 'msw/node';
import { AppRoutes } from '@/app/routes';
import { useAuth } from './AppSession';

const config = vi.hoisted(() => ({ apiBase: '' }));

vi.mock('./AppSession', async (original) => ({
  ...await original<typeof import('./AppSession')>(),
  useAuth: vi.fn(),
}));
vi.mock('@/lib/constants', async (original) => ({
  ...await original<typeof import('@/lib/constants')>(),
  get API_BASE_URL() { return config.apiBase; },
}));

const base = 'http://api.test/api';
const signinRedirect = vi.fn(() => Promise.resolve());
let requests: string[] = [];

const server = setupServer(
  http.get('*/api/onboarding', () => new HttpResponse('# Welcome aboard', {
    headers: { 'Content-Type': 'text/markdown' },
  })),
  http.get('*/api/users/me', () => HttpResponse.json({
    id: 4, name: 'Ada', email: '', enabled: true,
    createdAt: '2026-01-01T00:00:00Z', permissions: ['read'], homeNodeId: null,
  })),
);

beforeAll(() => {
  server.listen({ onUnhandledRequest: 'error' });
  server.events.on('request:start', ({ request }) => requests.push(request.url));
});
afterAll(() => server.close());
beforeEach(() => {
  requests = [];
  config.apiBase = base;
  session(false);
});
afterEach(() => {
  server.resetHandlers();
  vi.clearAllMocks();
});

function session(isAuthenticated: boolean) {
  vi.mocked(useAuth).mockReturnValue({
    mode: 'oidc',
    isAuthenticated,
    isLoading: false,
    user: isAuthenticated ? { access_token: 'token', profile: { name: 'Ada' } } : undefined,
    signinRedirect,
    signoutRedirect: vi.fn(),
    signinSilent: vi.fn(),
  } as unknown as ReturnType<typeof useAuth>);
}

function Location() {
  const navigate = useNavigate();
  return (
    <>
      <span data-testid="location">{useLocation().pathname}</span>
      <button type="button" onClick={() => navigate(-1)}>Back</button>
    </>
  );
}

function mount(...entries: string[]) {
  return render(
    <QueryClientProvider client={new QueryClient()}>
      <MemoryRouter initialEntries={entries.length ? entries : ['/']} initialIndex={Math.max(entries.length - 1, 0)}>
        <AppRoutes />
        <Location />
      </MemoryRouter>
    </QueryClientProvider>,
  );
}

const loginButton = () => screen.getByRole('button', { name: 'Login' });

describe('StartPage', () => {
  it('signed out shows the text and Login without starting a sign-in itself', async () => {
    mount();

    expect(await screen.findByRole('heading', { name: 'Welcome aboard' })).toBeInTheDocument();
    expect(loginButton()).toBeInTheDocument();
    expect(signinRedirect).not.toHaveBeenCalled();
  });

  it('forwards the post-logout address to the start page without signing in again', async () => {
    mount('/logout');

    expect(await screen.findByRole('heading', { name: 'Welcome aboard' })).toBeInTheDocument();
    expect(screen.getByTestId('location').textContent).toBe('/');
    expect(loginButton()).toBeInTheDocument();
    expect(signinRedirect).not.toHaveBeenCalled();
  });

  it('leaves no history entry for the post-logout address', async () => {
    mount('/before', '/logout');
    await screen.findByRole('heading', { name: 'Welcome aboard' });

    fireEvent.click(screen.getByRole('button', { name: 'Back' }));

    await vi.waitFor(() => expect(screen.getByTestId('location').textContent).toBe('/before'));
  });

  it("Login starts the session's sign-in", () => {
    mount();

    fireEvent.click(loginButton());

    expect(signinRedirect).toHaveBeenCalledTimes(1);
  });

  it('offers Login while the text is pending', async () => {
    server.use(http.get(`${base}/onboarding`, () => delay('infinite')));
    mount();

    expect(screen.getByRole('status')).toHaveTextContent('Loading the introduction');
    await vi.waitFor(() => expect(requests).toHaveLength(1));
    fireEvent.click(loginButton());
    expect(signinRedirect).toHaveBeenCalledTimes(1);
  });

  it('offers Login without text or error when no page is chosen, asking once', async () => {
    server.use(http.get(`${base}/onboarding`, () => new HttpResponse(null, { status: 404 })));
    mount();

    await vi.waitFor(() => expect(screen.queryByRole('status')).not.toBeInTheDocument());
    expect(requests).toEqual([`${base}/onboarding`]);
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
    expect(screen.queryByText(/Agents read this page/)).not.toBeInTheDocument();
    expect(loginButton()).toBeInTheDocument();
  });

  it.each([
    ['network error', () => HttpResponse.error()],
    ['server error', () => new HttpResponse(null, { status: 500 })],
  ])('offers Login and says so after a %s', async (_name, answer) => {
    server.use(http.get(`${base}/onboarding`, answer));
    mount();

    expect(await screen.findByRole('alert')).toHaveTextContent('The introduction could not be loaded.');
    expect(requests).toHaveLength(1);
    expect(loginButton()).toBeInTheDocument();
  });

  it('signed out requests only the onboarding page', async () => {
    mount();

    await screen.findByRole('heading', { name: 'Welcome aboard' });

    expect(requests).toEqual([`${base}/onboarding`]);
  });

  it('signed in shows the profile and does not request the page', async () => {
    session(true);
    mount();

    expect(await screen.findByRole('heading', { name: 'Hello, Ada.' })).toBeInTheDocument();
    expect(requests).toContain(`${base}/users/me`);
    expect(requests.filter((url) => url.endsWith('/onboarding'))).toEqual([]);
    expect(screen.queryByRole('button', { name: 'Login' })).not.toBeInTheDocument();
  });

  it.each([
    ['a relative', '/api', () => `${window.location.origin}/api/onboarding`],
    ['an absolute', base, () => `${base}/onboarding`],
  ])('shows the absolute agent address for %s API address', async (_name, apiBase, expected) => {
    config.apiBase = apiBase;
    mount();

    await screen.findByRole('heading', { name: 'Welcome aboard' });

    expect(screen.getByText(/Agents read this page at/).querySelector('code')?.textContent).toBe(expected());
  });
});
