/**
 * Tests for CreateNodeDialog.
 *
 * Covers:
 *  - Renders correctly when open.
 *  - Offers a free-text status field for every type, suggesting the type's declared statuses.
 *  - Submits the form and calls onCreated with the returned id (typed create).
 *  - Untyped create: submitting with no type succeeds and omits the `type`
 *    field from the POST body (DiVoid #2011 / design #2014).
 *  - Validation: blocks submit on empty name; type is no longer required.
 *  - Error: mutation error does not close the dialog.
 */

import { describe, it, expect, vi, beforeAll, afterEach, afterAll } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { type ReactNode } from 'react';
import { http, HttpResponse } from 'msw';
import { setupServer } from 'msw/node';
import { BASE_URL, sampleNode } from '@/test/msw/handlers';
import { LIFECYCLE_STATUS_NODES, LIFECYCLE_TYPE_DOCS } from '@/features/vocabulary/lifecycleFixtures';
import { VocabularyProbe } from '@/features/vocabulary/VocabularyProbe';
import { CreateNodeDialog } from './CreateNodeDialog';

let lastPostBody: unknown = undefined;
let vocabularyNodes: { status: unknown[]; docs: unknown[] } = { status: [], docs: [] };

const server = setupServer(
  http.get(`${BASE_URL}/nodes`, ({ request }) => {
    const type = new URL(request.url).searchParams.get('type');
    return HttpResponse.json({
      result: type === 'status' ? vocabularyNodes.status : vocabularyNodes.docs,
      total: 0,
    });
  }),
  http.post(`${BASE_URL}/nodes`, async ({ request }) => {
    lastPostBody = await request.json();
    return HttpResponse.json(sampleNode, { status: 201 });
  }),
);

beforeAll(() => server.listen({ onUnhandledRequest: 'warn' }));
afterEach(() => {
  server.resetHandlers();
  lastPostBody = undefined;
  vocabularyNodes = { status: [], docs: [] };
});
afterAll(() => server.close());

vi.mock('@/features/auth/AppSession', () => ({
  useAuth: vi.fn(() => ({
    isAuthenticated: true,
    user: { access_token: 'test-token' },
    signinRedirect: vi.fn(),
    signinSilent: vi.fn().mockResolvedValue(undefined),
  })),
}));

vi.mock('@/lib/constants', () => ({
  API_BASE_URL: BASE_URL,
  API: {
    USERS: { ME: '/users/me' },
    NODES: {
      LIST: '/nodes',
      DETAIL: (id: number) => `/nodes/${id}`,
      CONTENT: (id: number) => `/nodes/${id}/content`,
      LINKS: (id: number) => `/nodes/${id}/links`,
      UNLINK: (s: number, t: number) => `/nodes/${s}/links/${t}`,
    },
    HEALTH: '/health',
  },
  ROUTES: {
    HOME: '/',
    CALLBACK: '/callback',
    LOGOUT: '/logout',
    SEARCH: '/search',
    NODE_DETAIL: (id: number) => `/nodes/${id}`,
    WORKSPACE: '/workspace',
    TASKS: '/tasks',
    PROJECT_TASKS: (id: number) => `/tasks/${id}`,
  },
}));

vi.mock('sonner', () => ({ toast: { error: vi.fn(), success: vi.fn() } }));

function Wrapper({ children }: { children: ReactNode }) {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } });
  return <QueryClientProvider client={qc}>{children}</QueryClientProvider>;
}

