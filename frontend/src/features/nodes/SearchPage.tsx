/**
 * SearchPage — /search route.
 *
 * Search surface for the DiVoid retrieval modes:
 *  1. Semantic — plain-language query ranked by vector similarity.
 *  2. Linked  — one-hop neighbour walk from a known node id.
 *  3. Path    — graph path traversal using the path expression grammar.
 *  4. By ID   — open a known node directly by its numeric id.
 *
 * Read-only. No create/edit/delete buttons. All data comes from the backend.
 *
 * Design: DiVoid #225 §5.5, §6
 * Task: DiVoid node #228
 */

import { useState, useCallback, useEffect } from 'react';
import { useNavigate } from 'react-router-dom';
import { toast } from 'sonner';
import { Search, Link2, GitBranch, Plus, Hash } from 'lucide-react';
import { useNodeSemantic } from './useNodeSemantic';
import { useNodeListLinkedTo } from './useNodeListLinkedTo';
import { useNodePath } from './useNodePath';
import { CreateNodeDialog } from './CreateNodeDialog';
import { NodeResultTable } from '@/components/common/NodeResultTable';
import { ObsoleteSwitch } from '@/components/common/ObsoleteSwitch';
import { useStatusExclusion } from '@/lib/useStatusExclusion';
import { DivoidApiError } from '@/types/divoid';
import { ROUTES } from '@/lib/constants';
import { cn } from '@/lib/cn';
import { useWhoami } from '@/features/auth/useWhoami';

// ─── Types ────────────────────────────────────────────────────────────────────

type Tab = 'semantic' | 'linked' | 'path' | 'by-id';

// ─── Tab bar ──────────────────────────────────────────────────────────────────

interface TabBarProps {
  active: Tab;
  onChange: (tab: Tab) => void;
}

const TABS: { id: Tab; label: string; Icon: React.ElementType }[] = [
  { id: 'semantic', label: 'Semantic', Icon: Search },
  { id: 'linked', label: 'Linked', Icon: Link2 },
  { id: 'path', label: 'Path', Icon: GitBranch },
  { id: 'by-id', label: 'By ID', Icon: Hash },
];

function TabBar({ active, onChange }: TabBarProps) {
  return (
    <div role="tablist" aria-label="Search mode" className="flex gap-1 border-b border-border">
      {TABS.map(({ id, label, Icon }) => (
        <button
          key={id}
          role="tab"
          aria-selected={active === id}
          aria-controls={`panel-${id}`}
          id={`tab-${id}`}
          onClick={() => onChange(id)}
          className={cn(
            'inline-flex items-center gap-1.5 px-4 py-2.5 text-sm font-medium border-b-2 -mb-px transition-colors',
            active === id
              ? 'border-primary text-foreground'
              : 'border-transparent text-muted-foreground hover:text-foreground hover:border-border',
          )}
        >
          <Icon size={15} aria-hidden="true" />
          {label}
        </button>
      ))}
    </div>
  );
}

// ─── Filter bar (type + status + refinement) ──────────────────────────────────

interface FilterBarProps {
  typeFilter: string;
  statusFilter: string;
  refinementFilter: string;
  noRefinement: boolean;
  onTypeChange: (v: string) => void;
  onStatusChange: (v: string) => void;
  onRefinementChange: (v: string) => void;
  onNoRefinementChange: (v: boolean) => void;
}

/**
 * Type/status/refinement filter row shared by the Semantic and Linked panels.
 * Refinement is free text, open vocabulary (DiVoid #14810); "Unclassified only"
 * sends `norefinement=true` and disables that input.
 */
