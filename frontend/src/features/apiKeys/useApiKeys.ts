import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { toast } from 'sonner';
import { useApiClient } from '@/lib/useApiClient';
import { API } from '@/lib/constants';
import { DivoidApiError, type ApiKeyDetails, type Page, type UserDetails } from '@/types/divoid';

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
