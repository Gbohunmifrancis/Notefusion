/**
 * How a Notes answer reads on the phone: the phone's copy of the web's `web-site/assets/assistant-answer.js`, kept in
 * step with it (same words, same tests: `assistantAnswer.test.ts` ↔ `web-site/tests/assistant-answer.test.mjs`). The
 * web's Notes pack (`packToOffer`, `packLabel`) is not here: the phone sells nothing and never words a purchase.
 *
 *   segments()        an answer's text cut into words and bar chips: a chip only for a bar the answer lists and the sheet
 *                     has (bars as the staff numbers them, the pickup bar 0). The text stays text.
 *   sheetBars()       a sheet's last bar and whether it opens with a pickup, counted as Fix a note counts them.
 *   creditsLine()     the header's credits: Pro's month, or a free account's one-time ten; backOn() when Pro's comes back,
 *                     in the reader's own time; usedUp() what the box gives way to when Pro's month is spent.
 *   proposalPreview() a change Notes offered, made on the sheet on the phone before it is applied: its phrases in order
 *                     through Fix a note (`lib/sheetEdit`); the first it cannot follow makes the whole proposal one that
 *                     does not apply; asChange() words each step as the change it would make.
 *   pictureCredit()   "Photo: {author} · {licence}" under a picture.
 *   source(), https() a source as a small link and a picture's addresses: web addresses only.
 *   waiting(), stageLine(), failedLine()  a turn in progress, and a turn that ended without an answer.
 *   restriction()     what the message box gives way to while Notes is switched off or paused on the account.
 *   dayDone()         today is used up: the day's credits, or the day's messages.
 *   pageRefused()     a message with a page refused by the transcription allowance (a BILLING_* code): a Notes sentence,
 *                     never the server's offer to buy.
 *   unreported()      changes applied here whose `applied` report was lost (the thread still says offered): sent again.
 *
 * Pure, so it runs under `node --test` as it is: Fix a note is handed in (`FixANote`, the `lib/sheetEdit` module itself,
 * `import * as fixANote from "./sheetEdit"`), as the web reads `window.NfSheetEdit`.
 */
import type {
  AssistantCredits,
  AssistantHome,
  AssistantPicture,
  AssistantRestriction,
  AssistantTurn,
  NoteEvent,
} from "../api/types";
import type * as SheetEdit from "./sheetEdit";
import type { SheetContext } from "./sheetEdit";

/** Fix a note's own functions these helpers use: hand in `lib/sheetEdit` (`import * as fixANote from "./sheetEdit"`). */
export type FixANote = Pick<typeof SheetEdit, "editSheet" | "beatsPerBar" | "barCounter">;

const MONTHS = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];

// "bar 3", "Bars 5", then the rest of a list or a range: ", 4", " and 6", "–7", " to 9".
const BAR = /\b(bars?)(\s+)(\d+)|\b(pickup)\b/gi;
const MORE = /^(\s*(?:,\s*(?:and\s+|or\s+)?|and\s+|or\s+|to\s+|through\s+|&\s*|[–—-]\s*))(\d+)/i;

/** A piece of an answer's text: words, or a bar chip (`bar` set) carrying its own words. */
export interface AnswerSegment {
  text: string;
  bar?: number;
}

/**
 * `text` as [{text}] and [{bar, text}] pieces in order, the pieces' text joined being `text` itself. A bar becomes a
 * chip only when the answer lists it in `barNumbers` and the sheet has it: 1 to `sheetBarCount`, or 0 (the pickup)
 * when `hasPickup`. With no sheet known (`sheetBarCount` 0) nothing is a chip.
 */