function FilterBar({
  typeFilter,
  statusFilter,
  refinementFilter,
  noRefinement,
  onTypeChange,
  onStatusChange,
  onRefinementChange,
  onNoRefinementChange,
}: FilterBarProps) {
  return (
    <div className="flex flex-wrap gap-3 items-end">
      <div className="flex flex-col gap-1">
        <label htmlFor="filter-type" className="text-xs font-medium text-muted-foreground">
          Type
        </label>
        <input
          id="filter-type"
          type="text"
          placeholder="task, documentation…"
          value={typeFilter}
          onChange={(e) => onTypeChange(e.target.value)}
          className="h-8 rounded-md border border-border bg-background px-3 text-sm placeholder:text-muted-foreground focus:outline-none focus:ring-2 focus:ring-ring w-44"
          aria-label="Filter by type"
        />
      </div>
      <div className="flex flex-col gap-1">
        <label htmlFor="filter-status" className="text-xs font-medium text-muted-foreground">
          Status
        </label>
        <input
          id="filter-status"
          type="text"
          placeholder="open, closed…"
          value={statusFilter}
          onChange={(e) => onStatusChange(e.target.value)}
          className="h-8 rounded-md border border-border bg-background px-3 text-sm placeholder:text-muted-foreground focus:outline-none focus:ring-2 focus:ring-ring w-36"
          aria-label="Filter by status"
        />
      </div>
      <div className="flex flex-col gap-1">
        <label htmlFor="filter-refinement" className="text-xs font-medium text-muted-foreground">
          Refinement
        </label>
        <input
          id="filter-refinement"
          type="text"
          placeholder="ready, needs-%…"
          value={refinementFilter}
          disabled={noRefinement}
          onChange={(e) => onRefinementChange(e.target.value)}
          className="h-8 rounded-md border border-border bg-background px-3 text-sm placeholder:text-muted-foreground focus:outline-none focus:ring-2 focus:ring-ring disabled:opacity-50 w-40"
          aria-label="Filter by refinement"
        />
      </div>
      <label className="flex items-center gap-1.5 h-8 text-xs font-medium text-muted-foreground">
        <input
          type="checkbox"
          checked={noRefinement}
          onChange={(e) => onNoRefinementChange(e.target.checked)}
          className="rounded border-border"
        />
        Unclassified only
      </label>
    </div>
  );
}

// ─── Semantic tab panel ───────────────────────────────────────────────────────

function SemanticPanel() {
  const [input, setInput] = useState('');
  const [query, setQuery] = useState('');
  const [typeFilter, setTypeFilter] = useState('');
  const [statusFilter, setStatusFilter] = useState('');
  const [refinementFilter, setRefinementFilter] = useState('');
  const [noRefinement, setNoRefinement] = useState(false);
  const statuses = statusFilter ? statusFilter.split(',').map((s) => s.trim()).filter(Boolean) : undefined;
  const exclusion = useStatusExclusion(statuses);

  const filter = {
    type: typeFilter ? typeFilter.split(',').map((s) => s.trim()).filter(Boolean) : undefined,
    status: statuses,
    excludeStatus: exclusion.excludeStatus,
    refinement: !noRefinement && refinementFilter
      ? refinementFilter.split(',').map((s) => s.trim()).filter(Boolean)
      : undefined,
    norefinement: noRefinement || undefined,
    count: 50,
  };

  const { data, isFetching, error } = useNodeSemantic(query, filter);

  useEffect(() => {
    if (error instanceof DivoidApiError) {
      toast.error(`${error.code}: ${error.text}`);
    }
  }, [error]);

  const handleSubmit = useCallback(
    (e: React.FormEvent) => {
      e.preventDefault();
      setQuery(input.trim());
    },
    [input],
  );

  return (
    <div
      id="panel-semantic"
      role="tabpanel"
      aria-labelledby="tab-semantic"
      className="flex flex-col gap-4"
    >
      <form onSubmit={handleSubmit} className="flex gap-2">
        <input
          type="search"
          value={input}
          onChange={(e) => setInput(e.target.value)}
          placeholder="Ask a question or describe what you're looking for…"
          aria-label="Semantic search query"
          className="flex-1 h-9 rounded-md border border-border bg-background px-3 text-sm placeholder:text-muted-foreground focus:outline-none focus:ring-2 focus:ring-ring"
        />
        <button
          type="submit"
          disabled={!input.trim()}
          className="inline-flex items-center gap-1.5 h-9 px-4 rounded-md bg-primary text-primary-foreground text-sm font-medium hover:opacity-90 disabled:opacity-50 disabled:cursor-not-allowed transition-opacity"
        >
          <Search size={14} aria-hidden="true" />
          Search
        </button>
      </form>

      <FilterBar
        typeFilter={typeFilter}
        statusFilter={statusFilter}
        refinementFilter={refinementFilter}
        noRefinement={noRefinement}
        onTypeChange={setTypeFilter}
        onStatusChange={setStatusFilter}
        onRefinementChange={setRefinementFilter}
        onNoRefinementChange={setNoRefinement}
      />

      <ObsoleteSwitch
        excludeStatus={exclusion.excludeStatus}
        included={exclusion.included}
        overridden={exclusion.overridden}
        onIncludedChange={exclusion.setIncluded}
      />

      {error && !(error instanceof DivoidApiError) && (
        <p className="text-sm text-destructive" role="alert">
          Search failed. Please try again.
        </p>
      )}

      <NodeResultTable nodes={data?.result ?? []} loading={isFetching && query.length > 0} />

      {data && data.total >= 0 && (
        <p className="text-xs text-muted-foreground">
          {data.total} result{data.total !== 1 ? 's' : ''} total
        </p>
      )}
    </div>
  );
}

