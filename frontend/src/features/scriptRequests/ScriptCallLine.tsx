import { PlainText } from './PlainText';
import type { ScriptParameter } from './requestContent';

const COMMIT_ID = /^[0-9a-f]{40}$/;
const SHOWN_COMMIT_LENGTH = 12;
const WORDS: Partial<Record<string, string>> = { commit: 'up to commit', target: 'into' };

function Value({ text }: { text: string }) {
  return (
    <span className="font-bold">
      <PlainText text={COMMIT_ID.test(text) ? text.slice(0, SHOWN_COMMIT_LENGTH) : text} />
    </span>
  );
}

interface ScriptCallLineProps {
  /** Name of the known script. */
  script: string;
  /** Values of the request by parameter name. */
  values: Record<string, string>;
  /** Parameters as the declaration names them; their order is the order of the line. */
  parameters: ScriptParameter[];
}

/** One line saying which script is asked for, on which repository and with which values. */
export function ScriptCallLine({ script, values, parameters }: ScriptCallLineProps) {
  const placeOf = (name: string) => parameters.findIndex((parameter) => parameter.name === name);
  const isRepository = (name: string) => parameters[placeOf(name)]?.repository ?? false;
  const ordered = Object.entries(values).sort(
    ([left], [right]) => Number(isRepository(right)) - Number(isRepository(left)) || placeOf(left) - placeOf(right),
  );

  return (
    <h1 className="text-lg leading-snug break-words">
      <span className="font-bold">
        <PlainText text={script} />
      </span>
      {ordered.map(([name, value]) => (
        <span key={name}>
          {' '}
          {isRepository(name) ? 'on' : (WORDS[name] ?? <PlainText text={name} />)} <Value text={value} />
        </span>
      ))}
    </h1>
  );
}
