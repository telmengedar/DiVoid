import { holdsJsonAnywhere, writtenOf, type JsonNode } from './jsonText';
import { PlainText } from './PlainText';

const MAXIMUM_INDENTS = 12;

/** A string, number or name as it was written, a text set apart from the rest.
 * @param node The value.
 */
export function WrittenValue({ node }: { node: Extract<JsonNode, { written: string }> }) {
  return node.kind === 'literal' ? (
    <code className="font-semibold wrap-anywhere">{node.written}</code>
  ) : (
    <code className="rounded bg-sky-100 px-1 text-sky-950 whitespace-break-spaces wrap-anywhere dark:bg-sky-900/40 dark:text-sky-100">
      <PlainText text={node.written} />
    </code>
  );
}

function JsonMark({ node }: { node: JsonNode }) {
  return holdsJsonAnywhere(node) && (
    <span className="block text-xs text-amber-800 dark:text-amber-300">
      This text is itself JSON; names doubled inside it are not found.
    </span>
  );
}

/** The name of a field, drawn unlike a value.
 * @param name The name with its escapes.
 */
export function FieldName({ name }: { name: string }) {
  return (
    <span className="font-medium text-muted-foreground wrap-anywhere whitespace-break-spaces">
      &quot;<PlainText text={name} />&quot;
    </span>
  );
}

/** A JSON value with one field or entry per line, written as it is sent.
 * @param node The value.
 * @param depth How many indents lie around it; past a limit the rest is written on one wrapping line.
 */
export function JsonValue({ node, depth = 0 }: { node: JsonNode; depth?: number }) {
  if (node.kind === 'object' || node.kind === 'array') {
    const lines = node.kind === 'object' ? node.members : node.entries.map((value) => ({ name: undefined, value }));
    if (lines.length === 0) return <code>{node.kind === 'object' ? '{}' : '[]'}</code>;
    if (depth >= MAXIMUM_INDENTS) {
      return (
        <>
          <code className="wrap-anywhere whitespace-break-spaces">
            <PlainText text={writtenOf(node)} />
          </code>
          <span className="block text-xs text-muted-foreground">Nested too deep for one line each; written as sent.</span>
          <JsonMark node={node} />
        </>
      );
    }
    return (
      <ul className="space-y-1 border-l border-border pl-2">
        {lines.map(({ name, value }, index) => (
          <li key={index}>
            {name === undefined ? <span className="text-muted-foreground">- </span> : <><FieldName name={name} />: </>}
            <JsonValue node={value} depth={depth + 1} />
          </li>
        ))}
      </ul>
    );
  }

  return (
    <>
      <WrittenValue node={node} />
      <JsonMark node={node} />
    </>
  );
}
