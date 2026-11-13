/**
 * What the phone's Notes screen (`screens/AssistantScreen`) shows, decided here so it is tested
 * (`assistantScreen.test.ts`), as the web's Notes view decides it (`web-site/assets/assistant-view.js` renderCompose,
 * renderOut):
 *
 *   notesScreen()  the body (Notes off, the home loading or not read, the open conversation, or a new one: the first
 *                  visit's "What Notes can do", the past conversations, a sheet's questions) and what takes the message
 *                  box's place: switched off or paused on the account first (the API's sentence and Chat with us), then
 *                  out of credits (a free account is told Notes is part of Pro; a Pro member when the month's come back,
 *                  and is never offered anything to buy: the phone sells nothing), then the day's limit.
 *   landedTurn()   a message whose send failed or went unanswered, found in the thread read after it: it was taken all
 *                  the same, so it is never sent twice (the send has no Idempotency-Key).
 *   readForCheck() what a read of the thread says of such a message: there (no Try again), surely not taken (a read
 *                  `LANDING_WAIT_MS` after the failure without it), or not yet known (the check stays, and Try again
 *                  reads again first and sends only if it is still not there).
 *
 * Pure: assistantAnswer's helpers are handed in (`import * as answers from "./assistantAnswer"`), as Fix a note is
 * handed to them, so this runs under `node --test` as it is.
 */
import type { AssistantHome, AssistantTurn } from "../api/types";
import type * as Answers from "./assistantAnswer";

/** The helpers of `lib/assistantAnswer` this reads: hand in the module itself. */
export type NotesAnswers = Pick<typeof Answers, "restriction" | "dayDone" | "usedUp">;

/** A free account whose credits are spent: the box gives way to this and the app's own Upgrade (Pro through the app). */
export const UPSELL_TITLE = "Notes is part of Pro";
export const UPSELL_LINE = "Your free credits were a one-time taste. Pro comes with Notes credits every month.";
/** The day's credits or messages are spent: the box stays, Send does not. */
export const DAY_LIMIT_LINE = "That's as much as Notes answers in one day. Ask again tomorrow.";
/** Claude is not set up. */
export const COMING_SOON_PILL = "Coming soon";
export const COMING_SOON_LINE = "Notes, our music assistant, is on its way.";
/** The home or a read answered `ASSISTANT_OFF`. */
export const OFF_LINE = "Notes isn't available right now.";

export type NotesBody =
  /** Notes is switched off, or this account let out: one line, and the ways in hide. */
  | { kind: "off" }
  /** Claude is not set up: Notes is on its way. Only "What Notes can do", blurred, under a "Coming soon" pill. */
  | { kind: "comingSoon" }
  /** The home (credits, conversations) not read yet. */
  | { kind: "loading" }
  /** The home could not be read: its error and Try again. */
  | { kind: "failed" }
  /** A conversation is open: its turns. */
  | { kind: "thread" }
  /**
   * A new conversation, not yet sent: "What Notes can do" on the first visit (`intro`), the past conversations to open
   * or delete when it is about no sheet (`conversations`), the sheet's questions when it is (`sheet`).
   */
  | { kind: "draft"; intro: boolean; conversations: boolean; sheet: boolean };

export type NotesBox =
  /** The message box. */
  | { kind: "box" }
  /** The box, with Send off and the day's line. */
  | { kind: "dayLimit"; line: string }
  /** A free account out of credits: "Notes is part of Pro" and Upgrade. */
  | { kind: "upsell"; title: string; line: string }
  /** A Pro member out of credits: when they come back, and nothing more. */
  | { kind: "usedUp"; line: string }
  /** Switched off on the account by an admin: the API's sentence and Chat with us. */
  | { kind: "blocked"; text: string }
  /** Paused on the account: the API's sentence, when it lifts (null when not known) and Chat with us. */
  | { kind: "paused"; text: string; when: string | null; until: Date | null }
  /** Notes is off: nothing. */
  | { kind: "none" };

export interface NotesScreenInput {
  home: Pick<AssistantHome, "credits" | "restriction" | "messagesLeftToday" | "comingSoon"> | null;
  /** The home or a read answered `ASSISTANT_OFF`. */
  off: boolean;
  /** The home's last read failed (and none is held). */
  homeFailed: boolean;
  /** The open conversation, or null for a new one. */
  conversationId: string | null;
  /** The sheet a new conversation is about ("Ask Notes about this sheet"), or null. */
  sheetId: string | null;
  /** "What Notes can do" was shown on an earlier visit (`nf.notes.intro`). */
  introSeen: boolean;
  /**
   * Arrived from Record › Sheet music with a page, sent at once: the intro is not shown for that moment, so it is not
   * counted as seen and the next visit shows it.
   */
  arrivingWithPage?: boolean;
}

