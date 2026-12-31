import { PlainText } from './PlainText';
import { readSqlText, type SqlPart } from './sqlText';

const LOOK: Record<SqlPart['kind'], string | undefined> = {
  code: undefined,
  value: 'rounded-sm box-decoration-clone bg-sky-200 text-sky-950 dark:bg-sky-700 dark:text-white',
  name: 'underline decoration-dotted decoration-2 underline-offset-4',
};

const MARKS: Partial<Record<string, string>> = {
  '\n': "after:content-['↵']",
  '\t': "after:content-['⇥']",
};

function Quoted({ text }: { text: string }) {
  return text.split(/([\n\t])/).map((piece, index) => {
    const mark = MARKS[piece];
    return (
      <span key={index}>
        {mark && <span aria-hidden="true" data-mark className={`select-none font-bold opacity-60 ${mark}`} />}
        <PlainText text={piece} />
      </span>
    );
  });
}

/** A whole query, wrapped and never shortened, with text values and quoted names set apart from query words.
 * @param query The query.
 */
export function QueryText({ query }: { query: string }) {
  return (
    <section aria-label="Query">
      <h2 className="mb-1 text-sm font-semibold">Query</h2>
      <pre className="rounded-md border border-border bg-muted p-3 text-sm whitespace-break-spaces wrap-anywhere [tab-size:2]">
        {readSqlText(query).map((part, index) => (
          <span key={index} data-sql={part.kind} className={LOOK[part.kind]}>
            {part.kind === 'code' ? <PlainText text={part.text} /> : <Quoted text={part.text} />}
          </span>
        ))}
      </pre>
      <p className="mt-1 text-xs text-muted-foreground">
        Shaded: a text value. Dotted underline: a quoted name. ↵ and ⇥ mark a line break and a tab inside them.
      </p>
    </section>
  );
}
