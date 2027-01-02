import { describe, it, expect, vi, beforeAll, afterEach, afterAll, beforeEach } from 'vitest';
import { render, waitFor, act } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { http, HttpResponse } from 'msw';
import { setupServer } from 'msw/node';
import type { OnNodeDrag, OnNodesChange, Viewport } from '@xyflow/react';
import { BASE_URL } from '@/test/msw/handlers';
import { WorkspaceCanvas } from './WorkspaceCanvas';
import type { WorkspaceNode } from './NodeCardRenderer';

interface FlowProps {
  nodes: WorkspaceNode[];
  onNodesChange: OnNodesChange<WorkspaceNode>;
  onNodeDragStop: OnNodeDrag<WorkspaceNode>;
  onViewportChange: (viewport: Viewport) => void;
}

const { flow } = vi.hoisted(() => ({ flow: { current: null as unknown } }));

function flowProps(): FlowProps {
  return flow.current as FlowProps;
}

vi.mock('@xyflow/react', async (importOriginal) => {
  const actual = await importOriginal<typeof import('@xyflow/react')>();
  return {
    ...actual,
    ReactFlow: (props: Record<string, unknown>) => {
      flow.current = props;
      return <div data-testid="mock-reactflow" />;
    },
    Background: () => null,
    Controls: () => null,
    MiniMap: () => null,
  };
});

vi.mock('@/features/auth/AppSession', () => ({
  useAuth: vi.fn(() => ({
    isAuthenticated: true,
    user: { access_token: 'test-token' },
    signinRedirect: vi.fn(),
    signinSilent: vi.fn().mockResolvedValue(undefined),
  })),
}));

vi.mock('@/lib/constants', async (importOriginal) => {
  const actual = await importOriginal<typeof import('@/lib/constants')>();
  const { BASE_URL: url } = await import('@/test/msw/handlers');
  return { ...actual, API_BASE_URL: url };
});

vi.mock('sonner', () => ({
  toast: { error: vi.fn(), success: vi.fn(), info: vi.fn(), warning: vi.fn() },
}));

/** One held answer of the fake backend. */
interface Gate {
  release: () => void;
  held: Promise<void>;
}

function gate(): Gate {
  let release = () => {};
  const held = new Promise<void>((resolve) => { release = resolve; });
  return { release, held };
}

let storedPosition = { x: 10, y: 20 };
let neighbourName = 'Beta';
let viewportGate: Gate | null = null;
let patchGate: Gate | null = null;
let patchStatus = 204;
let viewportRequests = 0;
let patchRequests = 0;

function snapshot() {
  return {
    result: [
      { id: 100, type: 'task', name: 'Alpha', status: 'open', ...storedPosition, links: [], linkDetails: [] },
      { id: 101, type: 'task', name: neighbourName, status: 'open', x: 100, y: 200, links: [], linkDetails: [] },
    ],
    total: 2,
  };
}

const server = setupServer(
  http.get(`${BASE_URL}/nodes`, async ({ request }) => {
    if (!new URL(request.url).searchParams.has('bounds')) return HttpResponse.json({ result: [], total: 0 });
    viewportRequests += 1;
    const answer = snapshot();
    const wait = viewportGate;
    if (wait) await wait.held;
    return HttpResponse.json(answer);
  }),
  http.get(`${BASE_URL}/types`, () => HttpResponse.json({ result: [{ id: 1, name: 'task' }], total: 1 })),
  http.patch(`${BASE_URL}/nodes/100`, async () => {
    patchRequests += 1;
    if (patchGate) await patchGate.held;
    if (patchStatus !== 204) return HttpResponse.json({ code: 'unhandled', text: 'boom' }, { status: patchStatus });
    storedPosition = { x: 500, y: 600 };
    return new HttpResponse(null, { status: 204 });
  }),
);

let queryClient: QueryClient;

beforeAll(() => server.listen({ onUnhandledRequest: 'warn' }));
afterAll(() => server.close());

beforeEach(() => {
  sessionStorage.clear();
  flow.current = null;
  storedPosition = { x: 10, y: 20 };
  neighbourName = 'Beta';
  viewportGate = null;
  patchGate = null;
  patchStatus = 204;
  viewportRequests = 0;
  patchRequests = 0;
  queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
});

afterEach(() => {
  server.resetHandlers();
  queryClient.clear();
  vi.clearAllMocks();
});

function node(id: string) {
  return flowProps().nodes.find((n) => n.id === id);
}

