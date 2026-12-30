import { FieldName, JsonValue } from './JsonValue';
import { PlainText } from './PlainText';
import { otherOperationsOf, type ScriptStep, type ScriptStepCondition } from './requestContent';

function writtenName(name: string): string {
  return JSON.stringify(name).slice(1, -1);
}

function Field({ field }: { field: string[] }) {
  return field.map((name, index) => (
    <span key={index}>
      {index > 0 && ' › '}
      <FieldName name={writtenName(name)} />
    </span>
  ));
}

function Expectation({ condition }: { condition: ScriptStepCondition }) {
  const { expect, field, value } = condition;
  if (expect === 'count') {
    return (
      <>
        {field.length === 0 ? 'the answer' : <>the list <Field field={field} /></>} has {value && <JsonValue node={value} />} entries
      </>
    );
  }

  return (
    <>
      <Field field={field} />{' '}
      {expect === 'missing' && 'is missing'}
      {expect === 'empty' && 'is there and empty (null)'}
      {expect === 'value' && value && <>is <JsonValue node={value} /></>}
    </>
  );
}

function Condition({ label, condition }: { label: string; condition: ScriptStepCondition }) {
  return (
    <div>
      <span className="font-semibold">{label}:</span> <Expectation condition={condition} />
      <span className="block text-xs text-muted-foreground break-words">
        read from <PlainText text={condition.path} />
      </span>
    </div>
  );
}

function CallContent({ step }: { step: Extract<ScriptStep, { form: 'call' }> }) {
  const old = step.conditions.filter((condition) => condition.oldvalue);
  const others = step.conditions.filter((condition) => !condition.oldvalue);

  return (
    <>
      {old.length === 0 && <p className="font-semibold text-amber-800 dark:text-amber-300">Old value is not checked</p>}
      {old.map((condition, index) => <Condition key={index} label="Old value" condition={condition} />)}
      {old.length > 0 && (
        <p className="text-amber-800 dark:text-amber-300">
          Only the old values named here are checked. Anything else this call writes is not checked.
        </p>
      )}
      {others.map((condition, index) => <Condition key={index} label="Other condition" condition={condition} />)}
      {step.body && otherOperationsOf(step.method, step.body).map(({ operation, path }, index) => (
        <p key={index} className="rounded border border-amber-600 p-2 font-semibold break-words whitespace-break-spaces text-amber-800 dark:border-amber-400 dark:text-amber-300">
          <PlainText text={`${operation ? `Operation ${operation}` : 'No operation'}${path ? ` on ${path}` : ''}, not a replacement: the value in the body is not the new value.`} />
        </p>
      ))}
      {step.body ? (
        <div>
          <span className="font-semibold">Body:</span> <JsonValue node={step.body} />
        </div>
      ) : (
        <p>No body</p>
      )}
    </>
  );
}

function ChangeContent({ step }: { step: Extract<ScriptStep, { form: 'change' }> }) {
  return (
    <>
      <div>
        <span className="font-semibold">Field:</span> <Field field={step.field} />
      </div>
      <div>
        <span className="font-semibold">Old value:</span>{' '}
        {step.old ? <JsonValue node={step.old} /> : 'missing (the field is not there)'}
      </div>
      <div>
        <span className="font-semibold">New value:</span> <JsonValue node={step.new} />
      </div>
      <p className="text-muted-foreground">The rest of the record is sent back as read.</p>
    </>
  );
}

/** One step of a free change with everything that is sent and checked.
 * @param step The step.
 * @param number Its place, counted from one.
 */
export function StepCard({ step, number }: { step: ScriptStep; number: number }) {
  const request = `${step.method} ${step.path}`;

  return (
    <li>
      <section aria-label={`Step ${number}`} className="space-y-2 rounded-md border border-border p-3 text-sm">
        <div>
          <h2 className="font-semibold break-words">
            {number}. <PlainText text={step.title ?? request} />
          </h2>
          {step.title && (
            <p className="text-xs text-muted-foreground break-words">
              <PlainText text={request} />
            </p>
          )}
        </div>
        {step.form === 'call' ? <CallContent step={step} /> : <ChangeContent step={step} />}
        {step.keepsworking && <p className="font-semibold">Keeps working until changed again</p>}
        {step.notes.map((note, index) => (
          <p key={index} className="font-semibold">
            <PlainText text={note} />
          </p>
        ))}
      </section>
    </li>
  );
}
