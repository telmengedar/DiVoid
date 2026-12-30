import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter, Route, Routes, useLocation } from 'react-router-dom';
import { Callback } from './Callback';
import { ProtectedRoute } from './ProtectedRoute';
import { returnPathOf } from './returnPath';

const session = vi.hoisted(() => ({
  mode: 'oidc',
  isAuthenticated: false,
  isLoading: false,
  error: undefined,
  user: undefined as { state: unknown } | undefined,
  signinRedirect: vi.fn(() => Promise.resolve()),
}));

vi.mock('@/features/auth/AppSession', () => ({ useAuth: () => session }));

afterEach(() => {
  cleanup();
  vi.clearAllMocks();
  session.user = undefined;
});

function Location() {
  const { pathname, search } = useLocation();
  return <p data-testid="location">{`${pathname}${search}`}</p>;
}

function land(state: unknown) {
  session.user = { state };
  render(
    <MemoryRouter initialEntries={['/callback']}>
      <Routes>
        <Route path="/callback" element={<Callback />} />
        <Route path="*" element={<Location />} />
      </Routes>
    </MemoryRouter>,
  );
}

describe('login started from a deep link', () => {
  it('keeps the asked page in the state of the redirect', async () => {
    render(
      <MemoryRouter initialEntries={['/script-requests/7?from=teams']}>
        <ProtectedRoute>secret</ProtectedRoute>
      </MemoryRouter>,
    );

    await waitFor(() => expect(session.signinRedirect).toHaveBeenCalledWith({
      state: { returnTo: '/script-requests/7?from=teams' },
    }));
  });

  it('returns there after the provider round trip', async () => {
    land({ returnTo: '/script-requests/7' });

    expect(await screen.findByTestId('location')).toHaveTextContent('/script-requests/7');
  });

  it('goes to the start page without a kept path', async () => {
    land(undefined);

    expect(await screen.findByTestId('location')).toHaveTextContent(/^\/$/);
  });
});

describe('returnPathOf', () => {
  it.each([
    ['/script-requests/7', '/script-requests/7'],
    ['//elsewhere.example', undefined],
    ['https://elsewhere.example', undefined],
    [7, undefined],
  ])('reads %s as %s', (returnTo, expected) => {
    expect(returnPathOf({ returnTo })).toBe(expected);
  });

  it.each([undefined, null, 'text', {}])('reads nothing out of %s', (state) => {
    expect(returnPathOf(state)).toBeUndefined();
  });
});
