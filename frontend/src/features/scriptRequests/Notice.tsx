import { DivoidApiError } from '@/types/divoid';

/** Words why a request to the service failed.
 * @param error Failure of the request.
 */
export function reasonOf(error: Error): string {
  return error instanceof DivoidApiError ? error.text : error.message;
}

/** Announces that something is still loading. */
export function Loading() {
  return <p role="status" className="text-sm text-muted-foreground">Loading…</p>;
}

/** Announces something that went wrong.
 * @param message What the reader is told.
 */
export function Failure({ message }: { message: string }) {
  return <p role="alert" className="text-sm text-destructive">{message}</p>;
}
