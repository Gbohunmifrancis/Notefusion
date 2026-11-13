// Which Notes screen the phone shows (lib/assistantScreen): the body and what takes the message box's place, as the web's
// Notes view decides them, and a message found in the thread after its send went unanswered.
import { test } from "node:test";
import assert from "node:assert/strict";
import * as answers from "./assistantAnswer.ts";
import {
  COMING_SOON_LINE,
  DAY_LIMIT_LINE,
  LANDING_WAIT_MS,
  UPSELL_LINE,
  UPSELL_TITLE,
  landedTurn,
  notesScreen,
  readForCheck,
  type NotesScreenInput,
  type PendingCheck,
} from "./assistantScreen.ts";
import type { AssistantCredits, AssistantHome } from "../api/types";

const plain = (value: unknown) => JSON.parse(JSON.stringify(value));
const NOW = new Date("2026-11-12T10:00:00Z");

function credits(over: Partial<AssistantCredits> = {}): AssistantCredits {
  return { pro: true, remaining: 40, allowance: 100, boughtLeft: 0, resetsAtUtc: null, dailyLeft: 30, boughtTotal: 0, ...over };
}
function home(over: Partial<AssistantHome> = {}): AssistantHome {
  return { credits: credits(), conversations: [], restriction: null, messagesLeftToday: null, ...over };
}
function input(over: Partial<NotesScreenInput> = {}): NotesScreenInput {
  return { home: home(), off: false, homeFailed: false, conversationId: null, sheetId: null, introSeen: true, ...over };
}
const screen = (over: Partial<NotesScreenInput> = {}) => plain(notesScreen(input(over), answers, NOW));

test("Notes switched off shows one line and no box, whatever else is known", () => {
  assert.deepEqual(screen({ off: true }), { body: { kind: "off" }, box: { kind: "none" } });
  assert.deepEqual(screen({ off: true, conversationId: "c1", home: null }), { body: { kind: "off" }, box: { kind: "none" } });
});

test("before the home is read: loading, or its error once it fails; the box stays and the send answers for itself", () => {
  assert.deepEqual(screen({ home: null }), { body: { kind: "loading" }, box: { kind: "box" } });
  assert.deepEqual(screen({ home: null, homeFailed: true }), { body: { kind: "failed" }, box: { kind: "box" } });
});

test("an open conversation is its thread, read or not", () => {
  assert.deepEqual(screen({ conversationId: "c1" }).body, { kind: "thread" });
  assert.deepEqual(screen({ conversationId: "c1", home: null }).body, { kind: "thread" });
});

test("the first visit shows What Notes can do once; a new conversation lists the past ones, or a sheet's questions", () => {
  assert.deepEqual(screen({ introSeen: false }).body, { kind: "draft", intro: true, conversations: true, sheet: false });
  assert.deepEqual(screen().body, { kind: "draft", intro: false, conversations: true, sheet: false });
  assert.deepEqual(screen({ sheetId: "s1" }).body, { kind: "draft", intro: false, conversations: false, sheet: true });
  assert.deepEqual(screen({ sheetId: "s1", introSeen: false }).body, { kind: "draft", intro: true, conversations: false, sheet: true });
});

test("arriving with a page (sent at once) does not show What Notes can do, so it is not counted as seen", () => {
  assert.deepEqual(screen({ introSeen: false, arrivingWithPage: true }).body, { kind: "draft", intro: false, conversations: true, sheet: false });
  assert.deepEqual(screen({ introSeen: false, arrivingWithPage: false }).body, { kind: "draft", intro: true, conversations: true, sheet: false });
});

test("with credits left, the message box", () => {
  assert.deepEqual(screen().box, { kind: "box" });
  // A free account's one-time ten, and a Pro member's month spent with bought credits left (they are spent after it).
  assert.deepEqual(screen({ home: home({ credits: credits({ pro: false, remaining: 3, allowance: 10 }) }) }).box, { kind: "box" });
  assert.deepEqual(screen({ home: home({ credits: credits({ remaining: 60, boughtLeft: 60 }) }) }).box, { kind: "box" });
});

