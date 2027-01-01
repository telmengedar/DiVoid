import { z } from 'zod';
import { readJsonText, type JsonNode } from './jsonText';

const MAXIMUM_RUN_SECONDS = 600;

function lowerNames(value: unknown): unknown {
  if (typeof value !== 'object' || value === null || Array.isArray(value)) return value;
  return Object.fromEntries(Object.entries(value).map(([name, entry]) => [name.toLowerCase(), entry]));
}

const written = z.string().transform((text, context): JsonNode => {
  try {
    return readJsonText(text);
  } catch {
    context.addIssue({ code: 'custom', message: 'not JSON' });
    return z.NEVER;
  }
});

const names = z.array(z.string());

const condition = z.preprocess(lowerNames, z.strictObject({
  path: z.string(),
  field: names,
  expect: z.enum(['value', 'empty', 'missing', 'count']),
  value: written.optional(),
  oldvalue: z.boolean(),
}).refine((read) => (read.value !== undefined) === (read.expect === 'value' || read.expect === 'count')));

const shared = {
  method: z.string(),
  path: z.string(),
  title: z.string().optional(),
  keepsworking: z.boolean(),
  notes: names,
};

const step = z.preprocess(lowerNames, z.discriminatedUnion('form', [
  z.strictObject({ ...shared, form: z.literal('call'), body: written.optional(), conditions: z.array(condition) }),
  z.strictObject({ ...shared, form: z.literal('change'), field: names.min(1), old: written.optional(), new: written }),
]));

const parameter = z.preprocess(lowerNames, z.object({
  name: z.string(),
  repository: z.boolean().default(false),
  workflowfiles: z.boolean().default(false),
}));

const change = z.preprocess(lowerNames, z.strictObject({
  kind: z.enum(['insert', 'update', 'delete']),
  table: z.string().min(1),
  rows: z.int().positive(),
}));

const declaration = z.preprocess(lowerNames, z.object({
  kind: z.string().nullish(),
  parameters: z.array(parameter).default([]),
  target: z.preprocess(lowerNames, z.object({
    description: z.string().nullish(),
    address: z.string().nullish(),
    host: z.string().nullish(),
    port: z.number().nullish(),
    database: z.string().nullish(),
    user: z.string().nullish(),
    rights: z.string().nullish(),
  })).nullish(),
  timelimitseconds: z.number().default(0),
  maximumrows: z.number().default(0),
  maximumbytes: z.number().default(0),
  githubtoken: z.boolean().default(false),
  change: change.nullish(),
}));

const queriedDatabase = z.object({
  description: z.string().nullish(),
  host: z.string(),
  port: z.number(),
  database: z.string(),
  user: z.string(),
  rights: z.enum(['read', 'change']),
});

/** One condition of a call, with the names of its fields in lower case. */
export type ScriptStepCondition = z.output<typeof condition>;

/** A parameter as the declaration of a known script names it. */
export type ScriptParameter = z.output<typeof parameter>;

/** One step of a free change, with the names of its fields in lower case. */
export type ScriptStep = z.output<typeof step>;

/** What a changing query has to do to be committed. */
export type QueryChange = z.output<typeof change>;

/** What a request runs, as far as this page can show it. */
export type RequestContent =
  | { kind: 'script'; parameters: ScriptParameter[]; timeLimitSeconds: number; githubToken: boolean }
  | { kind: 'calls'; description?: string | null; address: string; steps: ScriptStep[] }
  | {
      kind: 'query';
      description?: string | null;
      host: string;
      port: number;
      database: string;
      user: string;
      timeLimitSeconds: number;
      maximumRows: number;
      maximumBytes: number;
      change?: QueryChange | null;
    }
  | { kind: 'unknown' };

/** A JSON Patch entry of a body which does something else than replace, with its parts as written. */
export interface OtherOperation {
  operation?: string;
  path?: string;
}

/** Finds the entries of a JSON Patch body whose value is not simply the new value.
 * @param method The method of the call.
 * @param body The body of the call; a list is a patch when the method is `PATCH` or an entry names an `op`.
 * @returns One per entry whose `op` is absent or not `replace`; names and `replace` are matched whatever their case.
 */
export function otherOperationsOf(method: string, body: JsonNode): OtherOperation[] {
  if (body.kind !== 'array') return [];
  if (method !== 'PATCH' && !body.entries.some((entry) => memberOf(entry, 'op'))) return [];

  return body.entries.flatMap((entry) => {
    const operation = memberOf(entry, 'op');
    if (operation?.kind === 'string' && /^"replace"$/i.test(operation.written)) return [];
    const path = memberOf(entry, 'path');
    return [{
      operation: operation && ('written' in operation ? operation.written : 'not a text'),
      path: path && 'written' in path ? path.written : undefined,
    }];
  });
}

function memberOf(node: JsonNode, name: string): JsonNode | undefined {
  return node.kind === 'object' ? node.members.find((member) => member.name.toLowerCase() === name)?.value : undefined;
}

/** Reads what a request runs from its frozen strings; anything not fully understood is `unknown`.
 * @param declarationText The frozen declaration as JSON text.
 * @param text The script, the query, or the steps of a free change as JSON text.
 */
export function readRequestContent(declarationText: string, text: string): RequestContent {
  const declared = declaration.safeParse(parsed(declarationText));
  if (!declared.success) return { kind: 'unknown' };

  const { kind, parameters, target, timelimitseconds, githubtoken } = declared.data;
  if (kind == null) {
    const isShorter = timelimitseconds > 0 && timelimitseconds < MAXIMUM_RUN_SECONDS;
    const timeLimit = isShorter ? timelimitseconds : MAXIMUM_RUN_SECONDS;
    return { kind: 'script', parameters, timeLimitSeconds: timeLimit, githubToken: githubtoken };
  }

  if (kind === 'postgres') {
    const queried = queriedDatabase.safeParse(target);
    if (!queried.success || (queried.data.rights === 'change') !== Boolean(declared.data.change)) {
      return { kind: 'unknown' };
    }
    const { description, host, port, database, user } = queried.data;
    return {
      kind: 'query',
      description,
      host,
      port,
      database,
      user,
      timeLimitSeconds: timelimitseconds,
      maximumRows: declared.data.maximumrows,
      maximumBytes: declared.data.maximumbytes,
      change: declared.data.change,
    };
  }

  const steps = z.array(step).min(1).safeParse(parsed(text));
  if (kind !== 'http' || target?.address == null || !steps.success) return { kind: 'unknown' };
  return { kind: 'calls', description: target.description, address: target.address, steps: steps.data };
}

function parsed(text: string): unknown {
  try {
    return JSON.parse(text);
  } catch {
    return undefined;
  }
}
