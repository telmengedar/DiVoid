/** A JSON value as it was written: strings, numbers and names keep their characters. */
export type JsonNode =
  | { kind: 'object'; members: { name: string; value: JsonNode }[] }
  | { kind: 'array'; entries: JsonNode[] }
  | { kind: 'string' | 'literal'; written: string };

const TOKEN = /"(?:[^"\\]|\\.)*"|[{}[\]:,]|[^\s{}[\]:,"]+/g;

/** Reads a JSON text without turning its values into JavaScript values.
 * @param text The JSON text.
 * @returns The value as written; the name of a member keeps its escapes and loses its quotes.
 * @throws SyntaxError when the text is not JSON.
 */
export function readJsonText(text: string): JsonNode {
  JSON.parse(text);
  const tokens: string[] = text.match(TOKEN) ?? [];
  let next = 0;

  function value(): JsonNode {
    const token = tokens[next++];
    if (token === '{') {
      const members: { name: string; value: JsonNode }[] = [];
      while (tokens[next] !== '}') {
        const name = tokens[next].slice(1, -1);
        next += 2;
        members.push({ name, value: value() });
        if (tokens[next] === ',') next++;
      }
      next++;
      return { kind: 'object', members };
    }
    if (token === '[') {
      const entries: JsonNode[] = [];
      while (tokens[next] !== ']') {
        entries.push(value());
        if (tokens[next] === ',') next++;
      }
      next++;
      return { kind: 'array', entries };
    }
    return { kind: token.startsWith('"') ? 'string' : 'literal', written: token };
  }

  return value();
}

/** Tells whether a written JSON string holds a JSON object or list as its text.
 * @param written The string with its quotes and escapes.
 */
export function holdsJson(written: string): boolean {
  try {
    const inner: unknown = JSON.parse(JSON.parse(written));
    return typeof inner === 'object' && inner !== null;
  } catch {
    return false;
  }
}