describe('CreateNodeDialog', () => {
  it('renders the form when open', () => {
    const onOpenChange = vi.fn();
    render(
      <Wrapper>
        <CreateNodeDialog open onOpenChange={onOpenChange} onCreated={vi.fn()} />
      </Wrapper>,
    );

    expect(screen.getByRole('dialog')).toBeInTheDocument();
    expect(screen.getByLabelText(/type/i)).toBeInTheDocument();
    expect(screen.getByLabelText(/name/i)).toBeInTheDocument();
    expect(screen.getByLabelText('Status')).toBeInTheDocument();
  });

  it('calls onCreated with new node id on successful typed submit', async () => {
    const user = userEvent.setup();
    const onCreated = vi.fn();
    render(
      <Wrapper>
        <CreateNodeDialog open onOpenChange={vi.fn()} onCreated={onCreated} />
      </Wrapper>,
    );

    await user.type(screen.getByLabelText(/type/i), 'documentation');
    await user.type(screen.getByLabelText(/name/i), 'My new doc');
    await user.click(screen.getByRole('button', { name: /create/i }));

    await waitFor(() => expect(onCreated).toHaveBeenCalledWith(42));
    expect((lastPostBody as Record<string, unknown>).type).toBe('documentation');
    expect((lastPostBody as Record<string, unknown>).name).toBe('My new doc');
  });

  it(
    'allows submit with no type and omits `type` from POST body — ' +
    'LOAD-BEARING: reverting the conditional spread in onSubmit sends type:"" to the backend; ' +
    're-adding .min(1) to the schema blocks submit instead of allowing untyped create (DiVoid #2011)',
    async () => {
      const user = userEvent.setup();
      const onCreated = vi.fn();
      render(
        <Wrapper>
          <CreateNodeDialog open onOpenChange={vi.fn()} onCreated={onCreated} />
        </Wrapper>,
      );

      await user.type(screen.getByLabelText(/name/i), 'Untyped node');
      await user.click(screen.getByRole('button', { name: /create/i }));

      await waitFor(() => expect(onCreated).toHaveBeenCalledWith(42));
      expect(lastPostBody as Record<string, unknown>).not.toHaveProperty('type');
      expect((lastPostBody as Record<string, unknown>).name).toBe('Untyped node');
    },
  );

  it('shows validation error when name is empty', async () => {
    const user = userEvent.setup();
    render(
      <Wrapper>
        <CreateNodeDialog open onOpenChange={vi.fn()} onCreated={vi.fn()} />
      </Wrapper>,
    );

    await user.click(screen.getByRole('button', { name: /create/i }));

    await waitFor(() =>
      expect(screen.getByText(/name is required/i)).toBeInTheDocument(),
    );
  });

  it('keeps dialog open and shows error toast on server error', async () => {
    server.use(
      http.post(`${BASE_URL}/nodes`, () =>
        HttpResponse.json({ code: 'servererror', text: 'Internal error' }, { status: 500 }),
      ),
    );

    const { toast } = await import('sonner');
    const user = userEvent.setup();
    const onOpenChange = vi.fn();
    render(
      <Wrapper>
        <CreateNodeDialog open onOpenChange={onOpenChange} onCreated={vi.fn()} />
      </Wrapper>,
    );

    await user.type(screen.getByLabelText(/type/i), 'documentation');
    await user.type(screen.getByLabelText(/name/i), 'My doc');
    await user.click(screen.getByRole('button', { name: /create/i }));

    await waitFor(() => expect(toast.error).toHaveBeenCalled());
    // Dialog should remain open
    expect(onOpenChange).not.toHaveBeenCalledWith(false);
  });
});


