/**
 * The guest preview (board l-ux-high/07): a phone with no account hums up to thirty seconds, sees the sheet, and keeps
 * it by making an account. The API's anonymous preview is the website's try-it box (`web-site/assets/preview.js`), one
 * per phone ever (`X-Device-Id`), so these rules mirror that box and the API's `PreviewLimits`. Pure
 * (`guestPreview.test.ts`); the phone's copy of a preview is `guestPreviewStore`.
 */
import type { TranscriptionResult } from "../api/types";

/** The API transcribes a preview's first thirty seconds (`PreviewLimits.Seconds`), so a guest's take stops there. */
export const GUEST_MAX_SECONDS = 30;

/** How long before the stop the line under the clock counts down. */
export const GUEST_WARN_SECONDS = 10;

/** The largest file the preview takes (`PreviewLimits.MaxUploadBytes`): a signed-in account's is 25 MB. */
export const PREVIEW_MAX_BYTES = 10 * 1024 * 1024;

/** What a guest is told of a file over it. */
export const PREVIEW_TOO_LARGE =
  "That file is over 10 MB, the free preview's limit. Create a free account to upload up to 25 MB, or choose a shorter recording.";

/** What the guest's sheet is called until an account keeps it. */
export const GUEST_PREVIEW_TITLE = "Your preview";

/** The API's refusal once this phone has had its preview, or an account has transcribed on it. */
export const PREVIEW_LIMIT_CODE = "PREVIEW_LIMIT_REACHED";

/** Whether a guest's take has run `elapsed` seconds to the cap and stops by itself. */
export function guestTakeFull(elapsed: number): boolean {
  return elapsed >= GUEST_MAX_SECONDS;
}

/** The line under the clock while a guest records: the countdown near the end, the plain hint before it. */
export function guestRecordingLine(elapsed: number): string {
  const left = Math.max(0, GUEST_MAX_SECONDS - elapsed);
  return left <= GUEST_WARN_SECONDS
    ? `Stopping in ${left}s · the free preview is ${GUEST_MAX_SECONDS} seconds`
    : "Recording · keep going to the end of the phrase";
}

/**
 * What a refused send means for the take, read as the website reads it:
 * - `used`: this phone has had its one preview (`PREVIEW_LIMIT_REACHED`), which sending again cannot change;
 * - `kept`: no answer, a timeout, too many at once or a fault on our side — the take stays, with Send it again;
 * - `said`: anything else, in the API's own words.
 */
export type PreviewRefusal = "used" | "kept" | "said";

export function previewRefusal(status: number | null | undefined, code: string | null | undefined): PreviewRefusal {
  if (code === PREVIEW_LIMIT_CODE) return "used";
  if (!status || status === 408 || status === 429 || status >= 500) return "kept";
  return "said";
}

/**
 * A preview this phone made and has not yet kept: the job, and the sheet once the guest has seen it. Kept until
 * an account is made or signed in to, which claims it and saves it to that account's Library.
 */
export interface PendingPreview {
  jobId: string;
  /** When the take was sent (ms): the kept sheet is named from it. */
  recordedAt: number;
  /** The finished sheet; null while the job is still running. */
  result: TranscriptionResult | null;
}

/** The stored preview, or null when there is none or it cannot be read. */
export function readPendingPreview(raw: string | null | undefined): PendingPreview | null {
  if (!raw) return null;
  let p: unknown;
  try {
    p = JSON.parse(raw);
  } catch {
    return null;
  }
  if (typeof p !== "object" || p === null) return null;
  const { jobId, recordedAt, result } = p as Record<string, unknown>;
  if (typeof jobId !== "string" || jobId.trim() === "") return null;
  if (typeof recordedAt !== "number" || !Number.isFinite(recordedAt)) return null;
  const sheet =
    typeof result === "object" && result !== null && Array.isArray((result as TranscriptionResult).notes)
      ? (result as TranscriptionResult)
      : null;
  return { jobId, recordedAt, result: sheet };
}

/**
 * What the kept sheet is called, as the API names every sheet it files (`LibraryFiling.TitleFor`): the hymn it
 * recognised, else "Recording · Sun 17:10" (`when` is the take's time, `sendQueue.recordedAt`). At most 120
 * characters, as the API keeps a title.
 */
export function previewTitle(hymnTitle: string | null | undefined, when: string): string {
  const hymn = (hymnTitle ?? "").trim();
  return (hymn !== "" ? hymn : `Recording · ${when}`).slice(0, 120);
}
