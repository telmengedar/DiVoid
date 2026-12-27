import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { render, screen } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { MarkdownView } from './MarkdownView';

const guide = readFileSync(resolve(__dirname, '../../../../guides/getting-started.md'), 'utf8');

const hostile = [
  '<script>window.pwned = 1</script>',
  '',
  '<img src="x" onerror="window.pwned = 2">',
  '',
  'Some <b>raw bold</b> text.',
  '',
  '[script link](javascript:window.pwned=3) [data link](data:text/html,pwned) [web link](https://example.org/)',
  '',
  '![mail picture](mailto:someone@example.org) ![web picture](https://example.org/p.png)',
].join('\n');

describe('MarkdownView', () => {
  it('leaves a script tag, an event attribute, javascript: and data: links inert', () => {
    const { container } = render(<MarkdownView content={hostile} />);

    expect(screen.getByRole('link', { name: 'web link' })).toHaveAttribute('href', 'https://example.org/');
    expect(container).toHaveTextContent('Some raw bold text.');
    expect(container.querySelector('b')).toBeNull();
    expect(container.querySelector('img[src="x"]')).toBeNull();
    expect(container.querySelector('script')).toBeNull();
    expect(container.querySelector('[onerror]')).toBeNull();
    for (const label of ['script link', 'data link']) {
      expect(screen.getByText(label).getAttribute('href') ?? '').toBe('');
    }
  });

  it('drops a picture source outside http and https', () => {
    render(<MarkdownView content={hostile} />);

    expect(screen.getByRole('img', { name: 'web picture' })).toHaveAttribute('src', 'https://example.org/p.png');
    expect(screen.getByRole('img', { name: 'mail picture' })).not.toHaveAttribute('src');
  });

  it('renders GitHub tables', () => {
    render(<MarkdownView content={'| a | b |\n|---|---|\n| 1 | 2 |'} />);

    expect(screen.getByRole('table')).toBeInTheDocument();
  });

  it('shows every code block of the getting-started guide with exactly its source text', () => {
    const sources = Array.from(guide.matchAll(/^```[^\n]*\n([\s\S]*?)^```$/gm), (match) => match[1]);
    const { container } = render(<MarkdownView content={guide} />);
    const shown = Array.from(container.querySelectorAll('pre code'), (code) => code.textContent);

    expect(sources.length).toBeGreaterThan(0);
    expect(shown).toEqual(sources);
  });

  it('inverts the text colours with the app theme class', () => {
    render(<MarkdownView content="text" aria-label="Body" />);

    expect(screen.getByLabelText('Body')).toHaveClass('[.dark_&]:prose-invert');
  });

  it('adds the caller attributes and classes to the shared text style', () => {
    render(<MarkdownView content="text" className="px-4" aria-label="Body" />);

    expect(screen.getByLabelText('Body')).toHaveClass('prose', 'prose-sm', 'px-4');
  });
});
