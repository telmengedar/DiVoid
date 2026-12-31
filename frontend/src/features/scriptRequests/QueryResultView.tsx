import { WrittenValue } from './JsonValue';
import { PlainText } from './PlainText';
import { readQueryResult, type QueryResult } from './queryResult';
import { TextBlock } from './RequestFields';

const CELL = 'border border-border p-1.5 text-left align-top';
const CELL_TEXT = 'w-max max-w-48 wrap-anywhere whitespace-break-spaces';

function Table({ columns, rows }: Required<Pick<QueryResult, 'columns' | 'rows'>>) {
  return (
    <div role="group" aria-label="Result table" tabIndex={0} className="overflow-x-auto">
      <table className="border-collapse text-xs">
        <thead>
          <tr>
            {columns.map((column, index) => (
              <th key={index} scope="col" className={`${CELL} bg-muted font-semibold`}>
                <div className={CELL_TEXT}>
                  <PlainText text={column} />
                </div>
              </th>
            ))}
          </tr>
        </thead>
        <tbody>
          {rows.map((row, index) => (
            <tr key={index}>
              {row.map((cell, place) => (
                <td key={place} className={CELL}>
                  <div className={CELL_TEXT}>
                    <WrittenValue node={cell} />
                  </div>
                </td>
              ))}
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}

/** The result of a query which succeeded, as a table which says when it is not complete.
 * @param output The output of the run.
 */
export function QueryResultView({ output }: { output: string }) {
  const result = readQueryResult(output);
  if (!result) return <TextBlock title="Output" text={output} />;

  const { columns, rows, cutAfter } = result;
  return (
    <section aria-label="Result" className="space-y-2">
      <h2 className="text-sm font-semibold">Result</h2>
      {cutAfter !== undefined && (
        <p className="rounded-md border-2 border-amber-600 p-2 text-sm font-semibold dark:border-amber-400">
          Not the whole result: cut after {cutAfter} rows.
          {!columns && ' Nothing of it could be kept.'}
        </p>
      )}
      {columns?.length === 0 && (
        <p className="text-sm">The result has no columns{rows.length > 0 && ', so its rows hold no values'}.</p>
      )}
      {columns && columns.length > 0 && <Table columns={columns} rows={rows} />}
      {columns && rows.length === 0 && cutAfter === undefined && (
        <p className="text-sm text-muted-foreground">No rows.</p>
      )}
    </section>
  );
}
