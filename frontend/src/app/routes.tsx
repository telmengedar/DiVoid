/**
 * Route tree for the DiVoid SPA.
 *
 * PR 1 routes: /, /callback, /logout
 * PR 2 routes: /search, /nodes/:id
 * PR 4 routes: /workspace (stub)
 * PR 5 step 1 routes: /tasks, /tasks/orgs/:orgId, /tasks/projects/:projectId
 *
 * Auth-gated routes are wrapped in ProtectedRoute.
 * Public routes (/, /callback, /logout) are never gated; / chooses its content by session.
 *
 * LocationTracker: a side-effect-only component that writes the previous in-app
 * location to sessionStorage('divoid.lastLocation') on every navigation.
 * NodeDetailPage reads this key for its back button (bug #388).
 */

import { lazy, Suspense } from 'react';
import { Routes, Route, Navigate } from 'react-router-dom';
import { LocationTracker } from './LocationTracker';
import { ProtectedRoute } from '@/features/auth/ProtectedRoute';
import { Callback } from '@/features/auth/Callback';
import { StartPage } from '@/features/auth/StartPage';
import { AppShell } from '@/components/layout';
import { ROUTES } from '@/lib/constants';

// Lazy-loaded placeholder routes — real implementation in later PRs.
const WorkspacePage = lazy(() =>
  import('@/features/workspace/WorkspacePage').then((m) => ({ default: m.WorkspacePage })),
);
const TasksPage = lazy(() =>
  import('@/features/tasks/TasksPage').then((m) => ({ default: m.TasksPage })),
);

const ApiKeysPage = lazy(() =>
  import('@/features/apiKeys/ApiKeysPage').then((m) => ({ default: m.ApiKeysPage })),
);

const ScriptRequestsPage = lazy(() =>
  import('@/features/scriptRequests/ScriptRequestsPage').then((m) => ({ default: m.ScriptRequestsPage })),
);
const ScriptRequestPage = lazy(() =>
  import('@/features/scriptRequests/ScriptRequestPage').then((m) => ({ default: m.ScriptRequestPage })),
);

// Wiki W1 routes (task #413).
const WikiPage = lazy(() =>
  import('@/features/wiki/WikiPage').then((m) => ({ default: m.WikiPage })),
);
const WikiLayout = lazy(() =>
  import('@/features/wiki/WikiLayout').then((m) => ({ default: m.WikiLayout })),
);

// PR 2 routes — search + node detail.
const SearchPage = lazy(() =>
  import('@/features/nodes/SearchPage').then((m) => ({ default: m.SearchPage })),
);
const NodeDetailPage = lazy(() =>
  import('@/features/nodes/NodeDetailPage').then((m) => ({ default: m.NodeDetailPage })),
);

function RouteLoadingFallback() {
  return (
    <div className="flex h-full items-center justify-center">
      <div className="text-muted-foreground text-sm">Loading…</div>
    </div>
  );
}


export function AppRoutes() {
  return (
    <Suspense fallback={<RouteLoadingFallback />}>
      <LocationTracker />
      <Routes>
        {/* ── Public routes (no auth required) ── */}
        <Route path={ROUTES.HOME} element={<StartPage />} />
        <Route path={ROUTES.CALLBACK} element={<Callback />} />
        <Route path={ROUTES.LOGOUT} element={<Navigate to={ROUTES.HOME} replace />} />

        {/* ── Auth-gated routes (wrapped in AppShell) ── */}
        {/* PR 2 — search and node detail */}
        <Route
          path={ROUTES.SEARCH}
          element={
            <ProtectedRoute>
              <AppShell>
                <SearchPage />
              </AppShell>
            </ProtectedRoute>
          }
        />
        <Route
          path="/nodes/:id"
          element={
            <ProtectedRoute>
              <AppShell>
                <NodeDetailPage />
              </AppShell>
            </ProtectedRoute>
          }
        />

        {/* PR 4 — workspace (stub) */}
        <Route
          path={ROUTES.WORKSPACE}
          element={
            <ProtectedRoute>
              <AppShell>
                <WorkspacePage />
              </AppShell>
            </ProtectedRoute>
          }
        />

        <Route
          path={ROUTES.API_KEYS}
          element={
            <ProtectedRoute>
              <AppShell>
                <ApiKeysPage />
              </AppShell>
            </ProtectedRoute>
          }
        />

        <Route
          path={ROUTES.SCRIPT_REQUESTS}
          element={
            <ProtectedRoute>
              <AppShell>
                <ScriptRequestsPage />
              </AppShell>
            </ProtectedRoute>
          }
        />
        <Route
          path={`${ROUTES.SCRIPT_REQUESTS}/:id`}
          element={
            <ProtectedRoute>
              <AppShell>
                <ScriptRequestPage />
              </AppShell>
            </ProtectedRoute>
          }
        />

        {/* PR 5 — inline org + project pill rows (DiVoid task #391) */}
        {/* /tasks — empty-state landing with pill rows */}
        <Route
          path={ROUTES.TASKS}
          element={
            <ProtectedRoute>
              <AppShell>
                <TasksPage />
              </AppShell>
            </ProtectedRoute>
          }
        />
        {/* /tasks/orgs/:orgId — legacy drill-down URL; redirect to /tasks */}
        <Route
          path="/tasks/orgs/:orgId"
          element={<Navigate to="/tasks" replace />}
        />
        {/* /tasks/projects/:projectId — canonical task list URL */}
        <Route
          path="/tasks/projects/:projectId"
          element={
            <ProtectedRoute>
              <AppShell>
                <TasksPage />
              </AppShell>
            </ProtectedRoute>
          }
        />

        {/* Wiki W1 (task #413) — read-only wiki surface */}
        {/* /wiki — entry redirect (home node or first node) */}
        <Route
          path={ROUTES.WIKI}
          element={
            <ProtectedRoute>
              <AppShell>
                <WikiPage />
              </AppShell>
            </ProtectedRoute>
          }
        />
        {/* /wiki/:id — three-column wiki article view */}
        <Route
          path="/wiki/:id"
          element={
            <ProtectedRoute>
              <AppShell>
                <WikiLayout />
              </AppShell>
            </ProtectedRoute>
          }
        />
      </Routes>
    </Suspense>
  );
}
