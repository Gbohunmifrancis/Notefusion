/**
 * A song's singing score and its heard words, as the Result screen says them: a port of the web's
 * assets/song-words.js, with the same tests (songWords.test.ts).
 */
import type { Singing, SongLyrics } from "../api/types";

export function clock(sec: number): string {
  const s = Math.max(0, Math.round(Number(sec) || 0));
  return `${Math.floor(s / 60)}:${String(s % 60).padStart(2, "0")}`;
}

function seconds(n: number): string {
  const s = Math.round(Number(n) || 0);
  return s >= 60 ? clock(s) : `${s} s`;
}

/** The line under a song's sheet: how melodic it is, and what was left out; null for no score. */
/** The line for a sheet read from the instruments rather than the singing, as asked, or null. Mirrors song-words.js. */
export function instrumentsLine(result: { instruments?: boolean } | null | undefined): string | null {
  return result?.instruments
    ? "Written from the instruments, not the singing: the lead instrument lifted out of the band. Where someone sings over it, the voice can come through."
    : null;
}

export function singingLine(singing: Singing | null | undefined): string | null {
  if (!singing || typeof singing.score !== "number") return null;
  const head = `How melodic: ${singing.score}/100 · ${singing.label}.`;
  const rapped = (singing.sections ?? []).filter((s) => s.kind === "rapped");
  if (!rapped.length) return head;
  const spans = rapped.map((s) => `${clock(s.start)}–${clock(s.end)}`).join(", ");
  if (singing.sungSeconds < 8) return `${head} Most of it is rapped, so every part was written as notes; check the rapped parts.`;
  return `${head} Rapped (${spans}, ${seconds(singing.rappedSeconds)}): left out of the notes; their words are with the lyrics.`;
}

export interface WordLine {
  time: string;
  text: string;
  rapped: boolean;
}

/** The heard lines to list, in order. */
export function wordLines(lyrics: SongLyrics | null | undefined): WordLine[] {
  return (lyrics?.lines ?? []).map((l) => ({ time: clock(l.start), text: String(l.text ?? ""), rapped: l.kind === "rapped" }));
}

/** The note for sung stretches where no word was caught, or null. */
export function unheardNote(lyrics: SongLyrics | null | undefined): string | null {
  const gaps = lyrics?.unheard ?? [];
  if (!gaps.length) return null;
  const spans = gaps.slice(0, 3).map((g) => `${clock(g.start)}–${clock(g.end)}`).join(", ");
  return `Some sung words weren't caught (${spans}${gaps.length > 3 ? ", …" : ""}): lines in Yoruba, which NoteFusion can't write yet, or too unclear. Type them into the lyrics if you know them.`;
}

/** The words to start the lyrics with: the heard underlay, only when nothing has been typed. */
export function startingLyrics(typed: string | null | undefined, lyrics: SongLyrics | null | undefined): string {
  if (String(typed ?? "").trim()) return typed as string;
  return lyrics?.underlay || typed || "";
}
