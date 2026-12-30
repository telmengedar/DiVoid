/** Reads the in-app path a login was started from, out of the state the identity provider round trip kept.
 * @param state Value handed to the sign-in redirect.
 */
export function returnPathOf(state: unknown): string | undefined {
  if (typeof state !== 'object' || state === null || !('returnTo' in state)) return undefined;
  const { returnTo } = state;
  return typeof returnTo === 'string' && returnTo.startsWith('/') && !returnTo.startsWith('//') ? returnTo : undefined;
}
