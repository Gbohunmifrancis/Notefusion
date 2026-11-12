// node --test web-site/tests/*.test.mjs
// assistant-answer.js: how a Notes answer reads on the web — its bar chips, its credits line, a proposal checked
// against the sheet before it is offered, and a picture's credit.
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";

const window = {};
for (const file of ["choir.js", "sheet-edit.js", "musicxml.js", "assistant-answer.js"]) {
  vm.runInNewContext(readFileSync(new URL(`../assets/${file}`, import.meta.url), "utf8"), { window, URL });
}
const C = window.NfChoir, A = window.NfAssistantAnswer;
// Objects made in the sandbox are of another realm: compared as plain data.
const plain = (value) => JSON.parse(JSON.stringify(value));

// Amazing Grace as its hymn page publishes it, in G major, 3/4: a pickup (bar 0), then bars 1 to 15.
const page = readFileSync(new URL("../hymns/amazing-grace/index.html", import.meta.url), "utf8");
const hymn = JSON.parse(/<script type="application\/json" id="hymn-data">([\s\S]*?)<\/script>/.exec(page)[1]);
const KEY = "G major", TS = "3/4";
const grace = C.label(hymn.notes.map((n) => ({ ...n, conf: 1 })), KEY);
const solfa = (notes) => notes.map((n) => n.solfa + n.octaveMark).join(" ");

test("the sheet's bars are counted as the staff numbers them", () => {
  assert.deepEqual(plain(A.sheetBars(grace, TS)), { last: 15, pickup: true });
  assert.deepEqual(plain(A.sheetBars([], TS)), { last: 0, pickup: false });
});

test("an older sheet-edit.js, cached without the bar counter, leaves the bars unknown instead of breaking the answer", () => {
  const E = window.NfSheetEdit;
  window.NfSheetEdit = { read: E.read, apply: E.apply, edit: E.edit, EXAMPLE: E.EXAMPLE };
  try {
    assert.deepEqual(plain(A.sheetBars(grace, TS)), { last: 0, pickup: false });
  } finally {
    window.NfSheetEdit = E;
  }
});

test("a bar number the sheet has becomes a chip; one it lacks stays text", () => {
  const text = "Bar 3 has r on the page, but the sheet has m. Bars 5 and 40 differ from the hymnbook; the pickup is fine.";
  const parts = plain(A.segments(text, [3, 5, 40, 0], 15, true));
  assert.deepEqual(parts, [
    { bar: 3, text: "Bar 3" },
    { text: " has r on the page, but the sheet has m. " },
    { bar: 5, text: "Bars 5" },
    { text: " and 40 differ from the hymnbook; the " },
    { bar: 0, text: "pickup" },
    { text: " is fine." }
  ]);
  // Nothing of the answer is lost or added: the chips carry their own words.
  assert.equal(parts.map((p) => p.text).join(""), text);

  // A list and a range: each number the sheet has is its own chip.
  assert.deepEqual(plain(A.segments("Look at bars 2, 4 and 6–7.", [2, 4, 6, 7], 15, true)), [
    { text: "Look at " }, { bar: 2, text: "bars 2" }, { text: ", " }, { bar: 4, text: "4" }, { text: " and " },
    { bar: 6, text: "6" }, { text: "–" }, { bar: 7, text: "7" }, { text: "." }
  ]);
  // A bar the answer did not list, a pickup the sheet does not have, and a sheet not known: words, not chips.
  assert.deepEqual(plain(A.segments("Bar 7 is fine.", [3], 15, true)), [{ text: "Bar 7 is fine." }]);
  assert.deepEqual(plain(A.segments("Bar 0, the pickup.", [0], 15, false)), [{ text: "Bar 0, the pickup." }]);
  assert.deepEqual(plain(A.segments("Bar 3 is fine.", [3], 0, false)), [{ text: "Bar 3 is fine." }]);
  // The answer is plain text: markup in it stays words.
  assert.deepEqual(plain(A.segments('See <a href="https://x.test">bar 2</a>', [2], 15, false)), [
    { text: 'See <a href="https://x.test">' }, { bar: 2, text: "bar 2" }, { text: "</a>" }
  ]);
  assert.deepEqual(plain(A.segments("", [1], 15, false)), []);
});