// ─── Linked tab panel ─────────────────────────────────────────────────────────

function LinkedPanel() {
  const [inputId, setInputId] = useState('');
  const [anchorId, setAnchorId] = useState(0);
  const [typeFilter, setTypeFilter] = useState('');
  const [statusFilter, setStatusFilter] = useState('');
  const [refinementFilter, setRefinementFilter] = useState('');
  const [noRefinement, setNoRefinement] = useState(false);

  const filter = {
    type: typeFilter ? typeFilter.split(',').map((s) => s.trim()).filter(Boolean) : undefined,
    status: statusFilter ? statusFilter.split(',').map((s) => s.trim()).filter(Boolean) : undefined,
    refinement: !noRefinement && refinementFilter
      ? refinementFilter.split(',').map((s) => s.trim()).filter(Boolean)
      : undefined,
    norefinement: noRefinement || undefined,
    count: 100,
  };

  const { data, isFetching, error } = useNodeListLinkedTo(anchorId, filter);

  useEffect(() => {
    if (error instanceof DivoidApiError) {
      toast.error(`${error.code}: ${error.text}`);
    }
  }, [error]);

  const handleSubmit = useCallback(
    (e: React.FormEvent) => {
      e.preventDefault();
      const parsed = parseInt(inputId.trim(), 10);
      if (!isNaN(parsed) && parsed > 0) {
        setAnchorId(parsed);
      }
    },
    [inputId],
  );

  return (
    <div
      id="panel-linked"
      role="tabpanel"
      aria-labelledby="tab-linked"
      className="flex flex-col gap-4"
    >
      <form onSubmit={handleSubmit} className="flex gap-2">
        <input
          type="number"
          min={1}
          value={inputId}
          onChange={(e) => setInputId(e.target.value)}
          placeholder="Node ID to walk from…"
          aria-label="Anchor node ID"
          className="w-44 h-9 rounded-md border border-border bg-background px-3 text-sm placeholder:text-muted-foreground focus:outline-none focus:ring-2 focus:ring-ring"
        />
        <button
          type="submit"
          disabled={!inputId.trim() || isNaN(parseInt(inputId, 10))}
          className="inline-flex items-center gap-1.5 h-9 px-4 rounded-md bg-primary text-primary-foreground text-sm font-medium hover:opacity-90 disabled:opacity-50 disabled:cursor-not-allowed transition-opacity"
        >
          <Link2 size={14} aria-hidden="true" />
          Browse
        </button>
      </form>

      <FilterBar
        typeFilter={typeFilter}
        statusFilter={statusFilter}
        refinementFilter={refinementFilter}
        noRefinement={noRefinement}
        onTypeChange={setTypeFilter}
        onStatusChange={setStatusFilter}
        onRefinementChange={setRefinementFilter}
        onNoRefinementChange={setNoRefinement}
      />

      {error && !(error instanceof DivoidApiError) && (
        <p className="text-sm text-destructive" role="alert">
          Failed to load neighbours. Please try again.
        </p>
      )}

      <NodeResultTable nodes={data?.result ?? []} loading={isFetching && anchorId > 0} />

      {data && data.total >= 0 && (
        <p className="text-xs text-muted-foreground">
          {data.total} neighbour{data.total !== 1 ? 's' : ''}
        </p>
      )}
    </div>
  );
}

// ─── Path tab panel ───────────────────────────────────────────────────────────

function PathPanel() {
  const [input, setInput] = useState('');
  const [path, setPath] = useState('');

  const { data, isFetching, error } = useNodePath(path);

  const pathError = error instanceof DivoidApiError ? error : null;

  useEffect(() => {
    if (pathError && pathError.status !== 400) {
      toast.error(`${pathError.code}: ${pathError.text}`);
    }
  }, [pathError]);

  const handleSubmit = useCallback(
    (e: React.FormEvent) => {
      e.preventDefault();
      setPath(input.trim());
    },
    [input],
  );

  return (
    <div
      id="panel-path"
      role="tabpanel"
      aria-labelledby="tab-path"
      className="flex flex-col gap-4"
    >
      <form onSubmit={handleSubmit} className="flex gap-2">
        <input
          type="text"
          value={input}
          onChange={(e) => setInput(e.target.value)}
          placeholder="[type:project,name:DiVoid]/[type:task,status:open]"
          aria-label="Path expression"
          className="flex-1 h-9 rounded-md border border-border bg-background px-3 text-sm font-mono placeholder:text-muted-foreground placeholder:font-sans focus:outline-none focus:ring-2 focus:ring-ring"
          spellCheck={false}
        />
        <button
          type="submit"
          disabled={!input.trim()}
          className="inline-flex items-center gap-1.5 h-9 px-4 rounded-md bg-primary text-primary-foreground text-sm font-medium hover:opacity-90 disabled:opacity-50 disabled:cursor-not-allowed transition-opacity"
        >
          <GitBranch size={14} aria-hidden="true" />
          Traverse
        </button>
      </form>

      {/* 400 errors carry column-pointing syntax messages — show them inline */}
      {pathError && pathError.status === 400 && (
        <p
          className="text-sm text-destructive bg-destructive/10 rounded-md px-3 py-2 font-mono"
          role="alert"
        >
          {pathError.text}
        </p>
      )}

      {error && !pathError && (
        <p className="text-sm text-destructive" role="alert">
          Traversal failed. Please try again.
        </p>
      )}

      <NodeResultTable nodes={data?.result ?? []} loading={isFetching && path.length > 0} />

      {data && data.total >= 0 && (
        <p className="text-xs text-muted-foreground">
          {data.total} result{data.total !== 1 ? 's' : ''}
        </p>
      )}
    </div>
  );
}