async function renderCanvas() {
  render(
    <QueryClientProvider client={queryClient}>
      <WorkspaceCanvas onPeek={() => {}} />
    </QueryClientProvider>,
  );
  await waitFor(() => expect(node('100')?.position).toEqual({ x: 10, y: 20 }));
}

async function dragAlphaTo(x: number, y: number) {
  await act(async () => {
    flowProps().onNodesChange([{ type: 'position', id: '100', position: { x, y }, dragging: true }]);
  });
  await act(async () => {
    flowProps().onNodesChange([{ type: 'position', id: '100', position: { x, y }, dragging: false }]);
  });
  const dragged = node('100');
  if (!dragged) throw new Error('node 100 is not on the canvas');
  await act(async () => {
    flowProps().onNodeDragStop({} as React.MouseEvent, dragged, [dragged]);
  });
  await waitFor(() => expect(patchRequests).toBe(1));
}

async function panTo(x: number) {
  const before = viewportRequests;
  await act(async () => {
    flowProps().onViewportChange({ x, y: 0, zoom: 1 });
  });
  await waitFor(() => expect(viewportRequests).toBeGreaterThan(before));
}

async function release(held: Gate) {
  await act(async () => {
    held.release();
    await held.held;
  });
}

async function settled() {
  await waitFor(() => expect(queryClient.isFetching() + queryClient.isMutating()).toBe(0));
}

describe('workspace drag against viewport refetches', () => {
  it('keeps the dropped position when a pan answers while the save is still open', async () => {
    await renderCanvas();
    patchGate = gate();
    await dragAlphaTo(500, 600);

    neighbourName = 'Beta renamed';
    await panTo(-300);
    await waitFor(() => expect(node('101')?.data.name).toBe('Beta renamed'));

    expect(node('100')?.position).toEqual({ x: 500, y: 600 });
    await release(patchGate);
    await settled();
  });

  it('keeps the dropped position when a request sent before the save answers after it', async () => {
    await renderCanvas();
    neighbourName = 'Beta renamed';
    viewportGate = gate();
    const before = viewportRequests;
    await act(async () => {
      void queryClient.refetchQueries({ queryKey: ['nodes', 'viewport'] });
    });
    await waitFor(() => expect(viewportRequests).toBeGreaterThan(before));
    await dragAlphaTo(500, 600);
    await waitFor(() => expect(queryClient.isMutating()).toBe(0));

    await release(viewportGate);
    await waitFor(() => expect(node('101')?.data.name).toBe('Beta renamed'));

    expect(node('100')?.position).toEqual({ x: 500, y: 600 });
  });

  it('keeps the dropped position when panning back to a viewport cached before the drag', async () => {
    await renderCanvas();
    neighbourName = 'Beta renamed';
    await panTo(-300);
    await waitFor(() => expect(node('101')?.data.name).toBe('Beta renamed'));
    await dragAlphaTo(500, 600);
    await settled();

    viewportGate = gate();
    await act(async () => {
      flowProps().onViewportChange({ x: 0, y: 0, zoom: 1 });
    });
    await waitFor(() => expect(node('101')?.data.name).toBe('Beta'));

    expect(node('100')?.position).toEqual({ x: 500, y: 600 });
    await release(viewportGate);
    await settled();
  });

  it('sends no viewport request of its own after a drag', async () => {
    await renderCanvas();
    await settled();
    const before = viewportRequests;

    await dragAlphaTo(500, 600);
    await settled();

    expect(node('100')?.position).toEqual({ x: 500, y: 600 });
    expect(viewportRequests).toBe(before);
  });

  it('follows a later server position requested after the save', async () => {
    await renderCanvas();
    await dragAlphaTo(500, 600);
    await settled();

    storedPosition = { x: 70, y: 80 };
    await act(async () => {
      await new Promise((resolve) => setTimeout(resolve, 5));
      await queryClient.refetchQueries({ queryKey: ['nodes', 'viewport'] });
    });

    await waitFor(() => expect(node('100')?.position).toEqual({ x: 70, y: 80 }));
  });

  it('returns to the server position on the next refetch after a failed save', async () => {
    await renderCanvas();
    patchStatus = 500;
    await dragAlphaTo(500, 600);
    await settled();
    expect(node('100')?.position).toEqual({ x: 500, y: 600 });

    await act(async () => {
      await queryClient.refetchQueries({ queryKey: ['nodes', 'viewport'] });
    });

    await waitFor(() => expect(node('100')?.position).toEqual({ x: 10, y: 20 }));
  });
});
