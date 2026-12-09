/**
 * Write a song and Practice grooves, the rules: the phone's copy of the web's `web-site/assets/write-song.js`, held to
 * the same tests (`writeSong.test.ts`). The screen is screens/WriteSongScreen; the groove's sheet is
 * components/result/GrooveSheet.
 *
 * The form's limits are the API's own (src/NoteFusion.Application/Music/MusicDtos.cs SongRequestDto, checked again
 * there): words or an idea is enough; an idea, when given, is 3 to 500 characters; words at most 2,000; a custom style's
 * words at most 200. Switched off it is "soon" and nothing is sent.
 */
import type { MusicHome, SongRequest } from "../api/types";

export const LIMITS = { WORDS_MAX: 2000, IDEA_MIN: 3, IDEA_MAX: 500, STYLE_TEXT_MAX: 200, FEEL_TEXT_MAX: 200 } as const;
export const CUSTOM = "custom";
export const CHOICES = {
  language: ["en", "yo"],
  voice: ["female", "male"],
  pace: ["slow", "medium", "lively"],
  length: ["short", "full"],
  meter: ["4/4", "3/4"],
} as const;
/** The stages a song moves through, in order (the API's MusicSongDto.Stage). */
export const STAGES = ["writing", "composing", "reading", "ready"] as const;

/** The form as the screen holds it: every field a string, as typed or picked. */
export interface SongForm {
  idea: string;
  words: string;
  language: string;
  style: string;
  styleText: string;
  voice: string;
  pace: string;
  length: string;
  meter: string;
}

export type FormErrors = Partial<Record<keyof SongForm, string>>;

/** A fresh form: female, medium, short, 4/4, English, no style picked yet (the screen picks the first preset). */
export const EMPTY_FORM: SongForm = {
  idea: "",
  words: "",
  language: "en",
  style: "",
  styleText: "",
  voice: "female",
  pace: "medium",
  length: "short",
  meter: "4/4",
};

function text(v: unknown): string {
  return typeof v === "string" ? v.trim() : "";
}

/** The form's own rules. */
export function validate(form: Partial<SongForm> | null | undefined): { ok: boolean; errors: FormErrors } {
  const f = form ?? {};
  const errors: FormErrors = {};
  const idea = text(f.idea);
  const words = typeof f.words === "string" ? f.words : "";
  if (!idea && !text(words)) errors.idea = "Describe the song, or write its words.";
  else if (idea && (idea.length < LIMITS.IDEA_MIN || idea.length > LIMITS.IDEA_MAX))
    errors.idea = `Describe the song in ${LIMITS.IDEA_MIN} to ${LIMITS.IDEA_MAX} characters.`;
  if (words.length > LIMITS.WORDS_MAX) errors.words = "Words are at most 2,000 characters.";
  if (!f.style) errors.style = "Pick a style.";
  else if (f.style === CUSTOM) {
    const style = text(f.styleText);
    if (!style) errors.styleText = "Say what style you want.";
    else if (style.length > LIMITS.STYLE_TEXT_MAX) errors.styleText = "A style is at most 200 characters.";
  }
  (Object.keys(CHOICES) as (keyof typeof CHOICES)[]).forEach((k) => {
    if (!(CHOICES[k] as readonly string[]).includes(f[k] ?? "")) errors[k] = "Pick one.";
  });
  return { ok: Object.keys(errors).length === 0, errors };
}

/** What POST /api/music/songs is sent: trimmed, a preset's style words left out. */
export function requestBody(form: SongForm): SongRequest {
  return {
    words: text(form.words) || null,
    idea: text(form.idea),
    language: form.language as SongRequest["language"],
    style: form.style,
    styleText: form.style === CUSTOM ? text(form.styleText) || null : null,
    voice: form.voice as SongRequest["voice"],
    pace: form.pace as SongRequest["pace"],
    length: form.length as SongRequest["length"],
    meter: form.meter as SongRequest["meter"],
  };
}

export type Gate = "soon" | "signin" | "form" | "month" | "pro";

/** What the screen shows: switched off, a visitor, the form, Pro's month used, a free account's try used. */
export function gate(home: MusicHome | null | undefined): Gate {
  if (!home || !home.enabled) return "soon";
  if (!home.signedIn) return "signin";
  if (home.pro) return (home.songsLeft ?? 0) > 0 ? "form" : "month";
  return home.trialSong === true && (home.songsLeft == null || home.songsLeft > 0) ? "form" : "pro";
}

/** Send may go: the screen shows the form and the form keeps its rules. */
export function canSend(home: MusicHome | null | undefined, form: SongForm): boolean {
  return gate(home) === "form" && validate(form).ok;
}

