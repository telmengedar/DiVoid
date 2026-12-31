/** A piece of a query: query words, a text value or a quoted name. */
export interface SqlPart {
  kind: 'code' | 'value' | 'name';
  text: string;
}

const VALUES = [/[eE]'(?:[^'\\]|''|\\[\s\S])*'?/y, /(?:[uU]&|[bBxX])?'(?:[^']|'')*'?/y];
const CONTINUED = [/'(?:[^'\\]|''|\\[\s\S])*'?/y, /'(?:[^']|'')*'?/y];
const BREAK_BEFORE_QUOTE = /[ \t\r\f\v]*\n[ \t\n\r\f\v]*(?=')/y;
const NAME = /(?:[uU]&)?"(?:[^"]|"")*"?/y;
const DOLLAR_QUOTE = /\$(?:[A-Za-z_\u0080-\uFFFF][A-Za-z0-9_\u0080-\uFFFF]*)?\$/y;
const WORD = /[A-Za-z_\u0080-\uFFFF][A-Za-z0-9_$\u0080-\uFFFF]*/y;

function matchAt(pattern: RegExp, text: string, at: number): string | undefined {
  pattern.lastIndex = at;
  return pattern.exec(text)?.[0];
}

/** Splits a query into query words, text values and quoted names, as PostgreSQL delimits them.
 * @param query A query without comments, read with standard conforming strings.
 * @returns Parts which together are the query, character for character.
 */
export function readSqlText(query: string): SqlPart[] {
  const parts: SqlPart[] = [];
  let at = 0;

  function take(kind: SqlPart['kind'], text: string) {
    const last = parts[parts.length - 1];
    if (kind === 'code' && last?.kind === 'code') last.text += text;
    else parts.push({ kind, text });
    at += text.length;
  }

  function takeValue(): boolean {
    const form = VALUES.findIndex((pattern) => matchAt(pattern, query, at) !== undefined);
    if (form < 0) return false;
    take('value', matchAt(VALUES[form], query, at)!);
    let gap = matchAt(BREAK_BEFORE_QUOTE, query, at);
    while (gap !== undefined) {
      take('code', gap);
      take('value', matchAt(CONTINUED[form], query, at)!);
      gap = matchAt(BREAK_BEFORE_QUOTE, query, at);
    }
    return true;
  }

  while (at < query.length) {
    if (takeValue()) continue;
    const name = matchAt(NAME, query, at);
    const quote = matchAt(DOLLAR_QUOTE, query, at);
    if (name !== undefined) {
      take('name', name);
    } else if (quote !== undefined) {
      const end = query.indexOf(quote, at + quote.length);
      take('value', query.slice(at, end < 0 ? query.length : end + quote.length));
    } else {
      take('code', matchAt(WORD, query, at) ?? query[at]);
    }
  }
  return parts;
}
