import { cn } from '@/lib/cn';
import { formatApiTime, type ApiKeyRow } from './apiKeyRows';

const COLUMNS = ['User', 'Rights', 'Created', 'Last used', 'Ends', 'State', 'Key id'];

interface ApiKeyTableProps {
  /** Keys to show, one per row. */
  rows: ApiKeyRow[];
  /** Asks to end the key of a row. */
  onEnd: (row: ApiKeyRow) => void;
}

function Rights({ permissions }: { permissions: string[] }) {
  if (permissions.length === 0) return <span>none</span>;
  return (
    <ul className="flex flex-wrap gap-1">
      {permissions.map((permission) => (
        <li
          key={permission}
          className={cn(
            'rounded px-1.5 py-0.5 text-xs',
            permission === 'admin'
              ? 'bg-amber-100 text-amber-900 font-semibold dark:bg-amber-900/40 dark:text-amber-200'
              : 'bg-muted text-muted-foreground',
          )}
        >
          {permission}
        </li>
      ))}
    </ul>
  );
}

/** Table of API keys with their owners and states. */
export function ApiKeyTable({ rows, onEnd }: ApiKeyTableProps) {
  return (
    <div className="overflow-x-auto">
      <table className="w-full text-sm text-left">
        <caption className="sr-only">API keys</caption>
        <thead>
          <tr className="border-b border-border text-xs text-muted-foreground">
            {COLUMNS.map((column) => (
              <th key={column} scope="col" className="px-2 py-2 font-medium">
                {column}
              </th>
            ))}
            <th scope="col" className="px-2 py-2">
              <span className="sr-only">Actions</span>
            </th>
          </tr>
        </thead>
        <tbody>
          {rows.map((row) => (
            <tr key={row.key.id} className="border-b border-border">
              <th scope="row" className="px-2 py-2 font-medium">{row.userLabel}</th>
              <td className="px-2 py-2"><Rights permissions={row.key.permissions} /></td>
              <td className="px-2 py-2">{formatApiTime(row.key.createdAt)}</td>
              <td className="px-2 py-2">{formatApiTime(row.key.lastUsedAt)}</td>
              <td className="px-2 py-2">{formatApiTime(row.key.expiresAt)}</td>
              <td className={cn('px-2 py-2', row.state !== 'valid' && 'text-muted-foreground')}>{row.state}</td>
              <td className="px-2 py-2 font-mono text-xs">{row.key.keyId}</td>
              <td className="px-2 py-2 text-right">
                <button
                  type="button"
                  onClick={() => onEnd(row)}
                  aria-label={`End key ${row.key.keyId} of ${row.userLabel}`}
                  className="rounded-md border border-border px-2 py-1 text-xs text-destructive hover:bg-muted transition-colors"
                >
                  End
                </button>
              </td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}
