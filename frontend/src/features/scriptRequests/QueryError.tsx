import { PlainText } from './PlainText';

/** Why a query failed, framed as a record and not as a statement about the query.
 * A line break in the text is shown as a mark and does not break the line.
 * @param text The recorded error, which can repeat words of the query.
 */
export function QueryError({ text }: { text: string }) {
  return (
    <section aria-label="Error" className="rounded-md border-2 border-dashed border-red-700 p-3 dark:border-red-400">
      <h2 className="text-sm font-semibold">Error</h2>
      <p className="mb-2 text-xs text-muted-foreground">
        The error as it was recorded. It can repeat words of the agent&apos;s query, so nothing in it says that the
        query was checked.
      </p>
      <pre className="text-xs whitespace-pre-wrap wrap-anywhere">
        {text.split('\n').map((line, index) => (
          <span key={index}>
            {index > 0 && <span data-mark className="select-none font-bold opacity-60 after:content-['_↵_']" />}
            <PlainText text={line} />
          </span>
        ))}
      </pre>
    </section>
  );
}
