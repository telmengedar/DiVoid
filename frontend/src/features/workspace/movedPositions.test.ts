import { describe, it, expect } from 'vitest';
import { withPositions } from './movedPositions';

describe('withPositions', () => {
  const page = {
    result: [
      { id: 1, type: 'task', name: 'Moved', status: null, x: 0, y: 0 },
      { id: 2, type: 'task', name: 'Still', status: null, x: 5, y: 5 },
    ],
    total: 2,
  };

  it('applies the latest of several moves and leaves other nodes as they were', () => {
    const laid = withPositions(page, [{ id: 1, x: 10, y: 11 }, { id: 1, x: 20, y: 21 }]);

    expect(laid.result[0]).toMatchObject({ id: 1, x: 20, y: 21 });
    expect(laid.result[1]).toBe(page.result[1]);
    expect(laid.total).toBe(2);
  });
});
