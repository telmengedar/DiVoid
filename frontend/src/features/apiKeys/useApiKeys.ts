import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { toast } from 'sonner';
import { useApiClient } from '@/lib/useApiClient';
import { API } from '@/lib/constants';
import {
  DivoidApiError,
  isServiceAnswer,
  type ApiKeyDetails,
  type ApiKeyParameters,
  type CreatedApiKey,
  type Page,
  type UserDetails,
} from '@/types/divoid';

const API_KEYS_QUERY_KEY = ['apikeys'] as const;

/** Loads every API key; always refetched on entry so an administrator sees the current ones. */
export function useApiKeyList() {
  const client = useApiClient();
  return useQuery({
    queryKey: [...API_KEYS_QUERY_KEY, 'list'],
    queryFn: ({ signal }) => client.get<Page<ApiKeyDetails>>(API.API_KEYS.LIST, undefined, signal),
    staleTime: 0,
    retry: false,
  });
}

/** Loads every user, to name the owners of the keys. */
export function useUserList() {
  const client = useApiClient();
  return useQuery({
    queryKey: ['users', 'list'],
    queryFn: ({ signal }) => client.get<Page<UserDetails>>(API.USERS.LIST, undefined, signal),
    staleTime: 0,
    retry: false,
  });
}

/** Tells whether a failed end only means the key no longer exists.
 * @param error Failure of the delete request.
 */
export function isAlreadyGone(error: unknown): boolean {
  return error instanceof DivoidApiError && error.status === 404;
}

/** Ends (deletes) a key given at call time and reloads the list, reporting the outcome as a toast. */
export function useEndApiKey() {
  const client = useApiClient();
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (id: number) => client.delete(API.API_KEYS.DETAIL(id)),
    onSuccess: () => {
      toast.success('Key ended.');
    },
    onError: (error) => {
      if (isAlreadyGone(error)) {
        toast.info('This key was already gone. The list has been reloaded.');
      } else {
        toast.error(error instanceof DivoidApiError ? `${error.code}: ${error.text}` : 'The key could not be ended.');
      }
    },
    onSettled: () => queryClient.invalidateQueries({ queryKey: API_KEYS_QUERY_KEY }),
  });
}

/** What a key creation is called with. */
export interface ApiKeyRequest {
  /** Body sent to the service. */
  parameters: ApiKeyParameters;
  /** Name and id of the chosen user, as shown when the request was made. */
  userLabel: string;
}

/** Creates a key and hands the answer to the caller only; the cache drops the mutation once the caller is gone.
 * The request is never queued while offline, so no key is created later unseen.
 * @param onCreated Receives the answer with the full key.
 */
export function useCreateApiKey(onCreated: (created: CreatedApiKey) => void) {
  const client = useApiClient();
  const queryClient = useQueryClient();
  return useMutation({
    gcTime: 0,
    networkMode: 'always',
    mutationFn: async ({ parameters }: ApiKeyRequest) => {
      onCreated(await client.post<CreatedApiKey>(API.API_KEYS.LIST, parameters));
    },
    onError: (error) => {
      toast.error(
        isServiceAnswer(error)
          ? `${error.code}: ${error.text}`
          : 'No answer arrived. The key may have been created; check the list before trying again.',
      );
    },
    onSettled: () => {
      void queryClient.invalidateQueries({ queryKey: API_KEYS_QUERY_KEY });
    },
  });
}
