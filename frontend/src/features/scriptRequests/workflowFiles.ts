import { z } from 'zod';
import type { ScriptDifferenceLine, ScriptFileDifference } from '@/types/divoid';

const CONTEXT_LINES = 3;

const files: z.ZodType<ScriptFileDifference[]> = z
  .array(
    z.object({
      path: z.string().min(1),
      change: z.enum(['Added', 'Changed', 'Deleted']),
      lines: z
        .array(
          z.object({
            kind: z.enum(['Same', 'Added', 'Removed']),
            text: z.string(),
            noNewline: z.boolean().default(false),
          }),
        )
        .min(1),
    }),
  )
  .min(1);

/** Reads the file differences of a request; null when they are absent or not of the expected shape.
 * @param value The `files` of the request as received.
 */
export function readWorkflowFiles(value: unknown): ScriptFileDifference[] | null {
  const read = files.safeParse(value);
  return read.success ? read.data : null;
}

/** A run of consecutive lines which is either shown at once or folded away. */
export interface LineRun {
  /** Position of its first line in the file. */
  start: number;
  folded: boolean;
  lines: ScriptDifferenceLine[];
}

/** Splits the lines of a file into the changes with their surroundings and the unchanged rest.
 * @param lines Every line of the difference.
 * @returns Runs in order; a single unchanged line is never folded.
 */
export function runsOf(lines: ScriptDifferenceLine[]): LineRun[] {
  const near = new Uint8Array(lines.length);
  lines.forEach((line, index) => {
    if (line.kind !== 'Same') near.fill(1, Math.max(0, index - CONTEXT_LINES), index + CONTEXT_LINES + 1);
  });

  const isFolded = (index: number) =>
    !near[index] && ((index > 0 && !near[index - 1]) || (index < lines.length - 1 && !near[index + 1]));

  const runs: LineRun[] = [];
  let start = 0;
  for (let end = 1; end <= lines.length; end += 1) {
    if (end < lines.length && isFolded(end) === isFolded(start)) continue;
    runs.push({ start, folded: isFolded(start), lines: lines.slice(start, end) });
    start = end;
  }
  return runs;
}