describe('CreateNodeDialog — access flags', () => {
  it('keeps default global read/write and omits access and organization assignment', async () => {
    const user = userEvent.setup();
    const onCreated = vi.fn();
    render(<Wrapper><CreateNodeDialog open onOpenChange={vi.fn()} onCreated={onCreated} /></Wrapper>);
    expect(screen.getByRole('checkbox', { name: 'Global read' })).toBeChecked();
    expect(screen.getByRole('checkbox', { name: 'Global write' })).toBeChecked();
    expect(screen.getByRole('checkbox', { name: 'Organization read' })).not.toBeChecked();
    expect(screen.getByRole('checkbox', { name: 'Organization write' })).not.toBeChecked();
    await user.type(screen.getByLabelText(/name/i), 'Default access');
    await user.click(screen.getByRole('button', { name: /create/i }));
    await waitFor(() => expect(onCreated).toHaveBeenCalledWith(42));
    expect(lastPostBody).toEqual({ name: 'Default access' });
  });

  it.each([4, 8, 12, 15])('creates with mask %i when the grants are edited', async (mask) => {
    const user = userEvent.setup();
    const onCreated = vi.fn();
    render(<Wrapper><CreateNodeDialog open onOpenChange={vi.fn()} onCreated={onCreated} /></Wrapper>);
    for (const [label, bit] of [['Global read', 1], ['Global write', 2], ['Organization read', 4], ['Organization write', 8]] as const) {
      if (((mask ^ 3) & bit) !== 0) await user.click(screen.getByRole('checkbox', { name: label }));
    }
    await user.type(screen.getByLabelText(/name/i), 'Organization node');
    await user.click(screen.getByRole('button', { name: /create/i }));
    await waitFor(() => expect(onCreated).toHaveBeenCalledWith(42));
    expect(lastPostBody).toEqual({ name: 'Organization node', access: mask });
  });
});

