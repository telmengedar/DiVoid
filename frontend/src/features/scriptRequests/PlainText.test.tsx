import { afterEach, describe, expect, it } from 'vitest';
import { cleanup, render } from '@testing-library/react';
import { PlainText } from './PlainText';

afterEach(cleanup);

const shown = (text: string) => render(<PlainText text={text} />).container.textContent;

describe('PlainText', () => {
  it.each([
    ['a control character', 'a\u001Bb', 'a[U+001B]b'],
    ['a format character which is not ignorable', 'a\uFFF9b', 'a[U+FFF9]b'],
    ['an ignorable character which is no format character', 'a\u3164b\u034Fc', 'a[U+3164]b[U+034F]c'],
    ['a carriage return without a line feed', 'a\rb\r', 'a[U+000D]b[U+000D]'],
    ['a variation selector after a letter or a digit', 'a\uFE0Fb1\uFE0E', 'a[U+FE0F]b1[U+FE0E]'],
    ['spaces other than the ordinary one', 'a\u00A0b\u3000c\u2800', 'a[U+00A0]b[U+3000]c[U+2800]'],
    ['line and paragraph separators', 'a\u2028b\u2029', 'a[U+2028]b[U+2029]'],
  ])('names %s', (_, text, expected) => {
    expect(shown(text)).toBe(expected);
  });

  it('names tabs and the blanks which end a line when asked to', () => {
    const { container } = render(<PlainText text={'a  b\tc  \r'} nameBlanks />);

    expect(container.textContent).toBe('a  b[U+0009]c[U+0020][U+0020][U+000D]');
  });

  it('takes time in proportion to the text for a long run of blanks inside a line', () => {
    const text = `a${' '.repeat(100_000)}b`;
    const start = performance.now();

    const { container } = render(<PlainText text={text} nameBlanks />);

    expect(container.textContent).toBe(text);
    expect(performance.now() - start).toBeLessThan(2_000);
  });

  it('leaves ordinary text, tabs, line ends and emoji as they are', () => {
    const text = 'a b\tc\nd\r\ne \u2764\uFE0F \u00A9\uFE0E 1\uFE0F\u20E3 #\uFE0F\u20E3 \u00E9';

    expect(shown(text)).toBe(text);
  });

  it('leaves the punctuation a free change may hold as it is', () => {
    const text = '\u00A7\u00AB\u00B0\u00BB\u2013\u2014\u2018\u2019\u201A\u201C\u201E\u2026\u2039\u203A\u20AC';

    expect(shown(text)).toBe(text);
  });
});
