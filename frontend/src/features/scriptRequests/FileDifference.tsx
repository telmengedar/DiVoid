import { useState } from 'react';
import type { ScriptDifferenceLine, ScriptFileDifference } from '@/types/divoid';
import { PlainText } from './PlainText';
import { runsOf } from './workflowFiles';

const UNFOLD_STEP = 200;

const CHANGES: Record<ScriptFileDifference['change'], string> = {
  Added: 'New file',
  Changed: 'Changed file',
  Deleted: 'Deleted file',
};

const LINES: Record<ScriptDifferenceLine['kind'], { sign: string; word: string; colour: string }> = {
  Same: { sign: ' ', word: '', colour: '' },
  Added: { sign: '+', word: 'Added: ', colour: 'bg-emerald-100 text-emerald-950 dark:bg-emerald-950 dark:text-emerald-100' },
  Removed: { sign: '−', word: 'Removed: ', colour: 'bg-red-100 text-red-950 dark:bg-red-950 dark:text-red-100' },
};

function Line({ line }: { line: ScriptDifferenceLine }) {
  const { sign, word, colour } = LINES[line.kind];
  return (
    <li className={`flex gap-2 px-2 ${colour}`}>
      <span aria-hidden="true" className="w-2 shrink-0 font-bold whitespace-pre select-none">
        {sign}
      </span>
      <span className="min-w-0 flex-1">
        {word && <span className="sr-only">{word}</span>}
        <span className="break-words whitespace-break-spaces">
          <PlainText text={line.text} nameBlanks />
        </span>
        {line.noNewline && <span className="block italic opacity-80">No newline at end of file</span>}
      </span>
    </li>
  );
}

function FoldedLines({ lines }: { lines: ScriptDifferenceLine[] }) {
  const [shown, setShown] = useState(0);
  const hidden = lines.length - shown;

  return (
    <>
      {lines.slice(0, shown).map((line, index) => <Line key={index} line={line} />)}
      {hidden > 0 && (
        <li className="border-y border-border bg-muted">
          <button
            type="button"
            onClick={() => setShown(shown + UNFOLD_STEP)}
            className="min-h-11 w-full px-2 font-sans text-sm underline"
          >
            {hidden > UNFOLD_STEP
              ? `Show ${UNFOLD_STEP} of ${hidden} unchanged lines`
              : `Show ${hidden} unchanged lines`}
          </button>
        </li>
      )}
    </>
  );
}

interface FileDifferenceProps {
  /** The file with every line of both of its texts. */
  file: ScriptFileDifference;
}

/** What one file changes, in one column: every added and removed line, the unchanged rest folded. */
export function FileDifference({ file }: FileDifferenceProps) {
  return (
    <section aria-label={`File ${file.path}`} className="overflow-hidden rounded-md border border-border">
      <h2 className="border-b border-border bg-muted px-2 py-2 text-sm break-words">
        <span className="font-semibold">{CHANGES[file.change]}</span>{' '}
        <span className="font-mono">
          <PlainText text={file.path} />
        </span>
      </h2>
      <ol className="font-mono text-xs leading-5">
        {runsOf(file.lines).map((run) =>
          run.folded ? (
            <FoldedLines key={run.start} lines={run.lines} />
          ) : (
            run.lines.map((line, index) => <Line key={run.start + index} line={line} />)
          ),
        )}
      </ol>
    </section>
  );
}
