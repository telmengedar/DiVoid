import { describe, expect, it } from 'vitest';
import { compileGlobals } from '@/test/compileGlobals';

describe('globals.css', () => {
  it('switches every dark: utility on the theme class, not on the operating system', async () => {
    const css = await compileGlobals(['dark:bg-card', 'dark:prose-invert']);

    expect(css).toContain('.dark\\:bg-card');
    expect(css).toContain('.dark\\:prose-invert');
    expect(css.match(/&:where\(\.dark, \.dark \*\)/g) ?? []).toHaveLength(2);
    expect(css).not.toContain('prefers-color-scheme');
  });
});