test("a free account out of credits is told Notes is part of Pro", () => {
  const out = screen({ home: home({ credits: credits({ pro: false, remaining: 0, allowance: 10 }) }) });
  assert.deepEqual(out.box, { kind: "upsell", title: "Notes is part of Pro", line: UPSELL_LINE });
  assert.equal(UPSELL_TITLE, "Notes is part of Pro");
});

test("a Pro member out of credits is told when they come back, and nothing more", () => {
  const out = screen({ home: home({ credits: credits({ remaining: 0 }) }) });
  assert.deepEqual(out.box, { kind: "usedUp", line: "You've used this month's credits. They come back at the start of next month." });
  const was = process.env.TZ;
  process.env.TZ = "Europe/London";
  try {
    const back = screen({ home: home({ credits: credits({ remaining: 0, resetsAtUtc: "2026-12-01T00:00:00Z" }) }) });
    assert.deepEqual(back.box, { kind: "usedUp", line: "You've used this month's credits. They come back on 1 Dec." });
  } finally {
    if (was === undefined) delete process.env.TZ; else process.env.TZ = was;
  }
});

test("the phone never words a purchase: no box says buy, pack, price or a currency", () => {
  const boxes = [
    screen({ home: home({ credits: credits({ pro: false, remaining: 0, allowance: 10 }) }) }).box,
    screen({ home: home({ credits: credits({ remaining: 0 }) }) }).box,
    screen({ home: home({ credits: credits({ dailyLeft: 0 }) }) }).box,
    screen({ home: home({ restriction: { blocked: true, paused: false, pausedUntilUtc: null } }) }).box,
    screen({ home: home({ restriction: { blocked: false, paused: true, pausedUntilUtc: null } }) }).box,
  ];
  for (const box of boxes) {
    assert.doesNotMatch(JSON.stringify(box), /\b(buy|bought|purchase|pack|packs|price|checkout|website)\b|\$|₦/i, JSON.stringify(box));
  }
});

test("switched off or paused on the account: the API's sentence, a pause's end, before anything about credits", () => {
  const blocked = screen({ home: home({ credits: credits({ remaining: 0 }), restriction: { blocked: true, paused: true, pausedUntilUtc: null } }) });
  assert.deepEqual(blocked.box, {
    kind: "blocked",
    text: "Notes is switched off on your account. If you think that's a mistake, chat with us.",
  });
  const paused = notesScreen(input({ home: home({ restriction: { blocked: false, paused: true, pausedUntilUtc: "2026-11-12T18:30:00Z" } }) }), answers, NOW);
  assert.equal(paused.box.kind, "paused");
  if (paused.box.kind !== "paused") return;
  assert.equal(paused.box.text, "Notes is paused on your account for now. If you think that's a mistake, chat with us.");
  assert.match(paused.box.when ?? "", /^You can ask Notes again at .+ today\.$/);
  assert.equal(paused.box.until?.toISOString(), "2026-11-12T18:30:00.000Z");
  // A pause already over (the home not read again yet) still holds the box, with no time to say.
  const over = plain(notesScreen(input({ home: home({ restriction: { blocked: false, paused: true, pausedUntilUtc: "2026-11-12T09:00:00Z" } }) }), answers, NOW));
  assert.deepEqual(over.box, { kind: "paused", text: "Notes is paused on your account for now. If you think that's a mistake, chat with us.", when: null, until: null });
});

test("the day's limit keeps the box with Send off; out of credits comes first", () => {
  assert.deepEqual(screen({ home: home({ credits: credits({ dailyLeft: 0 }) }) }).box, { kind: "dayLimit", line: DAY_LIMIT_LINE });
  assert.deepEqual(screen({ home: home({ messagesLeftToday: 0 }) }).box, { kind: "dayLimit", line: DAY_LIMIT_LINE });
  assert.deepEqual(screen({ home: home({ messagesLeftToday: 5 }) }).box, { kind: "box" });
  assert.equal(screen({ home: home({ credits: credits({ remaining: 0, dailyLeft: 0 }) }) }).box.kind, "usedUp");
  assert.equal(DAY_LIMIT_LINE, "That's as much as Notes answers in one day. Ask again tomorrow.");
});

