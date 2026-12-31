import { readJsonText, type JsonNode } from './jsonText';

const CUT = /^cut after (\d+) rows$/;

/** One value of a result row as it was written; only texts carry quotes. */
export type QueryCell = Extract<JsonNode, { written: string }>;

/** The result of a query as far as it was kept. */
export interface QueryResult {
  /** Column names with their escapes; empty when not even they were kept. */
  columns: string[];
  /** One entry per row, holding one value per column. */
  rows: QueryCell[][];
  /** The number of rows after which the result was cut, absent when it is whole. */
  cutAfter?: string;
}

function cellsOf(line: string): QueryCell[] {
  const node = readJsonText(line);
  if (node.kind !== 'array') throw new SyntaxError('not a list');
  return node.entries.map((entry) => {
    if (entry.kind === 'object' || entry.kind === 'array') throw new SyntaxError('not a value');
    return entry;
  });
}

/** Reads the output of a query which succeeded: column names, one line per row, and where it was cut.
 * @param output The output.
 * @returns Nothing when the output is not of that form.
 */
export function readQueryResult(output: string): QueryResult | null {
  const lines = output.split('\n');
  const cutAfter = CUT.exec(lines[lines.length - 1])?.[1];
  if (cutAfter !== undefined) lines.pop();

  try {
    const [header, ...rows] = lines.map(cellsOf);
    return { columns: (header ?? []).map((name) => name.written.slice(1, -1)), rows, cutAfter };
  } catch {
    return null;
  }
}
