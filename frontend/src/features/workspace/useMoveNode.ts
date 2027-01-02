import { useMutation, useQueryClient } from '@tanstack/react-query';
import { toast } from 'sonner';
import { useApiClient } from '@/lib/useApiClient';
import { API } from '@/lib/constants';
import { DivoidApiError, type Page, type PositionedNodeDetails } from '@/types/divoid';
import { nodesInViewportQueryKey } from './useNodesInViewport';
import {
  MOVE_NODE_MUTATION_KEY,
  withPositions,
  type MoveNodeInput,
  type SavedMove,
} from './movedPositions';

/**
 * Returns a mutation for persisting a node's new canvas position; fire it on drag-end only.
 * Cached viewports take the position at once and nothing is refetched, so the canvas does not blink.
 */
export function useMoveNode() {
  const client = useApiClient();
  const queryClient = useQueryClient();

  return useMutation<SavedMove, DivoidApiError, MoveNodeInput>({
    mutationKey: MOVE_NODE_MUTATION_KEY,
    mutationFn: async ({ id, x, y }) => {
      await client.patch<void>(API.NODES.DETAIL(id), [
        { op: 'replace', path: '/X', value: x },
        { op: 'replace', path: '/Y', value: y },
      ]);
      return { savedAt: Date.now() };
    },
    onMutate: (move) => {
      queryClient.setQueriesData<Page<PositionedNodeDetails>>(
        { queryKey: ['nodes', 'viewport'] },
        (page) => page && withPositions(page, [move]),
      );
    },
    onError: (error) => {
      if (error instanceof DivoidApiError) {
        if (error.status === 403) {
          toast.error("You don't have permission to move nodes.");
        } else {
          toast.error(`Failed to save position: ${error.text}`);
        }
      } else {
        toast.error('Failed to save node position.');
      }
    },
  });
}

/** Re-export so WorkspaceCanvas can call the same key factory for consistency. */
export { nodesInViewportQueryKey };
