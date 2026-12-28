import { useEffect, useState, type Dispatch, type SetStateAction } from 'react';

/**
 * A string list kept in sessionStorage for the tab's lifetime, written after it changes.
 * @param key sessionStorage key of the list.
 * @returns The stored list, or null while nothing is stored, and its setter.
 */
export function useSessionStringArray(
  key: string,
): [string[] | null, Dispatch<SetStateAction<string[] | null>>] {
  const [values, setValues] = useState<string[] | null>(() => load(key));

  useEffect(() => {
    if (values !== null) save(key, values);
  }, [key, values]);

  return [values, setValues];
}

/**
 * Appends the values a list does not hold yet.
 * @param list Current list.
 * @param values Candidates, which may repeat or already be listed.
 * @returns A new list, or `list` itself when there is nothing to append.
 */
export function appendUnseen(list: string[], values: readonly string[]): string[] {
  const unseen = values.filter((v) => !list.includes(v));
  return unseen.length === 0 ? list : [...list, ...new Set(unseen)];
}

function load(key: string): string[] | null {
  try {
    const raw = sessionStorage.getItem(key);
    if (raw) {
      const parsed: unknown = JSON.parse(raw);
      if (Array.isArray(parsed) && parsed.every((v): v is string => typeof v === 'string')) {
        return parsed;
      }
    }
  } catch {
    return null;
  }
  return null;
}

function save(key: string, values: string[]): void {
  try {
    sessionStorage.setItem(key, JSON.stringify(values));
  } catch {
    return;
  }
}
