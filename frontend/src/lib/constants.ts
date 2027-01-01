/**
 * Application constants derived from Vite environment variables.
 *
 * All VITE_* vars are baked into the bundle at build time. The getEnv
 * helper returns an empty string in test environments so tests can
 * mock this module without errors at module evaluation time.
 * Tests that exercise code paths depending on these values should mock
 * this module via vi.mock('@/lib/constants', ...).
 */

function getEnv(name: string): string {
  // During Vitest runs, import.meta.env may not have the VITE_* vars.
  // Tests that need real values should mock this module.
  return (import.meta.env[name as keyof ImportMetaEnv] as string) ?? '';
}

/** Keycloak OIDC authority (issuer URL). */
export const KEYCLOAK_AUTHORITY = getEnv('VITE_KEYCLOAK_AUTHORITY');

/** Keycloak public client ID for this SPA. */
export const KEYCLOAK_CLIENT_ID = getEnv('VITE_KEYCLOAK_CLIENT_ID');

/** DiVoid backend API base URL (no trailing slash). */
export const API_BASE_URL = getEnv('VITE_API_BASE_URL');

/** OIDC redirect URI (must match Keycloak client config). */
export const OIDC_REDIRECT_URI = getEnv('VITE_OIDC_REDIRECT_URI');

/** OIDC post-logout redirect URI (must match Keycloak client config). */
export const OIDC_POST_LOGOUT_REDIRECT_URI = getEnv('VITE_OIDC_POST_LOGOUT_REDIRECT_URI');

/** Name of the group node that holds a project's tasks; build variable `VITE_TASKS_GROUP_NAME`. */
export const TASKS_GROUP_NAME = getEnv('VITE_TASKS_GROUP_NAME') || 'Tasks';

/** Application routes */
export const ROUTES = {
  HOME: '/',
  CALLBACK: '/callback',
  /** Where the identity provider returns after sign-out; forwards to the start page. */
  LOGOUT: '/logout',
  // Future routes (PRs 2–5) — listed here so they can be referenced in nav stubs
  SEARCH: '/search',
  NODE_DETAIL: (id: number) => `/nodes/${id}`,
  WORKSPACE: '/workspace',
  /** Administration of API keys. */
  API_KEYS: '/api-keys',
  TASKS: '/tasks',
  /** Requests to run a script, waiting and finished. */
  SCRIPT_REQUESTS: '/script-requests',
  /** One script request; the backend returns this path when a request is created. */
  SCRIPT_REQUEST: (id: number) => `/script-requests/${id}`,
  /** Task drill-down: org list → project list → task list */
  TASKS_ORG: (orgId: number) => `/tasks/orgs/${orgId}`,
  TASKS_PROJECT: (projectId: number) => `/tasks/projects/${projectId}`,
  /** @deprecated Use TASKS_ORG / TASKS_PROJECT for the drill-down flow. */
  PROJECT_TASKS: (projectId: number) => `/tasks/${projectId}`,
  /** Wiki entry point — redirects to home node or first node. */
  WIKI: '/wiki',
  /** Wiki drill-down: view and browse a specific node as wiki article. */
  WIKI_NODE: (id: number) => `/wiki/${id}`,
} as const;

/** DiVoid API endpoint paths (relative to API_BASE_URL). */
export const API = {
  USERS: {
    ME: '/users/me',
    LIST: '/users',
    DETAIL: (id: number) => `/users/${id}`,
  },
  API_KEYS: {
    LIST: '/apikeys',
    DETAIL: (id: number) => `/apikeys/${id}`,
  },
  NODES: {
    LIST: '/nodes',
    DETAIL: (id: number) => `/nodes/${id}`,
    CONTENT: (id: number) => `/nodes/${id}/content`,
    LINKS: (id: number) => `/nodes/${id}/links`,
    UNLINK: (sourceId: number, targetId: number) =>
      `/nodes/${sourceId}/links/${targetId}`,
    /** GET /api/nodes/links?ids=... — adjacency endpoint (PR 4b). */
    ADJACENCY: '/nodes/links',
  },
  SCRIPT_REQUESTS: {
    LIST: '/script-requests',
    DETAIL: (id: number) => `/script-requests/${id}`,
    APPROVAL: (id: number) => `/script-requests/${id}/approval`,
    REFUSAL: (id: number) => `/script-requests/${id}/refusal`,
    OUTPUT: (id: number) => `/script-requests/${id}/output`,
  },
  HEALTH: '/health',
  /** Public onboarding markdown, readable without a session. */
  ONBOARDING: '/onboarding',
  /** GET /api/types — live node-type catalog (task #485 / #486). */
  TYPES: '/types',
} as const;