export function segments(
  text: string | null | undefined,
  barNumbers: readonly number[] | null | undefined,
  sheetBarCount: number,
  hasPickup: boolean,
): AnswerSegment[] {
  const all = text == null ? "" : String(text);
  const listed = new Set<number>();
  for (const b of barNumbers ?? []) if (typeof b === "number" && isFinite(b)) listed.add(b);
  const last = Math.max(0, Number(sheetBarCount) || 0);
  const has = (n: number) => listed.has(n) && ((n >= 1 && n <= last) || (n === 0 && !!hasPickup && last > 0));

  const out: AnswerSegment[] = [];
  let at = 0;
  const words = (end: number) => {
    if (end <= at) return;
    const piece = all.slice(at, end), prev = out[out.length - 1];
    if (prev && prev.bar === undefined) prev.text += piece;
    else out.push({ text: piece });
    at = end;
  };
  const chip = (start: number, end: number, n: number) => {
    words(start);
    out.push({ bar: n, text: all.slice(start, end) });
    at = end;
  };

  BAR.lastIndex = 0;
  let m: RegExpExecArray | null;
  while ((m = BAR.exec(all))) {
    let end = m.index + m[0].length;
    if (m[4]) {
      if (has(0)) chip(m.index, end, 0);
      continue;
    }
    const n = Number(m[3]);
    if (has(n)) chip(m.index, end, n);
    let more: RegExpExecArray | null;
    while ((more = MORE.exec(all.slice(end)))) {
      const from = end + more[1]!.length, to = end + more[0].length, k = Number(more[2]);
      if (has(k)) chip(from, to, k);
      end = to;
    }
    BAR.lastIndex = end;
  }
  words(all.length);
  return out;
}

/** {last, pickup}: the number of a sheet's last bar and whether bar 0 (a pickup) opens it; {0, false} with no notes. */
export function sheetBars(
  notes: readonly NoteEvent[] | null | undefined,
  timeSignature: string,
  fix: Pick<FixANote, "beatsPerBar" | "barCounter">,
): { last: number; pickup: boolean } {
  if (!notes || !notes.length) return { last: 0, pickup: false };
  const barOf = fix.barCounter(notes, fix.beatsPerBar(timeSignature));
  let last = 0, pickup = false;
  for (const n of notes) {
    const b = barOf(n);
    if (b > last) last = b;
    if (b === 0) pickup = true;
  }
  return { last, pickup };
}

/** An API time as a Date in UTC: one written without its zone (as .NET writes some) is UTC all the same. */
function utc(value: string | null | undefined): Date | null {
  if (!value) return null;
  const s = String(value), d = new Date(/(Z|[+-]\d\d:?\d\d)$/i.test(s) ? s : s + "Z");
  return isNaN(d.getTime()) ? null : d;
}

/**
 * "12 of 100 credits left this month · back on 1 Dec" for Pro, "3 of your 10 free credits left" for a free account,
 * with " · 100 bought" when bought credits are left (they are spent after the allowance and never expire).
 */
export function creditsLine(credits: AssistantCredits | null | undefined): string {
  if (!credits) return "";
  const bought = Math.max(0, credits.boughtLeft | 0);
  const left = Math.max(0, (credits.remaining | 0) - bought), allowance = Math.max(0, credits.allowance | 0);
  let line = credits.pro
    ? left + " of " + allowance + " credits left this month"
    : left + " of your " + allowance + " free credits left";
  const back = backOn(credits);
  if (back) line += " · back on " + back;
  if (bought) line += " · " + bought + " bought";
  return line;
}

/**
 * When Pro's month of credits comes back, as "1 Dec", in the reader's own time: the month turns at midnight UTC, the
 * evening before west of London ("30 Nov" in New York). Null for a free account.
 */
export function backOn(credits: Pick<AssistantCredits, "pro" | "resetsAtUtc"> | null | undefined): string | null {
  const d = credits && credits.pro ? utc(credits.resetsAtUtc) : null;
  return d ? d.getDate() + " " + MONTHS[d.getMonth()] : null;
}

/** What the message box gives way to when a Pro member has spent the month's credits (and has none bought left). */
export function usedUp(credits: Pick<AssistantCredits, "pro" | "resetsAtUtc"> | null | undefined): string {
  const back = backOn(credits);
  return "You've used this month's credits. " + (back ? "They come back on " + back + "." : "They come back at the start of next month.");
}

/**
 * A proposal made on the sheet: `said` what each phrase did, `from[i]` the index in the notes given of the note now at
 * i; or the first phrase (`failed`) that cannot be followed on the sheet as it now is.
 */
export type ProposalPreview =
  | { ok: true; notes: NoteEvent[]; said: string[]; from: number[] }
  | { ok: false; failed: number; error: string };

/**
 * The proposal's `edits` (Fix a note phrases) made in order on `notes` (labelled, as the sheet shows them, on `sheet`
 * as the Result screen's Fix a note makes them). `notes` is never changed.
 */