test("a proposal whose phrase Fix a note cannot read is marked as not applicable", () => {
  const before = solfa(grace);
  // The second phrase is not one Fix a note reads.
  const unread = plain(A.proposalPreview(grace, KEY, TS, ["make the second m an f", "sing it more softly"]));
  assert.equal(unread.ok, false);
  assert.equal(unread.failed, 1);
  assert.match(unread.error, /couldn't tell/);
  // Read, but not possible on this sheet (it has 32 notes).
  const wrong = plain(A.proposalPreview(grace, KEY, TS, ["change note 50 to s"]));
  assert.deepEqual({ ok: wrong.ok, failed: wrong.failed }, { ok: false, failed: 0 });
  // Nothing to apply is not a proposal.
  assert.equal(A.proposalPreview(grace, KEY, TS, []).ok, false);
  assert.equal(A.proposalPreview(grace, KEY, TS, null).ok, false);
  // The sheet given is never changed.
  assert.equal(solfa(grace), before);
});

test("a proposal's phrases are made in order, each on the sheet the one before left", () => {
  const out = A.proposalPreview(grace, KEY, TS, ["make the second m an f", "delete note 1", "change note 4 to r"]);
  assert.equal(out.ok, true);
  assert.deepEqual(plain(out.said), [
    "Changed note 5 (bar 2) from m to f.",
    "Deleted note 1 (the pickup, s,).",
    "Changed note 4 (bar 2) from f to r."
  ]);
  assert.equal(solfa(out.notes.slice(0, 7)), "d m d r r d l,");
  assert.equal(out.notes.length, grace.length - 1);
  // from[i]: the index in the sheet given of the note now at i, through every phrase (the words under the staff follow it).
  assert.deepEqual(plain(out.from.slice(0, 4)), [1, 2, 3, 4]);
  assert.equal(out.from.length, out.notes.length);
  // On the card, before it is applied, each reads as the change it would make.
  assert.deepEqual(plain(out.said.map(A.asChange)), [
    "Change note 5 (bar 2) from m to f.",
    "Delete note 1 (the pickup, s,).",
    "Change note 4 (bar 2) from f to r."
  ]);
  assert.equal(A.asChange("Moved 4 m’s up an octave."), "Move 4 m’s up an octave.");
});

test("credits read as this month's allowance for Pro and as the one-time ten for free accounts", () => {
  assert.equal(A.creditsLine({ pro: true, remaining: 12, allowance: 100, boughtLeft: 0, resetsAtUtc: "2026-12-01T00:00:00Z", dailyLeft: 40 }),
    "12 of 100 credits left this month · back on 1 Dec");
  assert.equal(A.creditsLine({ pro: false, remaining: 3, allowance: 10, boughtLeft: 0, resetsAtUtc: null, dailyLeft: 40 }),
    "3 of your 10 free credits left");
  // Bought credits are counted apart from the month's.
  assert.equal(A.creditsLine({ pro: true, remaining: 112, allowance: 100, boughtLeft: 100, resetsAtUtc: "2027-01-01T00:00:00Z", dailyLeft: 40 }),
    "12 of 100 credits left this month · back on 1 Jan · 100 bought");
  assert.equal(A.creditsLine({ pro: false, remaining: 0, allowance: 10, boughtLeft: 0, resetsAtUtc: null, dailyLeft: 40 }),
    "0 of your 10 free credits left");
  // A UTC time written without its zone is still UTC: the first of the month, wherever the browser is.
  assert.equal(A.creditsLine({ pro: true, remaining: 100, allowance: 100, boughtLeft: 0, resetsAtUtc: "2026-12-01T00:00:00", dailyLeft: 40 }),
    "100 of 100 credits left this month · back on 1 Dec");
  assert.equal(A.creditsLine(null), "");
  assert.equal(A.backOn({ pro: true, resetsAtUtc: "2026-12-01T00:00:00Z" }), "1 Dec");
  assert.equal(A.backOn({ pro: false, resetsAtUtc: null }), null);
});

test("a picture's credit names its author and licence", () => {
  assert.equal(A.pictureCredit({ id: "p1", author: "John Newton", licence: "CC BY-SA 4.0", credit: "", thumbUrl: "", filePage: "" }),
    "Photo: John Newton · CC BY-SA 4.0");
  assert.equal(A.pictureCredit({ author: "", licence: "Public domain" }), "Photo: Public domain");
  assert.equal(A.pictureCredit({ author: "  Ada  ", licence: "CC0" }), "Photo: Ada · CC0");
});

test("a turn still being answered says what it is doing", () => {
  assert.equal(A.waiting({ status: "queued" }), true);
  assert.equal(A.waiting({ status: "running" }), true);
  assert.equal(A.waiting({ status: "answered" }), false);
  assert.equal(A.stageLine({ status: "running", stage: "Reading the sheet…" }), "Reading the sheet…");
  assert.equal(A.stageLine({ status: "queued", stage: null }), "Waiting to start…");
  assert.equal(A.stageLine({ status: "running", stage: null }), "Thinking it over…");
});

test("a failed turn says what happened, in plain words, and that nothing was charged", () => {
  assert.equal(A.failedLine({ errorCode: "ASSISTANT_STALLED" }), "That answer didn't finish. Nothing was charged; please ask again.");
  assert.match(A.failedLine({ errorCode: "ASSISTANT_TOO_LONG" }), /smaller parts/);
  assert.match(A.failedLine({ errorCode: "SOMETHING_NEW" }), /Nothing was charged/);
  assert.match(A.failedLine({ errorCode: null }), /Nothing was charged/);
  // A declined request counts toward a pause, and a blocked or paused account cannot send: none is told to ask again.
  assert.equal(A.failedLine({ errorCode: "AI_DECLINED" }), "Notes can't help with that request. Nothing was charged.");
  assert.equal(A.failedLine({ errorCode: "ASSISTANT_BLOCKED" }),
    "This message wasn't sent: Notes is switched off on your account. Nothing was charged.");
  assert.equal(A.failedLine({ errorCode: "ASSISTANT_PAUSED" }),
    "This message wasn't sent: Notes is paused on your account for now. Nothing was charged.");
  for (const code of ["AI_DECLINED", "ASSISTANT_BLOCKED", "ASSISTANT_PAUSED"]) assert.doesNotMatch(A.failedLine({ errorCode: code }), /ask again/);
});

test("today is used up when the day's credits or the day's messages are gone", () => {
  const credits = (dailyLeft) => ({ pro: true, remaining: 50, allowance: 100, boughtLeft: 0, dailyLeft });
  assert.equal(A.dayDone({ credits: credits(10), messagesLeftToday: 5 }), false);
  assert.equal(A.dayDone({ credits: credits(0), messagesLeftToday: 5 }), true);
  assert.equal(A.dayDone({ credits: credits(10), messagesLeftToday: 0 }), true);
  // No cap (null), or an API from before the count: the credits alone decide.
  assert.equal(A.dayDone({ credits: credits(10), messagesLeftToday: null }), false);
  assert.equal(A.dayDone({ credits: credits(10) }), false);
  assert.equal(A.dayDone(null), false);
});

test("a source is a small link only when it is a web address; it reads as its site and page", () => {
  const S = (u) => plain(A.source(u));
  assert.deepEqual(S("https://en.wikipedia.org/wiki/Amazing_Grace"), { href: "https://en.wikipedia.org/wiki/Amazing_Grace", label: "Wikipedia · Amazing Grace" });
  assert.deepEqual(S("https://notefusion.studio/hymns/amazing-grace"), { href: "https://notefusion.studio/hymns/amazing-grace", label: "NoteFusion · amazing grace" });
  assert.deepEqual(S("https://www.hymnary.org/text/how_great_thou_art"), { href: "https://www.hymnary.org/text/how_great_thou_art", label: "hymnary.org · how great thou art" });
  assert.equal(A.source("javascript:alert(1)"), null);
  assert.equal(A.source("data:text/html,hi"), null);
  assert.equal(A.source("not a link"), null);
  assert.equal(A.source(null), null);
  // A picture's image and its page: https only.
  assert.equal(A.https("https://upload.wikimedia.org/a.jpg"), "https://upload.wikimedia.org/a.jpg");
  assert.equal(A.https("http://upload.wikimedia.org/a.jpg"), null);
  assert.equal(A.https("javascript:alert(1)"), null);
});

test("while Notes is switched off or paused, the box gives way to the API's own sentence and when a pause lifts, in the reader's time", () => {
  const R = (r, now) => plain(A.restriction(r, now));
  const BLOCKED = "Notes is switched off on your account. If you think that's a mistake, chat with us.";
  const PAUSED = "Notes is paused on your account for now. If you think that's a mistake, chat with us.";
  // Built from the local clock, so the words hold in any time zone the tests run in.
  const now = new Date(2026, 10, 12, 10, 0);
  const at = (...parts) => new Date(...parts).toISOString();

  assert.equal(A.restriction(null, now), null);
  assert.equal(A.restriction({ blocked: false, paused: false, pausedUntilUtc: null }, now), null);
  assert.deepEqual(R({ blocked: true, paused: false, pausedUntilUtc: null }, now), { text: BLOCKED, when: null, until: null });
  // A block wins over a pause, as the send decides.
  assert.deepEqual(R({ blocked: true, paused: true, pausedUntilUtc: at(2026, 10, 12, 18, 30) }, now), { text: BLOCKED, when: null, until: null });

  assert.deepEqual(R({ blocked: false, paused: true, pausedUntilUtc: at(2026, 10, 12, 18, 30) }, now),
    { text: PAUSED, when: "You can ask Notes again at 6:30pm today.", until: at(2026, 10, 12, 18, 30) });
  assert.equal(A.restriction({ paused: true, pausedUntilUtc: at(2026, 10, 13, 9, 0) }, now).when, "You can ask Notes again at 9am tomorrow.");
  assert.equal(A.restriction({ paused: true, pausedUntilUtc: at(2026, 10, 12, 12, 0) }, now).when, "You can ask Notes again at 12pm today.");
  assert.equal(A.restriction({ paused: true, pausedUntilUtc: at(2026, 10, 14, 0, 5) }, now).when, "You can ask Notes again on Saturday at 12:05am.");
  // .NET writes some times without their zone: UTC all the same.
  assert.equal(plain(A.restriction({ paused: true, pausedUntilUtc: "2026-11-12T17:30:00" }, new Date(Date.UTC(2026, 10, 12, 9)))).until,
    "2026-11-12T17:30:00.000Z");
  // Not known, or already past: the sentence alone.
  assert.deepEqual(R({ blocked: false, paused: true, pausedUntilUtc: null }, now), { text: PAUSED, when: null, until: null });
  assert.deepEqual(R({ blocked: false, paused: true, pausedUntilUtc: at(2026, 10, 12, 9, 0) }, now), { text: PAUSED, when: null, until: null });
});
