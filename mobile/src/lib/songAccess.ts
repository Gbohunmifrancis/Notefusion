/**
 * Pay per song: what a sheet shows of itself, and the lines that say so (the API's `access`, `SongAccessDto`). A copy of
 * web-site/assets/song-access.js (the same tests, then the phone's own few): keep the two in step.
 *
 * While the server's Pricing:PayPerSong switch is on, a free account's take comes back as one of:
 *   whole     everything (Pro, a choir seat, a gift, or a song unlocked with a credit)
 *   freePart  the month's free take: its first 30 seconds as a sheet, the rest hidden until unlocked
 *   locked    any other take: nothing shown until unlocked
 *   rough     a take under the accuracy floor: every note, kept free, playback locked as today
 *   legacy    made before the switch, or any job while it is off: today's rules for good
 * and a visitor's take, before sign-up, is `hidden` (the job answer carries no result at all).
 */
import type { SongAccessDto } from "../api/types";
import { audioTimeOfBeat, type BeatClock, type ClockNote } from "./backingClock.ts";

export type SongState = SongAccessDto["state"] | "hidden";

const STATES: Record<string, true> = { whole: true, freePart: true, locked: true, rough: true, legacy: true };
const MONTHS = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];

type Access = SongAccessDto | null | undefined;

/** A job's (or saved sheet's) state; anything unknown or missing reads as legacy, today's rules. */
export function state(job: { access?: Access; hidden?: boolean } | null | undefined): SongState {
  if (!job) return "legacy";
  if (job.hidden) return "hidden";
  const s = job.access?.state;
  return s && STATES[s] ? s : "legacy";
}

/** A sheet that is short of its song: the free part or the locked take. A rough sheet keeps every note. */
export function isCut(access: Access): boolean {
  const s = access?.state;
  return s === "freePart" || s === "locked";
}

/** 112 → "1:52". */
export function clock(sec: number | null | undefined): string {
  const t = Math.max(0, Math.round(sec || 0));
  const m = Math.floor(t / 60);
  const s = t % 60;
  return `${m}:${s < 10 ? "0" : ""}${s}`;
}

/** What Unlock this song gives, for the bar under a cut sheet; null when nothing is cut. */
export function unlockLine(access: Access): string | null {
  if (!access || !isCut(access)) return null;
  const hidden = Math.round(access.hiddenSeconds || 0);
  if (access.state === "freePart") {
    return hidden >= 1 ? `${clock(hidden)} more of this song, its playback and the parts` : "This song's playback and the parts";
  }
  return hidden >= 1 ? `All ${clock(hidden)} of this song, its playback and the parts` : "This song, its playback and the parts";
}

/** "1 Jan, 1am" in time zone `tz` (the phone's own when left out). */
export function moment(iso: string | null | undefined, tz?: string): string | null {
  const d = iso ? new Date(iso) : null;
  if (!d || Number.isNaN(d.getTime())) return null;
  const parts: Record<string, string> = {};
  try {
    new Intl.DateTimeFormat("en-GB", {
      timeZone: tz || undefined,
      day: "numeric",
      month: "numeric",
      hour: "numeric",
      minute: "numeric",
      hourCycle: "h23",
    })
      .formatToParts(d)
      .forEach((p) => {
        parts[p.type] = p.value;
      });
  } catch {
    return null;
  }
  const h = Number(parts.hour) % 24;
  const m = Number(parts.minute);
  return (
    `${Number(parts.day)} ${MONTHS[Number(parts.month) - 1]}, ` +
    `${h % 12 || 12}${m ? `:${String(m).padStart(2, "0")}` : ""}${h < 12 ? "am" : "pm"}`
  );
}

/** The subscription fields these lines read. */
export interface PayPerSongSource {
  payPerSong?: boolean;
  isActive?: boolean;
  freeTakeAvailable?: boolean;
  freeTakeResetsAtUtc?: string | null;
  freeTakeSeconds?: number;
  songCredits?: number;
  lockedTakesLeftToday?: number;
}

/** Pay per song is on and this account is free: the month's free take and Unlock this song apply to it. */
export function freeAccount(sub: PayPerSongSource | null | undefined): boolean {
  return !!(sub && sub.payPerSong && !sub.isActive);
}

/** The month's free take, while pay per song is on for a free account: there to use, or when it comes back. */
export function freeTakeLine(sub: PayPerSongSource | null | undefined, tz?: string): string | null {
  if (!sub || !freeAccount(sub)) return null;
  if (sub.freeTakeAvailable) return `This month's free take shows its first ${sub.freeTakeSeconds || 30} seconds`;
  const back = moment(sub.freeTakeResetsAtUtc, tz);
  return back ? `Next free take ${back}` : "Next free take on the 1st of the month";
}

