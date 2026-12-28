import { useQuery } from '@tanstack/react-query';
import { useAuth } from '@/features/auth/AppSession';
import { useApiClient } from '@/lib/useApiClient';
import { API } from '@/lib/constants';
import type { ApiClient } from '@/lib/api';
import { DivoidApiError, type Page } from '@/types/divoid';
import {
  buildStatusVocabulary,
  EMPTY_STATUS_VOCABULARY,
  type StatusVocabulary,
  type VocabularyNode,
} from './statusVocabulary';

/** Query key of the session's status vocabulary. */
export const statusVocabularyQueryKey = ['vocabulary', 'status'] as const;

const MAX_ROWS = 500;
const RETRY_DELAYS_MS = [400, 1000];

/** Result of {@link useStatusVocabulary}. */
export interface UseStatusVocabulary {
  /** The vocabulary; empty while loading, when nothing is declared and when a read failed. */
  vocabulary: StatusVocabulary;
  /** True while the first read is in flight. */
  isLoading: boolean;
  /** True once the session's read has settled; also false while it has not started, as offline. */
  isSettled: boolean;
}

/**
 * Reads the status vocabulary from the graph once per session: the `status` nodes with their
 * links, and the documentation nodes named `type: <type>`. A network or server error is retried
 * twice with a short backoff; whatever the read settles to, including the empty vocabulary after a
 * failure or a client error, is cached for the session without a toast.
 * @returns The vocabulary and its loading flag.
 */
export function useStatusVocabulary(): UseStatusVocabulary {
  const auth = useAuth();
  const client = useApiClient();

  const { data, isLoading } = useQuery<StatusVocabulary>({
    queryKey: statusVocabularyQueryKey,
    queryFn: ({ signal }) => readSettled(client, signal),
    enabled: auth.isAuthenticated,
    staleTime: Infinity,
    gcTime: Infinity,
    retry: false,
  });

  return { vocabulary: data ?? EMPTY_STATUS_VOCABULARY, isLoading, isSettled: data !== undefined };
}

function isClientError(error: unknown): boolean {
  const status = error instanceof DivoidApiError ? error.status : 0;
  return status >= 400 && status < 500;
}

function pause(ms: number, signal: AbortSignal): Promise<void> {
  return new Promise((resolve) => {
    const timer = setTimeout(resolve, ms);
    signal.addEventListener('abort', () => {
      clearTimeout(timer);
      resolve();
    });
  });
}

async function readSettled(client: ApiClient, signal: AbortSignal): Promise<StatusVocabulary> {
  for (const delay of [...RETRY_DELAYS_MS, null]) {
    try {
      return await readVocabulary(client, signal);
    } catch (error) {
      if (delay === null || signal.aborted || isClientError(error)) break;
      await pause(delay, signal);
    }
  }
  return EMPTY_STATUS_VOCABULARY;
}

async function readVocabulary(client: ApiClient, signal: AbortSignal): Promise<StatusVocabulary> {
  const [statuses, typeDocs] = await Promise.all([
    client.get<Page<VocabularyNode>>(
      API.NODES.LIST,
      { type: ['status'], fields: ['id', 'name', 'linkDetails'], count: MAX_ROWS },
      signal,
    ),
    client.get<Page<VocabularyNode>>(
      API.NODES.LIST,
      {
        type: ['documentation'],
        name: [encodeURIComponent('type: %')],
        fields: ['id', 'name'],
        count: MAX_ROWS,
      },
      signal,
    ),
  ]);
  return buildStatusVocabulary(statuses.result, typeDocs.result);
}
