import type { Mutation, QueryClient } from '@tanstack/react-query';
import type { Page, PositionedNodeDetails } from '@/types/divoid';

/** Mutation key under which node moves are found in the mutation cache. */
export const MOVE_NODE_MUTATION_KEY = ['nodes', 'move'] as const;

/** A node's new canvas position. */
export interface MoveNodeInput {
  id: number;
  x: number;
  y: number;
}

/** Outcome of a saved move. */
export interface SavedMove {
  /** Client time at which the service confirmed the save. */
  savedAt: number;
}

/**
 * Lays moved positions over a viewport page; later moves of a node win.
 *
 * @param page Viewport page as received or cached.
 * @param moves Positions to apply, oldest first.
 */
export function withPositions(
  page: Page<PositionedNodeDetails>,
  moves: MoveNodeInput[],
): Page<PositionedNodeDetails> {
  const latest = new Map(moves.map((move) => [move.id, move]));
  return {
    ...page,
    result: page.result.map((node) => {
      const move = latest.get(node.id);
      return move ? { ...node, x: move.x, y: move.y } : node;
    }),
  };
}

/**
 * Lists the moves a response cannot be relied on to contain: still saving, or saved after it was requested.
 *
 * @param queryClient Client holding the move mutations.
 * @param requestedAt Client time at which the request was sent.
 */
export function movesUnseenSince(queryClient: QueryClient, requestedAt: number): MoveNodeInput[] {
  const moves = queryClient
    .getMutationCache()
    .findAll({ mutationKey: MOVE_NODE_MUTATION_KEY }) as Mutation<SavedMove, Error, MoveNodeInput>[];

  return moves.flatMap(({ state }) => {
    const unseen =
      state.status === 'pending' || (state.data !== undefined && state.data.savedAt >= requestedAt);
    return unseen && state.variables ? [state.variables] : [];
  });
}
