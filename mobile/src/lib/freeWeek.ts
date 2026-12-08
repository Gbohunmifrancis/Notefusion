/**
 * A free account's trial and weekly transcriptions: how many are left and when the weekly ones come back.
 *
 * A free account's first transcriptions are its trial (`FreeTrial` in the API, 1): each has everything Pro has —
 * whole songs from a link, the voice separated, playback, Learn my part, parts — and only those that came out well
 * count. After it, a free account gets the week's free hummed or recorded transcription (`FreeTier`, 1), the sheet
 * alone; the week turns every Friday at 17:00 UTC for everyone. The API sends the moment as
 * `freeResetsAtUtc`; this shows it in the phone's own time ("Friday 1pm" in New York), never in
 * another zone's. The web app keeps its own copy in `web-site/assets/freeweek.js`. While pay per song is on
 * (`payPerSong`), the free one is a take a month instead: one, back on the first of the month (UTC), `month: true`.
 */

const DAYS = ["Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday"];

/**
 * The trial's size, only for words said before the server has: a signed-out screen, an older server. Anything shown
 * to an account takes the number from its subscription (`freeTrialTotal`).
 */
export const FREE_TRIAL_TRANSCRIPTIONS = 1;

/** What to say when the API did not send the moment (an older API): the rule itself, in UTC. */
export const FREE_RESET_FALLBACK = "Friday 17:00 UTC";

/** "6pm", "6:30pm", "12am": short, and the same whatever the phone's language. */
function clock(d: Date): string {
  const h = d.getHours();
  const m = d.getMinutes();
  return `${h % 12 || 12}${m ? `:${String(m).padStart(2, "0")}` : ""}${h < 12 ? "am" : "pm"}`;
}

/** When the free ones come back, in the phone's time: "Friday 6pm". */
export function freeResetLabel(iso: string | null | undefined): string {
  const d = iso ? new Date(iso) : null;
  if (!d || Number.isNaN(d.getTime())) return FREE_RESET_FALLBACK;
  return `${DAYS[d.getDay()]} ${clock(d)}`;
}

const MONTHS = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];

/** Pay per song: when the month's free take comes back, in the phone's time: "1 Jan, 1am". */
function monthWhen(iso: string | null | undefined): string {
  const d = iso ? new Date(iso) : null;
  if (!d || Number.isNaN(d.getTime())) return "the 1st of the month";
  return `${d.getDate()} ${MONTHS[d.getMonth()]}, ${clock(d)}`;
}

/** The subscription fields this reads (a subset of `Subscription` in api/types). */
export interface FreeWeekSource {
  trialGenerationsRemaining?: number;
  trialGenerationsTotal?: number;
  boughtTranscriptionsRemaining?: number;
  boughtTranscriptionsTotal?: number;
  freeTranscriptionsRemaining?: number;
  freeTranscriptionsPerWeek?: number;
  freeResetsAtUtc?: string | null;
  freeTrialRemaining?: number;
  freeTrialTotal?: number;
  /** Pay per song is on (the server's switch): the free one is the month's take. */
  payPerSong?: boolean;
  freeTakeAvailable?: boolean;
  freeTakeResetsAtUtc?: string | null;
}

export interface FreeWeek {
  /** This week's free ones not yet used or running. */
  left: number;
  /** Free ones a week. */
  total: number;
  /** When they come back, in the phone's time ("Friday 6pm"; with pay per song "1 Jan, 1am"). */
  back: string;
  /** Pay per song: the free one is the month's take, not the week's. */
  month?: boolean;
}

/**
 * This week's free ones (with pay per song, the month's free take) from the subscription the API returned. An API from before the weekly
 * fields only sent the totals with bought ones folded in; those are taken apart again.
 */
export function freeWeek(sub: FreeWeekSource | null | undefined): FreeWeek | null {
  if (!sub) return null;
  if (sub.payPerSong) return { left: sub.freeTakeAvailable ? 1 : 0, total: 1, back: monthWhen(sub.freeTakeResetsAtUtc), month: true };
  let total = sub.freeTranscriptionsPerWeek;
  let left = sub.freeTranscriptionsRemaining;
  if (typeof total !== "number" || total <= 0) {
    total = Math.max(0, (sub.trialGenerationsTotal ?? 0) - (sub.boughtTranscriptionsTotal ?? 0));
    left = Math.max(0, (sub.trialGenerationsRemaining ?? 0) - (sub.boughtTranscriptionsRemaining ?? 0));
  }
  return { left: Math.max(0, left ?? 0), total, back: freeResetLabel(sub.freeResetsAtUtc) };
}

export interface FreeTrial {
  /** Trial transcriptions left (0 once spent, and from an older server that has no trial). */
  left: number;
  /** The trial's size. */
  total: number;
}

/** The trial from the subscription the API returned; null without one. */
export function freeTrial(sub: FreeWeekSource | null | undefined): FreeTrial | null {
  if (!sub) return null;
  const total = typeof sub.freeTrialTotal === "number" && sub.freeTrialTotal > 0 ? sub.freeTrialTotal : FREE_TRIAL_TRANSCRIPTIONS;
  return { left: Math.max(0, Math.min(total, sub.freeTrialRemaining ?? 0)), total };
}

/** The trial while some is left: "Trial: 1 of 1 left · everything Pro has". */
export function trialLine(left: number, total: number): string {
  return `Trial: ${left} of ${total} left · everything Pro has`;
}
