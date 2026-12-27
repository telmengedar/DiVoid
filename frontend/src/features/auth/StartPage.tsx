import { LogIn } from 'lucide-react';
import { MarkdownView } from '@/components/common/MarkdownView';
import { AppShell } from '@/components/layout';
import { API, API_BASE_URL } from '@/lib/constants';
import { useAuth } from './AppSession';
import { LandingPage } from './LandingPage';
import { useOnboardingPage } from './useOnboardingPage';

/** The site root: the profile for a session, otherwise the public introduction with a login. */
export function StartPage() {
  const auth = useAuth();

  if (auth.isAuthenticated) {
    return (
      <AppShell>
        <LandingPage />
      </AppShell>
    );
  }

  return <SignedOutStart onLogin={() => auth.signinRedirect()} />;
}

function SignedOutStart({ onLogin }: { onLogin: () => void }) {
  return (
    <main className="mx-auto max-w-3xl px-4 py-10">
      <header className="mb-8 flex items-center justify-between gap-4">
        <h1 className="text-2xl font-medium">DiVoid</h1>
        <button
          type="button"
          onClick={onLogin}
          className="inline-flex items-center gap-2 px-4 py-2 rounded-md bg-primary text-primary-foreground text-sm font-medium hover:opacity-90 transition-opacity"
        >
          <LogIn size={16} aria-hidden="true" />
          Login
        </button>
      </header>
      <Introduction />
    </main>
  );
}

function Introduction() {
  const page = useOnboardingPage();

  if (page.isPending) {
    return (
      <p role="status" className="text-sm text-muted-foreground">
        Loading the introduction…
      </p>
    );
  }

  if (page.isError) {
    return (
      <p role="alert" className="text-sm text-destructive">
        The introduction could not be loaded.
      </p>
    );
  }

  if (page.data === null) return null;

  const agentAddress = new URL(`${API_BASE_URL}${API.ONBOARDING}`, window.location.origin).href;

  return (
    <>
      <p className="mb-6 text-sm text-muted-foreground">
        Agents read this page at <code className="break-all">{agentAddress}</code>
      </p>
      <MarkdownView content={page.data} />
    </>
  );
}
