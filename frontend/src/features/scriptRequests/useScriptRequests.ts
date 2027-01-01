import { useInfiniteQuery, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useApiClient } from '@/lib/useApiClient';
import { API } from '@/lib/constants';
import { DivoidApiError, type Page, type ScriptRequestDetails, type ScriptRequestRead, type ScriptRequestState, type UserDetails } from '@/types/divoid';

const QUERY_KEY = ['script-requests'] as const;
const PAGE_SIZE = 50;
const RUNNING_POLL_MS = 3_000;

/** Tells whether a failed listing means this installation does not offer script requests.
 * @param error Failure of the list request.
 */
export function isFeatureOff(error: unknown): boolean {
  return error instanceof DivoidApiError && error.status === 404;
}

/** Loads the requests in some states, newest first, one page at a time.
 * @param states States to list.
 */
export function useScriptRequestList(states: ScriptRequestState[]) {
  const client = useApiClient();
  return useInfiniteQuery({
    queryKey: [...QUERY_KEY, 'list', states],
    queryFn: ({ pageParam, signal }) =>
      client.get<Page<ScriptRequestRead>>(
        API.SCRIPT_REQUESTS.LIST,
        { state: states, count: PAGE_SIZE, continue: pageParam },
        signal,
      ),
    initialPageParam: undefined as number | undefined,
    getNextPageParam: (page) => page.continue,
    staleTime: 0,
    retry: false,
  });
}

/** Asks whether this session can list script requests; false until the list has answered, and when it refuses. */
export function useScriptRequestsOffered(): boolean {
  const client = useApiClient();
  const probe = useQuery({
    queryKey: [...QUERY_KEY, 'offered'],
    queryFn: ({ signal }) =>
      client.get<Page<ScriptRequestRead>>(API.SCRIPT_REQUESTS.LIST, { count: 1 }, signal),
    retry: false,
  });
  return probe.isSuccess;
}

/** Loads one request and follows it while its script runs.
 * @param id Request to load.
 */
export function useScriptRequest(id: number) {
  const client = useApiClient();
  return useQuery({
    queryKey: [...QUERY_KEY, 'detail', id],
    queryFn: ({ signal }) => client.get<ScriptRequestRead>(API.SCRIPT_REQUESTS.DETAIL(id), undefined, signal),
    staleTime: 0,
    retry: false,
    refetchInterval: (query) => (query.state.data?.state === 'Running' ? RUNNING_POLL_MS : false),
  });
}

/** Loads a user to name them; only administrators may read other users.
 * @param id User to load.
 * @param enabled Whether the session is allowed to ask.
 */
export function useUser(id: number, enabled: boolean) {
  const client = useApiClient();
  return useQuery({
    queryKey: ['users', 'detail', id],
    queryFn: ({ signal }) => client.get<UserDetails>(API.USERS.DETAIL(id), undefined, signal),
    enabled,
    retry: false,
  });
}

/** What a person decided about a request. */
export type ScriptDecision = { approve: true; checksum?: string | null } | { approve: false; reason: string };

/** Sends a decision about a request given at call time; it is never queued or repeated. */
export function useDecideScriptRequest() {
  const client = useApiClient();
  const queryClient = useQueryClient();
  return useMutation({
    networkMode: 'always',
    mutationFn: ({ id, decision }: { id: number; decision: ScriptDecision }) =>
      decision.approve
        ? client.post<ScriptRequestDetails>(
            API.SCRIPT_REQUESTS.APPROVAL(id),
            decision.checksum ? { checksum: decision.checksum } : undefined,
          )
        : client.post<ScriptRequestDetails>(API.SCRIPT_REQUESTS.REFUSAL(id), {
            reason: decision.reason || undefined,
          }),
    onSuccess: (request) => {
      queryClient.setQueryData([...QUERY_KEY, 'detail', request.id], request);
    },
    onSettled: () => queryClient.invalidateQueries({ queryKey: QUERY_KEY }),
  });
}

/** Removes the stored result of the request given at call time; it is never queued or repeated. */
export function useEmptyScriptOutput() {
  const client = useApiClient();
  const queryClient = useQueryClient();
  return useMutation({
    networkMode: 'always',
    mutationFn: (id: number) => client.delete<ScriptRequestDetails>(API.SCRIPT_REQUESTS.OUTPUT(id)),
    onSuccess: (request) => {
      queryClient.setQueryData([...QUERY_KEY, 'detail', request.id], request);
    },
    onSettled: () => queryClient.invalidateQueries({ queryKey: QUERY_KEY }),
  });
}