export function notesScreen(
  input: NotesScreenInput,
  answers: NotesAnswers,
  now: Date = new Date(),
): { body: NotesBody; box: NotesBox } {
  if (input.off) return { body: { kind: "off" }, box: { kind: "none" } };
  const home = input.home;
  // Before any other case (restriction, credits, an open conversation): there is no chat to have.
  if (home?.comingSoon) return { body: { kind: "comingSoon" }, box: { kind: "none" } };
  const body: NotesBody = input.conversationId
    ? { kind: "thread" }
    : !home
      ? { kind: input.homeFailed ? "failed" : "loading" }
      : { kind: "draft", intro: !input.introSeen && !input.arrivingWithPage, conversations: !input.sheetId, sheet: !!input.sheetId };
  return { body, box: boxFor(home, answers, now) };
}

/** What the box gives way to, in the web's order: held, then out of credits, then the day's limit. */
function boxFor(home: NotesScreenInput["home"], answers: NotesAnswers, now: Date): NotesBox {
  // Not read yet: the box, and the send answers for itself.
  if (!home) return { kind: "box" };
  const held = answers.restriction(home.restriction, now);
  if (held) {
    return home.restriction?.blocked
      ? { kind: "blocked", text: held.text }
      : { kind: "paused", text: held.text, when: held.when, until: held.until };
  }
  const credits = home.credits;
  if (credits && credits.remaining <= 0) {
    return credits.pro
      ? { kind: "usedUp", line: answers.usedUp(credits) }
      : { kind: "upsell", title: UPSELL_TITLE, line: UPSELL_LINE };
  }
  if (answers.dayDone(home)) return { kind: "dayLimit", line: DAY_LIMIT_LINE };
  return { kind: "box" };
}

/**
 * The turn a message made, looked for in the thread read after its send failed or went unanswered: one not among
 * `before` (the turns there when it was sent) with its words and, when a page went with it, a page. Null when it is not
 * there: then it was not taken, and Try again sends it.
 */
export function landedTurn<T extends Pick<AssistantTurn, "id" | "text" | "pageJobId">>(
  turns: readonly T[],
  before: readonly string[],
  text: string,
  withPage: boolean,
): T | null {
  const had = new Set(before), words = text.trim();
  for (let i = turns.length - 1; i >= 0; i--) {
    const t = turns[i]!;
    if (!had.has(t.id) && String(t.text ?? "").trim() === words && !!t.pageJobId === withPage) return t;
  }
  return null;
}

/**
 * How long after a send failed its message may still turn up in the thread: the server may still be storing it (a page
 * kept, its transcription submitted) when the answer is lost.
 */
export const LANDING_WAIT_MS = 30_000;

/** A message whose send failed or went unanswered, looked for in the thread before it goes again. */
export interface PendingCheck {
  /** The conversation it was sent in. */
  id: string;
  /** The turns there when it was sent. */
  before: string[];
  text: string;
  withPage: boolean;
  /** When the send failed (ms since the epoch). */
  failedAt: number;
}

export type CheckRead<T> =
  /** Taken all the same: shown in the thread, never sent again, and no Try again. The check is done. */
  | { kind: "landed"; turn: T }
  /** Not in a read begun `LANDING_WAIT_MS` or more after the failure: it was not taken. The check is done. */
  | { kind: "notTaken" }
  /**
   * Not there yet, and it may still turn up: the check stays, so every Try again reads the thread first and sends only
   * when the message is still not there.
   */
  | { kind: "notYet" };

/** What a read of the thread begun at `readAt` (ms) says of `check`'s message. */
export function readForCheck<T extends Pick<AssistantTurn, "id" | "text" | "pageJobId">>(
  check: PendingCheck,
  turns: readonly T[],
  readAt: number,
): CheckRead<T> {
  const turn = landedTurn(turns, check.before, check.text, check.withPage);
  if (turn) return { kind: "landed", turn };
  return readAt - check.failedAt >= LANDING_WAIT_MS ? { kind: "notTaken" } : { kind: "notYet" };
}
