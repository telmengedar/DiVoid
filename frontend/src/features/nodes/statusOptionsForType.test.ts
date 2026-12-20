import { describe, it, expect } from 'vitest';
import { EMPTY_STATUS_VOCABULARY } from '@/features/vocabulary/statusVocabulary';
import { lifecycleVocabulary } from '@/features/vocabulary/lifecycleFixtures';
import { statusOptionsForType } from './schemas';

describe('statusOptionsForType', () => {
  it('offers the declared task statuses in lifecycle order for a task', () => {
    expect(statusOptionsForType('task', lifecycleVocabulary)).toEqual([
      'new',
      'open',
      'in-progress',
      'cancelled',
      'closed',
    ]);
  });

  it('offers no task statuses when the vocabulary declares none', () => {
    expect(statusOptionsForType('task', EMPTY_STATUS_VOCABULARY)).toEqual([]);
  });

  it('keeps the canonical bug statuses and no status for other types', () => {
    expect(statusOptionsForType('bug', lifecycleVocabulary)).toContain('fixed');
    expect(statusOptionsForType('project', lifecycleVocabulary)).toBeNull();
  });
});