export function proposalPreview(
  notes: readonly NoteEvent[] | null | undefined,
  sheet: SheetContext,
  edits: readonly (string | null | undefined)[] | null | undefined,
  fix: Pick<FixANote, "editSheet">,
): ProposalPreview {
  if (!edits || !edits.length) return { ok: false, failed: 0, error: "There's nothing to change." };
  let now: readonly NoteEvent[] = notes ?? [];
  let from = now.map((_, i) => i);
  const said: string[] = [];
  for (let i = 0; i < edits.length; i++) {
    const out = fix.editSheet(now, sheet, String(edits[i] ?? ""));
    if (out.error !== undefined) return { ok: false, failed: i, error: out.error || "That change can't be made." };
    const before = from;
    from = out.from.map((k) => before[k]!);
    now = out.notes;
    said.push(out.said);
  }
  return { ok: true, notes: now.slice(), said, from };
}

const DOING: Record<string, string> = { Changed: "Change", Deleted: "Delete", Moved: "Move" };
/** What Fix a note said it did ("Changed note 5 …"), as the change a card offers before it is applied ("Change note 5 …"). */
export function asChange(said: string | null | undefined): string {
  return String(said ?? "").replace(/^(Changed|Deleted|Moved)\b/, (w) => DOING[w]!);
}

/** The line under a picture: "Photo: {author} · {licence}", either left out when it is not known. */
export function pictureCredit(picture: Partial<AssistantPicture> | null | undefined): string {
  const p = picture ?? {};
  const parts = [p.author, p.licence].map((s) => String(s ?? "").replace(/\s+/g, " ").trim()).filter((s) => s);
  return "Photo: " + (parts.length ? parts.join(" · ") : "Wikimedia Commons");
}

/** `url` when it is an https address (a picture's image and its page), else null. */
export function https(url: unknown): string | null {
  try {
    const u = new URL(String(url));
    return u.protocol === "https:" ? u.href : null;
  } catch {
    return null;
  }
}

/**
 * A source as a small link, {href, label}: "Wikipedia · Amazing Grace", "NoteFusion · amazing grace",
 * "hymnary.org · how great thou art". Null for anything that is not a web address.
 */
export function source(url: unknown): { href: string; label: string } | null {
  let u: URL;
  try {
    u = new URL(String(url));
  } catch {
    return null;
  }
  if (u.protocol !== "https:" && u.protocol !== "http:") return null;
  let host = u.hostname.replace(/^www\./, "");
  const last = u.pathname.split("/").filter(Boolean).pop() ?? "";
  let page: string;
  try {
    page = decodeURIComponent(last);
  } catch {
    page = last;
  }
  page = page.replace(/_/g, " ");
  if (/(^|\.)wikipedia\.org$/.test(host)) host = "Wikipedia";
  else if (/(^|\.)notefusion\.studio$/.test(host)) {
    host = "NoteFusion";
    page = page.replace(/-/g, " ");
  }
  return { href: u.href, label: page ? host + " · " + page : host };
}

type TurnState = Pick<AssistantTurn, "status"> & Partial<Pick<AssistantTurn, "stage" | "errorCode">>;

/** A turn not yet answered or failed. */
export function waiting(turn: Pick<AssistantTurn, "status"> | null | undefined): boolean {
  return !!turn && (turn.status === "queued" || turn.status === "running");
}

/** What a turn in progress is doing: its stage (the server's words), else where it stands. */
export function stageLine(turn: TurnState | null | undefined): string {
  if (turn && turn.stage) return String(turn.stage);
  return turn && turn.status === "queued" ? "Waiting to start…" : "Thinking it over…";
}

const FAILED: Record<string, string> = {
  ASSISTANT_STALLED: "That answer didn't finish. Nothing was charged; please ask again.",
  ASSISTANT_TOO_LONG: "That needed more steps than Notes takes for one answer. Nothing was charged; try asking in smaller parts.",
  ASSISTANT_NOT_READ: "That page couldn't be read into a sheet. Nothing was charged; try a sharper photo.",
  ASSISTANT_STILL_READING: "That page is still being read. Nothing was charged; the sheet will be in your Library when it's ready.",
  // Never "ask again": a declined request counts toward a pause, and a blocked or paused account cannot send.
  AI_DECLINED: "Notes can't help with that request. Nothing was charged.",
  ASSISTANT_BLOCKED: "This message wasn't sent: Notes is switched off on your account. Nothing was charged.",
  ASSISTANT_PAUSED: "This message wasn't sent: Notes is paused on your account for now. Nothing was charged.",
};
/** Why a turn ended without an answer, and that it cost nothing (a failed turn never does). */
export function failedLine(turn: Partial<Pick<AssistantTurn, "errorCode">> | null | undefined): string {
  const code = turn?.errorCode;
  return (code && Object.prototype.hasOwnProperty.call(FAILED, code) && FAILED[code])
    || "Notes couldn't answer that. Nothing was charged; please ask again.";
}

