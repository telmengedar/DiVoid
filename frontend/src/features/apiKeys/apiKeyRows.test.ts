import { afterAll, beforeAll, describe, expect, it } from 'vitest';
import type { ApiKeyDetails, UserDetails } from '@/types/divoid';
import { formatApiTime, isLastValidAdminKey, parseApiTime, toApiKeyRows, type ApiKeyState } from './apiKeyRows';

const previousZone = process.env.TZ;
beforeAll(() => { process.env.TZ = 'Asia/Tokyo'; });
afterAll(() => {
  if (previousZone === undefined) delete process.env.TZ;
  else process.env.TZ = previousZone;
});

const now = Date.UTC(2026, 5, 15, 12, 0, 0);
const user: UserDetails = {
  id: 1, name: 'Toni', email: null, enabled: true,
  createdAt: '2026-01-01T00:00:00', permissions: [], homeNodeId: null,
};
const key: ApiKeyDetails = {
  id: 10, userId: 1, keyId: 'AAAA', permissions: ['admin'], enabled: true, createdAt: '2026-01-01T00:00:00',
};

describe('parseApiTime', () => {
  it('reads a time without a zone as UTC', () => {
    expect(new Date(now).getTimezoneOffset()).toBe(-540);

    expect(parseApiTime('2026-06-15T12:00:00').getTime()).toBe(now);
    expect(parseApiTime('2026-06-15T12:00:00.1234567').getTime()).toBe(now + 123);
  });

  it.each(['2026-06-15T12:00:00Z', '2026-06-15T14:00:00+02:00', '2026-06-15T07:00:00-0500'])(
    'keeps the zone of %s',
    (value) => {
      expect(parseApiTime(value).getTime()).toBe(now);
    },
  );

  it('formats in the local time of the reader and says never for no time', () => {
    expect(formatApiTime('2026-06-15T12:00:00')).toBe(new Date(now).toLocaleString());
    expect(formatApiTime(null)).toBe('never');
    expect(formatApiTime(undefined)).toBe('never');
  });
});

describe('toApiKeyRows', () => {
  it.each<[ApiKeyState, Partial<ApiKeyDetails>, UserDetails[]]>([
    ['waiting for onboarding', { enabled: false, enrollmentExpiresAt: '2026-06-15T13:00:00' }, [user]],
    ['token expired', { enabled: false, enrollmentExpiresAt: '2026-06-15T11:00:00' }, [user]],
    ['ended', { enabled: false, expiresAt: '2026-06-15T12:00:00' }, []],
    ['switched off', { enabled: false, expiresAt: '2026-06-15T13:00:00' }, []],
    ['user disabled or missing', {}, [{ ...user, enabled: false }]],
    ['user disabled or missing', {}, []],
    ['valid', { expiresAt: '2026-06-15T13:00:00', enrollmentExpiresAt: null }, [user]],
  ])('states "%s" for %j', (state, change, users) => {
    const [row] = toApiKeyRows([{ ...key, ...change }], users, now);

    expect(row.state).toBe(state);
  });

  it('names the owner by name and id, and an owner who is gone by id', () => {
    const rows = toApiKeyRows([key, { ...key, id: 11, userId: 7 }], [user], now);

    expect(rows.map((row) => row.userLabel)).toEqual(['Toni (id 1)', 'Unknown user (7)']);
  });
});

describe('isLastValidAdminKey', () => {
  const lastAdmin = (others: ApiKeyDetails[], subject: ApiKeyDetails = key) => {
    const rows = toApiKeyRows([subject, ...others], [user], now);
    return isLastValidAdminKey(rows[0], rows);
  };

  it('is true when every other key is not admin or not valid', () => {
    expect(lastAdmin([
      { ...key, id: 11, permissions: ['read', 'write'] },
      { ...key, id: 12, enabled: false },
      { ...key, id: 13, expiresAt: '2026-06-01T00:00:00' },
    ])).toBe(true);
  });

  it('is false while another valid admin key exists', () => {
    expect(lastAdmin([])).toBe(true);
    expect(lastAdmin([{ ...key, id: 11 }])).toBe(false);
  });

  it('is false for a key that is not a valid admin key itself', () => {
    expect(lastAdmin([])).toBe(true);
    expect(lastAdmin([], { ...key, permissions: ['read'] })).toBe(false);
    expect(lastAdmin([], { ...key, enabled: false })).toBe(false);
  });
});
