import { describe, expect, it } from 'vitest';
import { z } from 'zod';
import './App';

describe('App under the browser rule', () => {
  it('keeps zod from compiling validators out of strings', () => {
    expect(z.config().jitless).toBe(true);
  });
});
