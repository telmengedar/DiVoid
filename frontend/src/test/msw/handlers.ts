/**
 * MSW request handlers for tests.
 *
 * These intercept fetch() calls at the network boundary and return
 * controlled fixtures, giving tests a stable API surface without
 * requiring a running backend.
 *
 * Add handlers as features are tested. Each feature's test file can
 * override individual handlers via server.use(...) for error cases.
 */

import { http, HttpResponse } from 'msw';
import type { Page, NodeDetails, PositionedNodeDetails } from '@/types/divoid';

export const BASE_URL = 'http://localhost:5007/api';

// ─── Fixtures ─────────────────────────────────────────────────────────────────

/** Fixture: the default authenticated user returned by /api/users/me. */
export const defaultUser = {
  id: 1,
  name: 'Toni',
  email: 'toni@mamgo.io',
  enabled: true,
  createdAt: '2026-01-01T00:00:00Z',
  permissions: ['read', 'write', 'admin'],
};

/** Fixture: a sample node. */
export const sampleNode: NodeDetails = {
  id: 42,
  type: 'documentation',
  name: 'Test Document',
  status: 'open',
  contentType: 'text/markdown; charset=utf-8',
  ownerId: 1,
  access: 'Read, Write',
};

/** Fixture: a page of nodes for listing endpoints. */
export const samplePage: Page<NodeDetails> = {
  result: [
    { id: 1, type: 'task', name: 'First task', status: 'open' },
    { id: 2, type: 'documentation', name: 'Some doc', status: null },
    { id: 3, type: 'project', name: 'DiVoid', status: null },
  ],
  total: 3,
};

/** Fixture: a page with similarity scores (semantic search results). */
export const semanticPage: Page<NodeDetails> = {
  result: [
    { id: 10, type: 'documentation', name: 'Auth notes', status: null, similarity: 0.92 },
    { id: 11, type: 'task', name: 'Fix token refresh', status: 'open', similarity: 0.75 },
  ],
  total: 2,
};

/** Answers a semantic search like the backend: one current and one obsolete node, filtered by `excludeStatus`. */
export function pageByExclusion(url: URL): Page<NodeDetails> {
  const all: NodeDetails[] = [
    { id: 20, type: 'documentation', name: 'Current notes', status: null, similarity: 0.9 },
    { id: 21, type: 'documentation', name: 'Replaced notes', status: 'obsolete', similarity: 0.8 },
  ];
  const excluded = url.searchParams.get('excludeStatus')?.split(',') ?? [];
  const result = all.filter((n) => n.status === null || !excluded.includes(n.status));
  return { result, total: result.length };
}

/** Fixture: positioned nodes for workspace viewport queries (includes inline links). */
export const viewportPage: Page<PositionedNodeDetails> = {
  result: [
    { id: 1, type: 'task',          name: 'First task', status: 'open', x: 100, y: 200, links: [2] },
    { id: 2, type: 'documentation', name: 'Some doc',   status: null,   x: -50, y: 80,  links: [1, 3] },
    { id: 3, type: 'project',       name: 'DiVoid',     status: null,   x: 300, y: 150, links: [2] },
  ],
  total: 3,
};

/**
 * Extended viewport fixture for filter tests (DiVoid #318).
 *
 * Adds:
 *  - A closed task (id=4) — hidden by default status filter.
 *  - An untyped node (id=5, type=null) — "group node" visible by default.
 */
export const viewportPageWithFilterFixtures: Page<PositionedNodeDetails> = {
  result: [
    { id: 1, type: 'task',          name: 'First task',   status: 'open',   x: 100, y: 200, links: [2] },
    { id: 2, type: 'documentation', name: 'Some doc',     status: null,     x: -50, y: 80,  links: [1, 3] },
    { id: 3, type: 'project',       name: 'DiVoid',       status: null,     x: 300, y: 150, links: [2] },
    { id: 4, type: 'task',          name: 'Closed task',  status: 'closed', x: 400, y: 200, links: [] },
    { id: 5, type: null as unknown as string, name: 'Group node', status: null, x: 500, y: 300, links: [] },
  ],
  total: 5,
};

/**
 * Fixture: type catalog for workspace type-filter live-fetch tests (DiVoid task #486).
 *
 * Includes `task` (a standard type) and `product` (a newly-discovered type that was
 * absent from the hardcoded ALL_NODE_TYPES list). One entry has no `type` field —
 * a structural group node (UNTYPED_VALUE). Tests assert both `task` and `product`
 * appear in the type filter after live data loads.
 */
export const typeCatalogPage = {
  result: [
    { id: 6,  type: 'task',          count: 208 },
    { id: 8,  type: 'documentation', count: 172 },
    { id: 15, type: 'session-log',   count: 36  },
    { id: 11, type: 'bug',           count: 24  },
    { id: 19, type: 'product',       count: 1   },
    // Structural group — no `type` field → maps to UNTYPED_VALUE:
    { id: 25, count: 1 },
  ],
  total: 6,
};


// ─── Handlers ─────────────────────────────────────────────────────────────────

export const handlers = [
  // Auth
  http.get(`${BASE_URL}/users/me`, () => HttpResponse.json(defaultUser)),

  // Node listing (bare) + bounds (workspace viewport)
  http.get(`${BASE_URL}/nodes`, ({ request }) => {
    const url = new URL(request.url);
    const query   = url.searchParams.get('query');
    const linkedto = url.searchParams.get('linkedto');
    const bounds  = url.searchParams.get('bounds');

    if (query)   return HttpResponse.json(semanticPage);
    if (linkedto) return HttpResponse.json(samplePage);
    if (bounds)  return HttpResponse.json(viewportPage);
    return HttpResponse.json(samplePage);
  }),

  // Node detail
  http.get(`${BASE_URL}/nodes/:id`, ({ params }) => {
    const id = parseInt(params.id as string, 10);
    if (id === 42) return HttpResponse.json(sampleNode);
    return HttpResponse.json({ code: 'notfound', text: `Node ${id} not found` }, { status: 404 });
  }),

  // Node content
  http.get(`${BASE_URL}/nodes/:id/content`, ({ params }) => {
    const id = parseInt(params.id as string, 10);
    if (id === 42) {
      return new HttpResponse('# Hello\n\nThis is **markdown** content.', {
        headers: { 'Content-Type': 'text/markdown; charset=utf-8' },
      });
    }
    return HttpResponse.json({ code: 'notfound', text: `Node ${id} not found` }, { status: 404 });
  }),
];
