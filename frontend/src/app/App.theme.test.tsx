import { act, render } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { compileGlobals } from '@/test/compileGlobals';
import { App } from './App';

vi.mock('@/features/auth/AuthProvider', () => ({
  AuthProvider: ({ children }: { children: ReactNode }) => children,
}));
vi.mock('./routes', () => ({ AppRoutes: () => null }));

async function darkSelector() {
  const css = await compileGlobals(['dark:bg-card']);
  return /&:where\((.+)\) \{/.exec(css)?.[1] ?? 'no class selector in the compiled stylesheet';
}

async function renderApp(theme: 'light' | 'dark') {
  localStorage.setItem('theme', theme);
  render(<App />);
  await act(async () => {});
}

beforeEach(() => {
  vi.stubGlobal('matchMedia', () => ({
    matches: false,
    addListener: () => {},
    removeListener: () => {},
  }));
});

afterEach(() => {
  vi.unstubAllGlobals();
  localStorage.clear();
  document.documentElement.removeAttribute('class');
  document.documentElement.removeAttribute('data-theme');
  document.documentElement.removeAttribute('style');
});

describe('App theme and stylesheet', () => {
  it('marks <html> so that the dark: utilities apply in the dark theme', async () => {
    const selector = await darkSelector();

    await renderApp('dark');

    expect(document.documentElement.style.colorScheme).toBe('dark');
    expect(document.documentElement.matches(selector)).toBe(true);
  });

  it('leaves <html> unmatched by the dark: utilities in the light theme', async () => {
    const selector = await darkSelector();

    await renderApp('light');

    expect(document.documentElement.style.colorScheme).toBe('light');
    expect(document.documentElement.matches(selector)).toBe(false);
  });
});
