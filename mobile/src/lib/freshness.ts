/**
 * How long a read of something the server holds is good for, so a screen coming back into focus does not ask again
 * for what it was told a moment ago (the library list, the practice progress, the membership). A read is fresh for
 * `maxAgeMs`, and stale at once when something is known to have changed. Pure (`freshness.test.ts`).
 */
export interface Freshness {
  /** Whether the last read is still good: read within `maxAgeMs`, and nothing changed since. */
  fresh(now?: number): boolean;
  /** Taken as a read is asked for, and handed back to `answered`. */
  asking(): number;
  /** The read asked for at `asked` came back. One overtaken by a change is not counted: it may be the old answer. */
  answered(asked: number, now?: number): void;
  /** Something changed (a save, a finished job, a pull to refresh, another account): the next read asks. */
  stale(): void;
}

export function freshness(maxAgeMs: number): Freshness {
  let readAt: number | null = null;
  let changes = 0;
  return {
    fresh: (now = Date.now()) => readAt !== null && now - readAt >= 0 && now - readAt < maxAgeMs,
    asking: () => changes,
    answered: (asked, now = Date.now()) => {
      if (asked === changes) readAt = now;
    },
    stale: () => {
      changes += 1;
      readAt = null;
    },
  };
}

/** Home's and the Library's list of sheets. */
export const LIBRARY_FRESH_MS = 45_000;
/** Home's practice progress (the streak and XP chip, Doh's card). */
export const PROGRESS_FRESH_MS = 60_000;
/**
 * Home's read of the practice progress. Here, not on the screen, so a marked take anywhere in the app
 * (`api/endpoints` `marked`) makes Home ask again on its next visit.
 */
export const practiceProgressFresh = freshness(PROGRESS_FRESH_MS);
/** The membership, when the app comes forward with no checkout in flight. */
export const SUBSCRIPTION_FRESH_MS = 3 * 60_000;