// The API's own sentences (AssistantErrors.Blocked and .Paused), word for word.
const BLOCKED = "Notes is switched off on your account. If you think that's a mistake, chat with us.";
const PAUSED = "Notes is paused on your account for now. If you think that's a mistake, chat with us.";
const DAYS = ["Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday"];

/** "6pm", "6:30pm", "12am" in the reader's own time, as `lib/freeWeek` writes it. */
function clock(d: Date): string {
  const h = d.getHours(), m = d.getMinutes();
  return (h % 12 || 12) + (m ? ":" + String(m).padStart(2, "0") : "") + (h < 12 ? "am" : "pm");
}

/**
 * What the message box says while Notes is switched off or paused: the API's own sentence (`text`), and for a pause
 * when it lifts in the reader's own time (`when`, "You can ask Notes again at 6:30pm today.") and that moment (`until`).
 */
export interface NotesRestriction {
  text: string;
  when: string | null;
  until: Date | null;
}

/**
 * While Notes is switched off or paused on the account (the home's `restriction`, else null): the sentence, and for a
 * pause when it lifts ("… at 6:30pm today.", "… at 9am tomorrow.", "… on Friday at 9am."); `when` and `until` null when
 * it is not known or already past. A block wins over a pause, as the send decides. Null when Notes is neither.
 */
export function restriction(
  r: Partial<AssistantRestriction> | null | undefined,
  now?: Date,
): NotesRestriction | null {
  if (!r || (!r.blocked && !r.paused)) return null;
  if (r.blocked) return { text: BLOCKED, when: null, until: null };
  const until = utc(r.pausedUntilUtc), at = now ?? new Date();
  if (!until || until.getTime() <= at.getTime()) return { text: PAUSED, when: null, until: null };
  const day = (d: Date) => new Date(d.getFullYear(), d.getMonth(), d.getDate()).getTime();
  const days = Math.round((day(until) - day(at)) / 864e5);
  const lifts = days === 0 ? "at " + clock(until) + " today"
    : days === 1 ? "at " + clock(until) + " tomorrow"
    : "on " + DAYS[until.getDay()] + " at " + clock(until);
  return { text: PAUSED, when: "You can ask Notes again " + lifts + ".", until };
}

/**
 * Today is used up, so the box says so instead of sending: the day's credits (`credits.dailyLeft`) or the day's messages
 * (the home's `messagesLeftToday`, null or absent while there is no cap) are gone.
 */
export function dayDone(
  home: { credits?: Pick<AssistantCredits, "dailyLeft"> | null; messagesLeftToday?: AssistantHome["messagesLeftToday"] } | null | undefined,
): boolean {
  const credits = home?.credits;
  return (!!credits && credits.dailyLeft <= 0) || (!!home && home.messagesLeftToday === 0);
}

const PAGE_REFUSED = "Reading a page uses one of your transcriptions, and none is left this week.";

/**
 * A message with a page refused with `code`: a page is also transcribed, on the transcription's own allowance, so a
 * BILLING_* refusal (the week's free one spent) is said in Notes' words, never as the server's offer to buy a song.
 * Null for any other code: the API's own sentence stands.
 */
export function pageRefused(code: string | null | undefined): string | null {
  return /^BILLING_/.test(String(code ?? "")) ? PAGE_REFUSED : null;
}

/**
 * The proposals in `turns` this screen applied (`decided[id]` "applied") whose report never reached the API: the thread
 * still says "offered". Their `applied` is sent again on the read that finds them, so a later visit never offers Apply
 * on a sheet already changed.
 */
export function unreported(
  turns: readonly Pick<AssistantTurn, "answer">[] | null | undefined,
  decided: Readonly<Record<string, string>> | null | undefined,
): string[] {
  const out: string[] = [];
  for (const t of turns ?? []) {
    for (const p of t?.answer?.proposals ?? []) {
      if (p?.status === "offered" && decided?.[p.id] === "applied") out.push(p.id);
    }
  }
  return out;
}