test("a message the API did not answer is found in the thread when it was taken, so it is never sent twice", () => {
  const turn = (id: string, text: string, pageJobId: string | null = null) => ({ id, text, pageJobId });
  const before = ["t1"];
  const asked = "Which bars are hardest to sing?";
  // Taken: a new turn with its words.
  assert.equal(landedTurn([turn("t1", asked), turn("t2", asked)], before, asked, false)?.id, "t2");
  // The same words asked earlier are not this message; nothing new means it was not taken.
  assert.equal(landedTurn([turn("t1", asked)], before, asked, false), null);
  assert.equal(landedTurn([turn("t1", "Hi"), turn("t2", "Something else")], before, asked, false), null);
  // A page goes with the turn it made, and the words are compared as sent (trimmed).
  assert.equal(landedTurn([turn("t2", "Read this page and check it.", "j1")], [], " Read this page and check it. ", true)?.id, "t2");
  assert.equal(landedTurn([turn("t2", "Read this page and check it.")], [], "Read this page and check it.", true), null);
});

test("a failed send is checked until a read shows it, or a read 30 s after the failure still does not", () => {
  const turn = (id: string, text: string, pageJobId: string | null = null) => ({ id, text, pageJobId });
  const asked = "Read this page and check it.";
  const failedAt = Date.parse("2026-11-12T10:00:00Z");
  const check: PendingCheck = { id: "c1", before: ["t1"], text: asked, withPage: true, failedAt };
  const without = [turn("t1", "Hi")];
  const withIt = [...without, turn("t2", asked, "j1")];

  // There: shown, never sent again, whenever the read.
  assert.deepEqual(readForCheck(check, withIt, failedAt + 1_000), { kind: "landed", turn: turn("t2", asked, "j1") });
  assert.equal(readForCheck(check, withIt, failedAt + 120_000).kind, "landed");
  // Not there yet, the server may still be storing it: the check stays, and Try again reads first again.
  assert.deepEqual(readForCheck(check, without, failedAt), { kind: "notYet" });
  assert.deepEqual(readForCheck(check, without, failedAt + LANDING_WAIT_MS - 1), { kind: "notYet" });
  // Still not there in a read begun 30 s after the failure: it was not taken, and the check is done.
  assert.equal(LANDING_WAIT_MS, 30_000);
  assert.deepEqual(readForCheck(check, without, failedAt + LANDING_WAIT_MS), { kind: "notTaken" });
  // Words without the page, or the same words already there before, are not this message.
  assert.equal(readForCheck(check, [...without, turn("t2", asked)], failedAt + 1_000).kind, "notYet");
  assert.equal(readForCheck({ ...check, before: ["t1", "t2"] }, withIt, failedAt + 60_000).kind, "notTaken");
});

test("Coming soon comes before every other case: no thread, restriction or credits line", () => {
  const soon = { body: { kind: "comingSoon" }, box: { kind: "none" } };
  assert.deepEqual(screen({ home: home({ comingSoon: true }) }), soon);
  assert.deepEqual(screen({ home: home({ comingSoon: true }), conversationId: "c1" }), soon);
  assert.deepEqual(screen({ home: home({ comingSoon: true, credits: credits({ remaining: 0, pro: false }) }) }), soon);
  assert.deepEqual(
    screen({ home: home({ comingSoon: true, restriction: { blocked: true, paused: false, pausedUntilUtc: null } }) }),
    soon,
  );
  assert.deepEqual(screen({ home: home({ comingSoon: false }) }).body, { kind: "draft", intro: false, conversations: true, sheet: false });
  assert.equal(COMING_SOON_LINE, "Notes, our music assistant, is on its way.");
});
