import { useEffect } from 'react';
import { useNavigate } from 'react-router-dom';
import { useAuth } from '@/features/auth/AppSession';
import { ROUTES } from '@/lib/constants';
import { returnPathOf } from './returnPath';

/** The public address the identity provider returns to; goes on to the page the login started from, else to `/`. */
export function Callback() {
  const auth = useAuth();
  const navigate = useNavigate();

  useEffect(() => {
    if (!auth.isLoading && !auth.error) {
      navigate(returnPathOf(auth.user?.state) ?? ROUTES.HOME, { replace: true });
    }
  }, [auth.isLoading, auth.error, auth.user, navigate]);

  if (auth.error) {
    return (
      <div className="flex h-screen items-center justify-center">
        <div className="text-center">
          <p className="text-destructive font-medium mb-2">Authentication failed</p>
          <p className="text-muted-foreground text-sm">{auth.error.message}</p>
          <button
            className="mt-4 text-sm underline text-muted-foreground hover:text-foreground"
            onClick={() => auth.signinRedirect()}
          >
            Try again
          </button>
        </div>
      </div>
    );
  }

  return (
    <div className="flex h-screen items-center justify-center">
      <div className="text-muted-foreground text-sm">Signing in…</div>
    </div>
  );
}