/**
 * The day's cap on locked takes (3 a rolling day), said only once it is reached. The API sends no moment for the cap's
 * turn (it rolls with each take), so the line says "tomorrow" rather than a time.
 */
export function lockedLimitLine(sub: PayPerSongSource | null | undefined): string | null {
  if (!sub || !freeAccount(sub) || (sub.lockedTakesLeftToday == null ? 1 : sub.lockedTakesLeftToday) > 0) return null;
  return "You've sent 3 songs to unlock today. Unlock one of them, or send more tomorrow";
}

/**
 * The song's extras are open to a free account (four parts, Learn my part, the backing, MIDI and MusicXML, hand fixes):
 * the owner's `access.extrasOpen`, true only for a song unlocked with a credit and the sheet its one Trim made. A sheet
 * whole for any other reason keeps today's rules, so this is never read off the state.
 */
export function extrasOpen(access: Access): boolean {
  return !!(access && access.extrasOpen === true);
}

/**
 * The month's free take comes with its four parts, written under the free part by the server: read in solfa, never
 * played (its tune plays after an ad; the parts and Learn my part come with Unlock this song). A locked or rough take
 * keeps today's rules. The web's `partsToRead`.
 */
export function partsToRead(access: Access): boolean {
  return !!access && access.state === "freePart";
}

/** The song's one Trim is still to be had (`access.trimAvailable`); once used, Trim is Pro's as today. */
export function trimAvailable(access: Access): boolean {
  return !!(access && access.trimAvailable === true);
}

// ── The phone's own ──────────────────────────────────────────────────────────────────────────────────────────────

/** The bar's first line (as the web's #unlock-head): a locked take by its title and length, the free part by its share. */
export function unlockHead(access: Access, title: string): string | null {
  if (!access || !isCut(access)) return null;
  const total = (access.freeSeconds || 0) + (access.hiddenSeconds || 0);
  if (access.state === "locked") return `${title || "Your recording"}${total >= 1 ? ` · ${clock(total)}` : ""}`;
  return `That's the first ${clock(access.freeSeconds)}${total >= 1 ? ` of ${clock(total)}` : ""}`;
}

/** Under the button, when a song held to unlock will pay for it. */
export function creditsNote(credits: number): string | null {
  return credits > 0 ? `Uses 1 of your ${credits} song${credits === 1 ? "" : "s"} to unlock.` : null;
}

/**
 * Whether the rewarded ad may be offered for this sheet's playback: as today on a legacy sheet (or none said), and on a
 * free part or a rough sheet, where it opens the first seconds only. Never a locked take (nothing to play) or a whole one.
 */
export function rewardOffered(access: Access): boolean {
  const s = access?.state;
  return !s || s === "legacy" || s === "freePart" || s === "rough";
}

/**
 * How far playback may go once open: the first `freeSeconds` of a free part or a rough sheet (an ad opens that much
 * only, never the rest), else the whole sheet (null). Whether it is open at all is `playbackOpen`'s to say.
 */
export function playUpToSeconds(access: Access): number | null {
  if (!access) return null;
  return access.state === "freePart" || access.state === "rough" ? access.freeSeconds : null;
}

/**
 * The notes an opened playback sounds: those that start inside the first `seconds` of the recording (`playUpToSeconds`),
 * placed on the recording by the sheet's own clock; all of them when there is no limit.
 */
export function notesWithin<T extends ClockNote>(notes: readonly T[], seconds: number | null, clock: BeatClock): readonly T[] {
  if (seconds == null) return notes;
  return notes.filter((n) => audioTimeOfBeat(n.startBeat, clock) < seconds);
}

/**
 * The one cut every player on the phone takes a sheet's notes through (ruling R20): the main player, Slow & loop,
 * Rehearse, Practise this tune and the parts' mix. A free part or a rough sheet sounds the notes that start inside its
 * first `freeSeconds` once an ad has opened its playback (`playbackOpen`), and nothing before; a locked take sounds
 * nothing; a whole or legacy sheet (or none said) all of it, its lock left to `lib/playbackLock` as today.
 */
export function playableNotes<T extends ClockNote>(notes: readonly T[], access: Access, clock: BeatClock): readonly T[] {
  const s = access?.state;
  if (s === "locked") return [];
  if (s !== "freePart" && s !== "rough") return notes;
  return access!.playbackOpen ? notesWithin(notes, access!.freeSeconds, clock) : [];
}

/**
 * Learn my part and Sing it back, which play and mark a part: never on a free part, a rough sheet or a locked take
 * (none has parts, and an ad opens only the tune's first seconds), as on any locked sheet.
 */
export function learnPartOpen(access: Access): boolean {
  const s = access?.state;
  return s !== "freePart" && s !== "rough" && s !== "locked";
}
