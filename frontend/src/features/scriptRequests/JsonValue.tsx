import { holdsJson, type JsonNode } from './jsonText';
import { PlainText } from './PlainText';

/** The name of a field, drawn unlike a value.
 * @param name The name with its escapes.
 */
export function FieldName({ name }: { name: string }) {
  return (
    <span className="font-medium text-muted-foreground break-all whitespace-pre-wrap">
      <PlainText text={name} />
    </span>
  );
}

/** A JSON value with one field or entry per line, written as it is sent.
 * @param node The value.
 */
export function JsonValue({ node }: { node: JsonNode }) {
  if (node.kind === 'object' || node.kind === 'array') {
    const lines = node.kind === 'object' ? node.members : node.entries.map((value) => ({ name: undefined, value }));
    if (lines.length === 0) return <code>{node.kind === 'object' ? '{}' : '[]'}</code>;
    return (
      <ul className="space-y-1 border-l border-border pl-2">
        {lines.map(({ name, value }, index) => (
          <li key={index}>
            {name === undefined ? <span className="text-muted-foreground">- </span> : <><FieldName name={name} />: </>}
            <JsonValue node={value} />
          </li>
        ))}
      </ul>
    );
  }

  if (node.kind === 'literal') {
    return <code className="font-semibold break-all">{node.written}</code>;
  }

  return (
    <>
      <code className="rounded bg-sky-100 px-1 text-sky-950 whitespace-pre-wrap break-all dark:bg-sky-900/40 dark:text-sky-100">
        <PlainText text={node.written} />
      </code>
      {holdsJson(node.written) && (
        <span className="block text-xs text-amber-800 dark:text-amber-300">
          This text is itself JSON; names doubled inside it are not found.
        </span>
      )}
    </>
  );
}
