/** Builds the sign-in redirect arguments that bring the login back to an in-app page.
 * @param pathname Path of the page.
 * @param search Its query string.
 */
export function returnState(pathname: string, search: string): { state: { returnTo: string } } {
  return { state: { returnTo: `${pathname}${search}` } };
}
