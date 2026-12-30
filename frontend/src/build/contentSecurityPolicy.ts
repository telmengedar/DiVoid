import type { Plugin } from 'vite';

/** The addresses an installation builds the web app with. */
export interface AppAddresses {
  /** Base address of the API, absolute or a path on the app's own origin. */
  apiBaseUrl?: string;
  /** Issuer address of the identity provider, empty without one. */
  authority?: string;
}

function originOf(address: string | undefined): string[] {
  return address && /^https?:\/\//i.test(address) ? [new URL(address).origin] : [];
}

/** Writes the browser rule that lets only the app's own code run.
 * @param addresses Where this installation's API and identity provider are.
 */
export function contentSecurityPolicy({ apiBaseUrl, authority }: AppAddresses): string {
  const provider = originOf(authority);
  const connect = [...new Set(["'self'", ...originOf(apiBaseUrl), ...provider])];
  return [
    "default-src 'self'",
    "script-src 'self'",
    "style-src 'self' 'unsafe-inline'",
    'img-src * data: blob:',
    "font-src 'self' data:",
    `connect-src ${connect.join(' ')}`,
    `frame-src ${["'self'", ...provider].join(' ')}`,
    "object-src 'none'",
    "base-uri 'self'",
    "form-action 'self'",
  ].join('; ');
}

/** Puts the rule into the built page ahead of every script, whatever serves it; framing is left to server headers.
 * @param addresses Where this installation's API and identity provider are.
 */
export function contentSecurityPolicyPlugin(addresses: AppAddresses): Plugin {
  return {
    name: 'divoid-content-security-policy',
    apply: 'build',
    transformIndexHtml: () => [
      {
        tag: 'meta',
        attrs: { 'http-equiv': 'Content-Security-Policy', content: contentSecurityPolicy(addresses) },
        injectTo: 'head-prepend',
      },
    ],
  };
}