/** "7 of 10 songs left this month", "Your free song", "Coming soon". */
export function allowanceLine(home: MusicHome | null | undefined): string {
  const g = gate(home);
  if (g === "soon" || !home) return "Coming soon";
  if (g === "signin") return "One free song to try";
  if (home.pro) return `${home.songsLeft ?? 0} of ${home.songsPerMonth} songs left this month`;
  return g === "form" ? "Your free song" : "Writing songs is part of Pro";
}

export function stageWords(stage: string | null | undefined): string {
  switch (stage) {
    case "writing":
      return "Writing the words";
    case "composing":
      return "Composing the song";
    case "reading":
      return "Reading the notes";
    case "ready":
      return "Your song is ready";
    case "failed":
      return "This song didn't come out";
    default:
      return "Starting";
  }
}

/** A failed song's code in plain words. A failed song is never counted, so it says so. */
export function failureWords(code: string | null | undefined): string {
  if (code === "AI_DECLINED")
    return "We couldn't write a song from that. Try other words or another idea. It didn't count against your songs.";
  if (code === "MUSIC_REFUSED")
    return "The music couldn't be made from that. Try other words or another style. It didn't count against your songs.";
  return "Something went wrong writing this song. It didn't count against your songs, so you can try again.";
}

/** A failed groove's code in plain words. */
export function grooveFailureWords(code: string | null | undefined): string {
  if (code === "AI_DECLINED" || code === "MUSIC_REFUSED")
    return "That feel couldn't be made. Try another one. It didn't count against your grooves.";
  return "We couldn't make a groove that keeps time with this sheet. It didn't count against your grooves, so you can try again.";
}

/** "12 of 30 grooves left this month", "Your free groove". */
export function grooveLine(home: MusicHome | null | undefined): string {
  if (!home || !home.enabled) return "Coming soon";
  if (!home.signedIn) return "One free groove to try";
  if (home.pro) return `${home.groovesLeft ?? 0} of ${home.groovesPerMonth} grooves left this month`;
  return home.trialGroove === true ? "Your free groove" : "Grooves are part of Pro";
}

/** The groove is Pro's, the one free try open; switched off it is "Coming soon", never a lock. */
export function grooveLocked(home: MusicHome | null | undefined): boolean {
  return !!home && !!home.enabled && !!home.signedIn && !home.pro && home.trialGroove !== true;
}

/** Grooves are made for 4/4 and 3/4 sheets. */
export function grooveFits(meter: string | null | undefined): boolean {
  return meter === "4/4" || meter === "3/4";
}

/** The feel picked: a preset's id, or "custom" with its words (at most 200). */
export function validateFeel(pick: { feel?: string; feelText?: string } | null | undefined): {
  ok: boolean;
  errors: { feel?: string; feelText?: string };
} {
  const p = pick ?? {};
  const errors: { feel?: string; feelText?: string } = {};
  if (!p.feel) errors.feel = "Pick a feel.";
  else if (p.feel === CUSTOM) {
    const t = text(p.feelText);
    if (!t) errors.feelText = "Say what feel you want.";
    else if (t.length > LIMITS.FEEL_TEXT_MAX) errors.feelText = "A feel is at most 200 characters.";
  }
  return { ok: Object.keys(errors).length === 0, errors };
}

/**
 * Whether a sheet's band backing (and its recording) may be offered as a file: always, unless the sheet is a written
 * song, whose audio is the music partner's: then only while GET /api/music said allowDownload. Unread, unanswered or
 * anything but true is off (fail closed).
 */
export function filesOpen(f: { writtenSong?: unknown; allowDownload?: unknown } | null | undefined): boolean {
  return !(f && f.writtenSong === true) || f.allowDownload === true;
}

/** "back on 1 January": the day Pro's month of songs comes back, in the phone's own time. */
export function resetsOn(home: MusicHome | null | undefined): string {
  if (!home?.resetsAtUtc) return "next month";
  const d = new Date(home.resetsAtUtc);
  if (Number.isNaN(d.getTime())) return "next month";
  try {
    return d.toLocaleDateString(undefined, { day: "numeric", month: "long" });
  } catch {
    return "next month";
  }
}

/** A song of the account's that was not there before a send: the one the send asked for (a lost answer's retry). */
export function freshSongId(before: readonly string[], list: readonly { id: string }[] | null | undefined): string | null {
  const fresh = (list ?? []).filter((s) => !before.includes(s.id));
  return fresh.length ? fresh[0]!.id : null;
}

/** A song still on its way: followed again when the screen opens. */
export function runningSong<T extends { stage: string }>(list: readonly T[] | null | undefined): T | null {
  return (list ?? []).find((s) => s.stage !== "ready" && s.stage !== "failed") ?? null;
}
