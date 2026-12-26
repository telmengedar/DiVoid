import { describe, it, expect, vi, afterEach } from 'vitest';
import { render, renderHook, screen } from '@testing-library/react';

async function load(configured: string) {
  vi.stubEnv('VITE_EXCLUDED_STATUSES', configured);
  vi.resetModules();
  const { useStatusExclusion } = await import('@/lib/useStatusExclusion');
  const { ObsoleteSwitch } = await import('./ObsoleteSwitch');
  return { useStatusExclusion, ObsoleteSwitch };
}

afterEach(() => vi.unstubAllEnvs());

describe('ObsoleteSwitch — configured statuses', () => {
  it.each([
    ['', ['obsolete']],
    [' retired , replaced,', ['retired', 'replaced']],
  ])('derives the exclusion and names it for the setting %j', async (configured, statuses) => {
    const { useStatusExclusion, ObsoleteSwitch } = await load(configured);
    const { result } = renderHook(() => useStatusExclusion());

    expect(result.current.excludeStatus).toEqual(statuses);

    render(
      <ObsoleteSwitch excludeStatus={result.current.excludeStatus} included={false} onIncludedChange={vi.fn()} />,
    );
    expect(screen.getByRole('checkbox', { name: `Include ${statuses.join(', ')}` })).toBeInTheDocument();
    expect(screen.getByRole('status')).toHaveTextContent(`Leaving out status: ${statuses.join(', ')}`);
  });

  it('shows no switch when the setting names no status', async () => {
    const { useStatusExclusion, ObsoleteSwitch } = await load(',');
    const { result } = renderHook(() => useStatusExclusion());

    expect(result.current.excludeStatus).toEqual([]);

    const { container } = render(
      <ObsoleteSwitch excludeStatus={result.current.excludeStatus} included={false} onIncludedChange={vi.fn()} />,
    );
    expect(container).toBeEmptyDOMElement();
  });
});
