import type { ApiKeyDetails, UserDetails } from '@/types/divoid';

/** What a listed key can currently be used for. */
export type ApiKeyState =
  | 'waiting for onboarding'
  | 'token expired'
  | 'ended'
  | 'switched off'
  | 'user disabled or missing'
  | 'valid';

/** A key joined with the name and state shown for it. */
export interface ApiKeyRow {
  key: ApiKeyDetails;
  /** Name and id of the owning user. */
  userLabel: string;
  state: ApiKeyState;
  isAdmin: boolean;
}

/** Reads a service time, taking one without a zone mark as UTC.
 * @param value Timestamp as the service wrote it.
 */
export function parseApiTime(value: string): Date {
  return new Date(/(Z|[+-]\d{2}:?\d{2})$/i.test(value) ? value : `${value}Z`);
}

/** Formats a service time in the reader's local time, or "never" when there is none.
 * @param value Timestamp as the service wrote it.
 */
export function formatApiTime(value: string | null | undefined): string {
  return value ? parseApiTime(value).toLocaleString() : 'never';
}

/** Names a user by name and id, since names can repeat.
 * @param user User to name.
 */
export function userLabelOf(user: UserDetails): string {
  return `${user.name} (id ${user.id})`;
}

function stateOf(key: ApiKeyDetails, user: UserDetails | undefined, now: number): ApiKeyState {
  if (key.enrollmentExpiresAt) {
    return parseApiTime(key.enrollmentExpiresAt).getTime() <= now ? 'token expired' : 'waiting for onboarding';
  }
  if (key.expiresAt && parseApiTime(key.expiresAt).getTime() <= now) return 'ended';
  if (!key.enabled) return 'switched off';
  return user?.enabled ? 'valid' : 'user disabled or missing';
}

/** Joins keys with their users, keeping the order of the key list.
 * @param keys Keys as listed by the service.
 * @param users All users as listed by the service.
 * @param now Moment in epoch milliseconds the states are judged at.
 */
export function toApiKeyRows(keys: ApiKeyDetails[], users: UserDetails[], now: number): ApiKeyRow[] {
  const byId = new Map(users.map((user) => [user.id, user]));
  return keys.map((key) => {
    const user = byId.get(key.userId);
    return {
      key,
      userLabel: user ? userLabelOf(user) : `Unknown user (${key.userId})`,
      state: stateOf(key, user, now),
      isAdmin: key.permissions.includes('admin'),
    };
  });
}

/** Whether ending this key leaves no valid key with admin rights.
 * @param row Key about to be ended.
 * @param rows All listed keys.
 */
export function isLastValidAdminKey(row: ApiKeyRow, rows: ApiKeyRow[]): boolean {
  const isValidAdmin = (candidate: ApiKeyRow) => candidate.isAdmin && candidate.state === 'valid';
  return isValidAdmin(row) && !rows.some((other) => other.key.id !== row.key.id && isValidAdmin(other));
}