/**
 * Open-by-ID panel: numeric input + Open button that navigates to /nodes/{id}.
 * Validation: positive integer only; Open disabled otherwise. Design DiVoid #1604.
 */
function ByIdPanel() {
  const [inputId, setInputId] = useState('');
  const navigate = useNavigate();

  const parsed = parseInt(inputId.trim(), 10);
  const isValid = !isNaN(parsed) && parsed > 0;

  const handleSubmit = useCallback(
    (e: React.FormEvent) => {
      e.preventDefault();
      if (isValid) {
        navigate(ROUTES.NODE_DETAIL(parsed));
      }
    },
    [isValid, parsed, navigate],
  );

  return (
    <div
      id="panel-by-id"
      role="tabpanel"
      aria-labelledby="tab-by-id"
      className="flex flex-col gap-4"
    >
      <form onSubmit={handleSubmit} className="flex gap-2">
        <input
          type="number"
          min={1}
          value={inputId}
          onChange={(e) => setInputId(e.target.value)}
          placeholder="Node ID to open…"
          aria-label="Node ID to open"
          className="w-44 h-9 rounded-md border border-border bg-background px-3 text-sm placeholder:text-muted-foreground focus:outline-none focus:ring-2 focus:ring-ring"
        />
        <button
          type="submit"
          disabled={!isValid}
          className="inline-flex items-center gap-1.5 h-9 px-4 rounded-md bg-primary text-primary-foreground text-sm font-medium hover:opacity-90 disabled:opacity-50 disabled:cursor-not-allowed transition-opacity"
        >
          <Hash size={14} aria-hidden="true" />
          Open
        </button>
      </form>
      <p className="text-xs text-muted-foreground">
        Enter a positive numeric node id to jump straight to its detail view.
      </p>
    </div>
  );
}

// ─── Page ─────────────────────────────────────────────────────────────────────

export function SearchPage() {
  const [activeTab, setActiveTab] = useState<Tab>('semantic');
  const [createOpen, setCreateOpen] = useState(false);
  const navigate = useNavigate();
  const { data: whoami } = useWhoami();
  const canWrite = whoami?.permissions?.includes('write') ?? false;

  const handleCreated = (id: number) => {
    navigate(ROUTES.NODE_DETAIL(id));
  };

  return (
    <div className="mx-auto max-w-5xl px-4 py-6 flex flex-col gap-6">
      <div className="flex items-start justify-between gap-3">
        <div>
          <h1 className="text-xl font-semibold">Search</h1>
          <p className="text-sm text-muted-foreground mt-1">
            Retrieval modes for the DiVoid graph.
          </p>
        </div>

        {canWrite && (
          <button
            type="button"
            onClick={() => setCreateOpen(true)}
            className="inline-flex items-center gap-1.5 h-9 px-4 rounded-md bg-primary text-primary-foreground text-sm font-medium hover:opacity-90 transition-opacity shrink-0"
          >
            <Plus size={15} aria-hidden="true" />
            New node
          </button>
        )}
      </div>

      <div className="flex flex-col gap-4">
        <TabBar active={activeTab} onChange={setActiveTab} />

        <div className="pt-2">
          {activeTab === 'semantic' && <SemanticPanel />}
          {activeTab === 'linked' && <LinkedPanel />}
          {activeTab === 'path' && <PathPanel />}
          {activeTab === 'by-id' && <ByIdPanel />}
        </div>
      </div>

      <CreateNodeDialog
        open={createOpen}
        onOpenChange={setCreateOpen}
        onCreated={handleCreated}
      />
    </div>
  );
}
