// @vitest-environment node
import { afterEach, describe, expect, it, vi } from 'vitest';
import viteConfig from '../../vite.config';
import { contentSecurityPolicy } from './contentSecurityPolicy';

const directives = (policy: string) =>
  Object.fromEntries(policy.split('; ').map((directive) => {
    const [name, ...sources] = directive.split(' ');
    return [name, sources.join(' ')];
  }));

afterEach(() => vi.unstubAllEnvs());

describe('contentSecurityPolicy', () => {
  it('lets only the app itself run scripts and reach the API and provider it was built with', () => {
    const policy = directives(contentSecurityPolicy({
      apiBaseUrl: 'https://api.example.test/api',
      authority: 'https://login.example.test/realms/x',
    }));

    expect(policy).toEqual({
      'default-src': "'self'",
      'script-src': "'self'",
      'style-src': "'self' 'unsafe-inline'",
      'img-src': '* data: blob:',
      'font-src': "'self' data:",
      'connect-src': "'self' https://api.example.test https://login.example.test",
      'frame-src': "'self' https://login.example.test",
      'object-src': "'none'",
      'base-uri': "'self'",
      'form-action': "'self'",
    });
  });

  it('adds nothing for an API path on the own origin and no provider', () => {
    const policy = directives(contentSecurityPolicy({ apiBaseUrl: '/api', authority: '' }));

    expect(policy['connect-src']).toBe("'self'");
    expect(policy['frame-src']).toBe("'self'");
  });

  it('is written into the built page ahead of everything, from the build variables', async () => {
    vi.stubEnv('VITE_API_BASE_URL', 'http://api.example.test:8080/api');
    vi.stubEnv('VITE_KEYCLOAK_AUTHORITY', 'http://login.example.test/realms/x');
    const config = await viteConfig({ mode: 'production', command: 'build' });
    const plugin = config.plugins
      ?.flat()
      .find((candidate) => candidate && 'name' in candidate && candidate.name === 'divoid-content-security-policy');
    if (!plugin || !('transformIndexHtml' in plugin) || typeof plugin.transformIndexHtml !== 'function') {
      throw new Error('The build has no policy plugin');
    }

    expect(plugin.apply).toBe('build');
    expect(Reflect.apply(plugin.transformIndexHtml, undefined, ['', { path: '/', filename: 'index.html' }])).toEqual([{
      tag: 'meta',
      attrs: {
        'http-equiv': 'Content-Security-Policy',
        content: contentSecurityPolicy({
          apiBaseUrl: 'http://api.example.test:8080/api',
          authority: 'http://login.example.test/realms/x',
        }),
      },
      injectTo: 'head-prepend',
    }]);
  });
});
