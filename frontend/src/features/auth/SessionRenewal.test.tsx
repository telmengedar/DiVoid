// @vitest-environment happy-dom
import { describe, it, expect, vi, beforeAll, beforeEach, afterEach, afterAll } from 'vitest';
import { useState } from 'react';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { http, HttpResponse, delay } from 'msw';
import { setupServer } from 'msw/node';
import { User, UserManager } from 'oidc-client-ts';

import { AuthProvider } from './AuthProvider';
import { ProtectedRoute } from './ProtectedRoute';
import { useApiClient } from '@/lib/useApiClient';
import { useAuth } from './AppSession';
import { API_BASE_URL, KEYCLOAK_AUTHORITY, KEYCLOAK_CLIENT_ID } from '@/lib/constants';

vi.mock('@/lib/constants', async (importOriginal) => ({
  ...(await importOriginal<typeof import('@/lib/constants')>()),
  API_BASE_URL: 'http://api.test/api',
  KEYCLOAK_AUTHORITY: 'http://idp.test/realm',
  KEYCLOAK_CLIENT_ID: 'DiVoid',
  OIDC_REDIRECT_URI: 'http://app.test/callback',
}));

const TOKEN_ENDPOINT = `${KEYCLOAK_AUTHORITY}/token`;

let sentTokens: (string | null)[] = [];

const server = setupServer(
  http.get(`${KEYCLOAK_AUTHORITY}/.well-known/openid-configuration`, () =>
    HttpResponse.json({
      issuer: KEYCLOAK_AUTHORITY,
      authorization_endpoint: `${KEYCLOAK_AUTHORITY}/auth`,
      token_endpoint: TOKEN_ENDPOINT,
      userinfo_endpoint: `${KEYCLOAK_AUTHORITY}/userinfo`,
    }),
  ),
  http.get(`${KEYCLOAK_AUTHORITY}/userinfo`, () => HttpResponse.json({ sub: 'u1' })),
  http.post(`${API_BASE_URL}/things`, ({ request }) => {
    const token = request.headers.get('Authorization');
    sentTokens.push(token);
    return token === 'Bearer renewed-token'
      ? HttpResponse.json({ secret: 'made-after-renewal' })
      : HttpResponse.json({ code: 'unauthorized', text: 'expired' }, { status: 401 });
  }),
);

const seededUser = new User({
  access_token: 'old-token',
  refresh_token: 'refresh-token',
  token_type: 'Bearer',
  expires_at: Math.floor(Date.now() / 1000) + 3600,
  profile: { sub: 'u1', iss: KEYCLOAK_AUTHORITY, aud: KEYCLOAK_CLIENT_ID, exp: 0, iat: 0 },
});

const redirect = vi.fn();

/** A browser navigation that has started and not yet left the page. */
const navigationUnderWay = () => new Promise<never>(() => {});

beforeAll(() => server.listen({ onUnhandledRequest: 'error' }));
beforeEach(() => {
  sentTokens = [];
  const getUser = UserManager.prototype.getUser;
  vi.spyOn(UserManager.prototype, 'getUser').mockImplementation(async function (this: UserManager) {
    await this.storeUser(seededUser);
    return getUser.call(this);
  });
  vi.spyOn(UserManager.prototype, 'signinRedirect').mockImplementation(() => {
    redirect();
    return navigationUnderWay();
  });
  vi.spyOn(UserManager.prototype, 'signoutRedirect').mockImplementation(navigationUnderWay);
});
afterEach(() => {
  server.resetHandlers();
  vi.clearAllMocks();
  vi.restoreAllMocks();
});
afterAll(() => server.close());

/** A guarded page holding state that exists only as long as the page stays mounted. */
function Page() {
  const auth = useAuth();
  const client = useApiClient();
  const [note, setNote] = useState('');
  const [result, setResult] = useState('');
  return (
    <>
      <label>
        Note
        <input value={note} onChange={(event) => setNote(event.target.value)} />
      </label>
      <button
        type="button"
        onClick={() => {
          client
            .post<{ secret: string }>('/things', {})
            .then((response) => setResult(response.secret))
            .catch(() => setResult('request failed'));
        }}
      >
        Create
      </button>
      <output>{result}</output>
      <button type="button" onClick={() => auth.signoutRedirect()}>
        Sign out
      </button>
      <button
        type="button"
        onClick={() => {
          if (auth.mode === 'oidc') void auth.removeUser();
        }}
      >
        Drop session
      </button>
    </>
  );
}

async function openPage() {
  const user = userEvent.setup();
  render(
    <MemoryRouter>
      <AuthProvider>
        <ProtectedRoute>
          <Page />
        </ProtectedRoute>
      </AuthProvider>
    </MemoryRouter>,
  );
  await user.type(await screen.findByLabelText('Note'), 'still here');
  return user;
}

async function openPageAndCreate() {
  const user = await openPage();
  await user.click(screen.getByRole('button', { name: 'Create' }));
  return user;
}

async function expectPageHidden() {
  expect(await screen.findByText('Loading…')).toBeInTheDocument();
  expect(screen.queryByLabelText('Note')).not.toBeInTheDocument();
}

describe('session renewal after a 401, behind the real route guard', () => {
  it('retries with the renewed token and keeps the open page', async () => {
    server.use(
      http.post(TOKEN_ENDPOINT, async () => {
        await delay(50);
        return HttpResponse.json({
          access_token: 'renewed-token',
          refresh_token: 'refresh-token-2',
          token_type: 'Bearer',
          expires_in: 3600,
        });
      }),
    );

    await openPageAndCreate();

    expect(await screen.findByText('made-after-renewal')).toBeInTheDocument();
    expect(sentTokens).toEqual(['Bearer old-token', 'Bearer renewed-token']);
    expect(screen.getByLabelText('Note')).toHaveValue('still here');
    expect(redirect).not.toHaveBeenCalled();
  });

  it('hides the page and goes to the login once when the renewal fails', async () => {
    server.use(
      http.post(TOKEN_ENDPOINT, async () => {
        await delay(50);
        return HttpResponse.json({ error: 'invalid_grant' }, { status: 400 });
      }),
    );

    await openPageAndCreate();

    await vi.waitFor(() => expect(redirect).toHaveBeenCalledTimes(1));
    expect(sentTokens).toEqual(['Bearer old-token', 'Bearer old-token']);
    await expectPageHidden();
  });

  it('hides the page while a sign-out is under way', async () => {
    const user = await openPage();

    await user.click(screen.getByRole('button', { name: 'Sign out' }));

    await expectPageHidden();
  });

  it('shows the loading state when the session is dropped during a renewal', async () => {
    let renewalStarted = false;
    server.use(
      http.post(TOKEN_ENDPOINT, async () => {
        renewalStarted = true;
        await delay('infinite');
        return HttpResponse.json({});
      }),
    );
    const user = await openPageAndCreate();
    await vi.waitFor(() => expect(renewalStarted).toBe(true));

    await user.click(screen.getByRole('button', { name: 'Drop session' }));

    await expectPageHidden();
  });
});
