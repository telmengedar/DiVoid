import { useQuery } from '@tanstack/react-query';
import { useApiClient } from '@/lib/useApiClient';
import { API } from '@/lib/constants';
import { DivoidApiError } from '@/types/divoid';

/**
 * Reads the public onboarding page once; needs no session.
 *
 * @returns A query holding the markdown, or `null` when no page is chosen.
 */
export function useOnboardingPage() {
  const client = useApiClient();

  return useQuery<string | null>({
    queryKey: ['onboarding'],
    queryFn: async ({ signal }) => {
      try {
        const response = await client.fetchRaw(API.ONBOARDING, signal);
        return await response.text();
      } catch (failure) {
        if (failure instanceof DivoidApiError && failure.status === 404) return null;
        throw failure;
      }
    },
    retry: false,
    staleTime: Infinity,
    refetchOnWindowFocus: false,
  });
}
