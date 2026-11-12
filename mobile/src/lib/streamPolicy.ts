/**
 * The rules a job's live stream keeps (`jobStream.ts`), pure so they are testable. The API tells the phone
 * what a running job is doing (`GET /api/transcriptions/jobs/{id}/events`: `ready`, `job`, `ended`, a ping
 * every 20 s) instead of being asked every few seconds; these numbers say how long silence is tolerated,
 * how soon a dropped stream is opened again, and when the phone gives up holding one and asks instead.
 */

/** Waits before each reopening after a stream fails, by how many have failed in a row; the last one repeats. */
export const RECONNECT_DELAYS_MS: readonly number[] = [1_000, 2_000, 5_000, 10_000, 30_000];

/** Streams that must fail in a row before the job is also read on a timer (`jobFallbackPollMs`). */
export const FALLBACK_AFTER_FAILURES = 3;

/** Nothing at all for this long (the server pings every 20 s) is a dead connection: abort and reopen. */
export const WATCHDOG_MS = 45_000;

/** No word about a running job for this long: read it once, in case its end was missed. */
export const QUIET_CHECK_MS = 90_000;

/** A stream's text is kept by XMLHttpRequest as it grows; past this many characters it is opened afresh. */
export const MAX_STREAM_CHARS = 256 * 1024;

export function reconnectDelayMs(failuresInARow: number): number {
  const i = Math.min(Math.max(failuresInARow, 1), RECONNECT_DELAYS_MS.length) - 1;
  return RECONNECT_DELAYS_MS[i];
}

export function shouldFallBack(failuresInARow: number): boolean {
  return failuresInARow >= FALLBACK_AFTER_FAILURES;
}

/** Done or failed, in any spelling the API has used (the enum's number, its name, camelCase). */
export function isTerminalStatus(status: unknown): boolean {
  return status === 2 || status === 3 || status === "done" || status === "Done" || status === "failed" || status === "Failed";
}

// ── A Notes conversation's stream (`assistantStream.ts`: `GET /api/assistant/conversations/{id}/events`) ──────────────

/** Once a conversation's stream fails to open, the conversation is read at once and then this often instead. */
export const CONVERSATION_READ_MS = 15_000;

/** A stream that ends sooner than this after it was asked for did not open: a refusal, not the server's ten minutes. */
export const OPENED_AND_CLOSED_MS = 5_000;

/**
 * What follows the end of a conversation's stream: "reopen" for one the server closed after its ten minutes (200, and
 * open a while), "read" (on the timer) for anything else: a refusal (404 while Notes is off, 429 `JOB_STREAMS_FULL`,
 * 401), no answer (0), or a 200 that ended as it opened, which would otherwise be asked for again and again at once.
 */
export function afterConversationStream(status: number, openForMs: number): "reopen" | "read" {
  return status === 200 && openForMs >= OPENED_AND_CLOSED_MS ? "reopen" : "read";
}