describe('CreateNodeDialog — status field', () => {
  it('CreateNodeDialog lets a user type a task status when the vocabulary is empty', async () => {
    const user = userEvent.setup();
    const onCreated = vi.fn();
    render(
      <Wrapper>
        <CreateNodeDialog open onOpenChange={vi.fn()} onCreated={onCreated} />
      </Wrapper>,
    );

    await user.type(screen.getByLabelText(/type/i), 'task');
    await user.type(screen.getByLabelText(/name/i), 'Wait for review');
    await user.type(screen.getByLabelText('Status'), 'blocked');
    expect(document.querySelectorAll('#create-status-options option')).toHaveLength(0);
    await user.click(screen.getByRole('button', { name: /create/i }));

    await waitFor(() => expect(onCreated).toHaveBeenCalled());
    expect(lastPostBody).toEqual({ type: 'task', name: 'Wait for review', status: 'blocked' });
  });

  it("CreateNodeDialog suggests the type's declared statuses and follows a type change", async () => {
    vocabularyNodes = { status: LIFECYCLE_STATUS_NODES, docs: LIFECYCLE_TYPE_DOCS };
    const user = userEvent.setup();
    render(
      <Wrapper>
        <CreateNodeDialog open onOpenChange={vi.fn()} onCreated={vi.fn()} />
      </Wrapper>,
    );
    const suggestions = () =>
      [...document.querySelectorAll('#create-status-options option')].map((o) => o.getAttribute('value'));

    await user.type(screen.getByLabelText(/type/i), 'bug');
    await waitFor(() => expect(suggestions()).toEqual(['new']));
    await user.clear(screen.getByLabelText(/type/i));
    await user.type(screen.getByLabelText(/type/i), 'task');

    expect(suggestions()).toEqual(['new', 'open', 'in-progress', 'cancelled', 'closed']);
  });

  it.each(['', 'bug', 'documentation'])(
    'CreateNodeDialog saves a free-text status for type "%s"',
    async (type) => {
      const user = userEvent.setup();
      const onCreated = vi.fn();
      render(
        <Wrapper>
          <CreateNodeDialog open onOpenChange={vi.fn()} onCreated={onCreated} />
        </Wrapper>,
      );

      if (type) await user.type(screen.getByLabelText(/type/i), type);
      await user.type(screen.getByLabelText(/name/i), 'Any node');
      await user.type(screen.getByLabelText('Status'), 'triaged');
      await user.click(screen.getByRole('button', { name: /create/i }));

      await waitFor(() => expect(onCreated).toHaveBeenCalled());
      expect(lastPostBody).toEqual({ ...(type ? { type } : {}), name: 'Any node', status: 'triaged' });
    },
  );

  it('CreateNodeDialog leaves the status unset when the field stays empty', async () => {
    const user = userEvent.setup();
    const onCreated = vi.fn();
    render(
      <Wrapper>
        <CreateNodeDialog open onOpenChange={vi.fn()} onCreated={onCreated} />
      </Wrapper>,
    );

    await user.type(screen.getByLabelText(/type/i), 'task');
    await user.type(screen.getByLabelText(/name/i), 'Plain');
    expect(screen.getByLabelText('Status')).toHaveValue('');
    await user.click(screen.getByRole('button', { name: /create/i }));

    await waitFor(() => expect(onCreated).toHaveBeenCalled());
    expect(lastPostBody).toEqual({ type: 'task', name: 'Plain' });
  });

  it.each(['', 'documentation'])(
    'CreateNodeDialog sends the typed status for type "%s", which declares none in a filled vocabulary',
    async (type) => {
      vocabularyNodes = { status: LIFECYCLE_STATUS_NODES, docs: LIFECYCLE_TYPE_DOCS };
      const user = userEvent.setup();
      const onCreated = vi.fn();
      render(
        <Wrapper>
          <CreateNodeDialog open onOpenChange={vi.fn()} onCreated={onCreated} />
          <VocabularyProbe />
        </Wrapper>,
      );
      await screen.findByTestId('vocabulary-loaded');

      if (type) await user.type(screen.getByLabelText(/type/i), type);
      await user.type(screen.getByLabelText(/name/i), 'Undeclared');
      await user.type(screen.getByLabelText('Status'), 'parked');
      expect(document.querySelectorAll('#create-status-options option')).toHaveLength(0);
      await user.click(screen.getByRole('button', { name: /create/i }));

      await waitFor(() => expect(onCreated).toHaveBeenCalled());
      expect(lastPostBody).toEqual({ ...(type ? { type } : {}), name: 'Undeclared', status: 'parked' });
    },
  );

  it('CreateNodeDialog keeps the typed status when the type is changed', async () => {
    const user = userEvent.setup();
    const onCreated = vi.fn();
    render(
      <Wrapper>
        <CreateNodeDialog open onOpenChange={vi.fn()} onCreated={onCreated} />
      </Wrapper>,
    );

    await user.type(screen.getByLabelText(/type/i), 'task');
    await user.type(screen.getByLabelText(/name/i), 'Switched');
    await user.type(screen.getByLabelText('Status'), 'blocked');
    await user.clear(screen.getByLabelText(/type/i));
    await user.type(screen.getByLabelText(/type/i), 'documentation');
    await user.click(screen.getByRole('button', { name: /create/i }));

    await waitFor(() => expect(onCreated).toHaveBeenCalled());
    expect(lastPostBody).toEqual({ type: 'documentation', name: 'Switched', status: 'blocked' });
  });

  it('CreateNodeDialog trims the status it sends', async () => {
    const user = userEvent.setup();
    const onCreated = vi.fn();
    render(
      <Wrapper>
        <CreateNodeDialog open onOpenChange={vi.fn()} onCreated={onCreated} />
      </Wrapper>,
    );

    await user.type(screen.getByLabelText(/type/i), 'task');
    await user.type(screen.getByLabelText(/name/i), 'Padded');
    await user.type(screen.getByLabelText('Status'), '  blocked  ');
    await user.click(screen.getByRole('button', { name: /create/i }));

    await waitFor(() => expect(onCreated).toHaveBeenCalled());
    expect(lastPostBody).toEqual({ type: 'task', name: 'Padded', status: 'blocked' });
  });

  it('CreateNodeDialog sends no status for a status of only spaces', async () => {
    const user = userEvent.setup();
    const onCreated = vi.fn();
    render(
      <Wrapper>
        <CreateNodeDialog open onOpenChange={vi.fn()} onCreated={onCreated} />
      </Wrapper>,
    );

    await user.type(screen.getByLabelText(/type/i), 'task');
    await user.type(screen.getByLabelText(/name/i), 'Blank');
    await user.type(screen.getByLabelText('Status'), '   ');
    await user.click(screen.getByRole('button', { name: /create/i }));

    await waitFor(() => expect(onCreated).toHaveBeenCalled());
    expect(lastPostBody).toEqual({ type: 'task', name: 'Blank' });
  });
});
