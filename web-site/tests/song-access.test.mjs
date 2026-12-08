// node --test web-site/tests/*.test.mjs
// song-access.js is a plain browser script that sets window.NfSongAccess: what a pay-per-song sheet shows.
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";

const window = {};
vm.runInNewContext(readFileSync(new URL("../assets/song-access.js", import.meta.url), "utf8"), { window, Date, String, Math, isNaN, Intl });
const { state, clock, unlockLine, freeTakeLine, lockedLimitLine, isCut, extrasOpen, trimAvailable, playsFree, partsToRead } = window.NfSongAccess;

const access = (s, free = 30, hidden = 112, playback = false) => ({ state: s, freeSeconds: free, hiddenSeconds: hidden, playbackOpen: playback });

test("a job's state is its access, a visitor's hidden take is hidden, and none is legacy", () => {
  assert.equal(state({ access: access("whole") }), "whole");
  assert.equal(state({ access: access("freePart") }), "freePart");
  assert.equal(state({ access: access("locked") }), "locked");
  assert.equal(state({ access: access("rough") }), "rough");
  assert.equal(state({ access: access("legacy") }), "legacy");
  assert.equal(state({ hidden: true, access: null }), "hidden");
  assert.equal(state({}), "legacy");
  assert.equal(state({ access: { state: "something new" } }), "legacy");
  assert.equal(state(null), "legacy");
});

test("only the free part and the locked take are cut", () => {
  assert.equal(isCut(access("freePart")), true);
  assert.equal(isCut(access("locked")), true);
  assert.equal(isCut(access("rough")), false);
  assert.equal(isCut(access("whole")), false);
  assert.equal(isCut(access("legacy")), false);
  assert.equal(isCut(null), false);
});

test("seconds read as minutes and seconds", () => {
  assert.equal(clock(112), "1:52");
  assert.equal(clock(5), "0:05");
  assert.equal(clock(60), "1:00");
  assert.equal(clock(899.6), "15:00");
  assert.equal(clock(-3), "0:00");
});

test("the free part's line says how much more of the song there is", () => {
  assert.equal(unlockLine(access("freePart", 30, 112)), "1:52 more of this song, its playback and the parts");
  assert.equal(unlockLine(access("freePart", 30, 0.4)), "This song's playback and the parts");
});

test("a locked take's line names all of it", () => {
  assert.equal(unlockLine(access("locked", 0, 160)), "All 2:40 of this song, its playback and the parts");
  assert.equal(unlockLine(access("locked", 0, 0)), "This song, its playback and the parts");
});

test("whole, rough and legacy sheets have no unlock line", () => {
  assert.equal(unlockLine(access("whole")), null);
  assert.equal(unlockLine(access("rough")), null);
  assert.equal(unlockLine(access("legacy")), null);
  assert.equal(unlockLine(null), null);
});

const sub = (o) => ({ payPerSong: true, isActive: false, freeTakeAvailable: true, freeTakeResetsAtUtc: "2027-01-01T00:00:00Z", freeTakeSeconds: 30, songCredits: 0, lockedTakesLeftToday: 3, ...o });

test("the month's free take is said while it is there", () => {
  assert.equal(freeTakeLine(sub({}), "Africa/Lagos"), "This month's free take shows its first 30 seconds");
});

test("a used free take says when the next one comes, in the reader's zone", () => {
  const used = sub({ freeTakeAvailable: false });
  assert.equal(freeTakeLine(used, "Africa/Lagos"), "Next free take 1 Jan, 1am");
  assert.equal(freeTakeLine(used, "America/New_York"), "Next free take 31 Dec, 7pm");
  assert.equal(freeTakeLine(used, "UTC"), "Next free take 1 Jan, 12am");
});

test("no free-take line with the switch off, for Pro, or without a subscription", () => {
  assert.equal(freeTakeLine(sub({ payPerSong: false }), "UTC"), null);
  assert.equal(freeTakeLine(sub({ isActive: true }), "UTC"), null);
  assert.equal(freeTakeLine(null, "UTC"), null);
});

test("the day's cap on locked takes is said only when it is reached", () => {
  assert.equal(lockedLimitLine(sub({ lockedTakesLeftToday: 2 })), null);
  assert.equal(lockedLimitLine(sub({ lockedTakesLeftToday: 0 })),
    "You've sent 3 songs to unlock today. Unlock one of them, or send more tomorrow");
  assert.equal(lockedLimitLine(sub({ lockedTakesLeftToday: 0, freeTakeAvailable: true })),
    "You've sent 3 songs to unlock today. Unlock one of them, or send more tomorrow");
  assert.equal(lockedLimitLine(sub({ lockedTakesLeftToday: 0, payPerSong: false })), null);
  assert.equal(lockedLimitLine(sub({ lockedTakesLeftToday: 0, isActive: true })), null);
});

test("a song's extras and its one Trim are the server's word, never read off a whole state", () => {
  // Unlocked with a credit: the extras, and its Trim while unused.
  assert.equal(extrasOpen({ ...access("whole"), extrasOpen: true, trimAvailable: true }), true);
  assert.equal(trimAvailable({ ...access("whole"), extrasOpen: true, trimAvailable: true }), true);
  // Its Trim used: the extras stay, Trim goes back to today's Pro lock.
  assert.equal(extrasOpen({ ...access("whole"), extrasOpen: true, trimAvailable: false }), true);
  assert.equal(trimAvailable({ ...access("whole"), extrasOpen: true, trimAvailable: false }), false);
  // The sheet its Trim made: the extras, no Trim of its own.
  assert.equal(extrasOpen({ ...access("whole"), extrasOpen: true }), true);
  assert.equal(trimAvailable({ ...access("whole"), extrasOpen: true }), false);
  // Whole for another reason (made while Pro by a member who lapsed, a trial, a bought take): today's rules.
  assert.equal(extrasOpen(access("whole")), false);
  assert.equal(trimAvailable(access("whole")), false);
  assert.equal(extrasOpen({ ...access("whole"), extrasOpen: false, trimAvailable: false }), false);
  // A cut, rough or legacy sheet, an older API's answer, or none.
  for (const s of ["freePart", "locked", "rough", "legacy"]) {
    assert.equal(extrasOpen(access(s)), false, s);
    assert.equal(trimAvailable(access(s)), false, s);
  }
  assert.equal(extrasOpen(null), false);
  assert.equal(trimAvailable(undefined), false);
});

test("the web plays the free part as it is (its notes stop at the cut); a locked or rough take, nothing", () => {
  assert.equal(playsFree(access("freePart")), true);
  assert.equal(playsFree(access("freePart", 30, 112, true)), true);
  assert.equal(playsFree(access("locked")), false);
  assert.equal(playsFree(access("rough")), false);
  assert.equal(playsFree(access("whole")), false);
  assert.equal(playsFree(access("legacy")), false);
  assert.equal(playsFree(null), false);
  assert.equal(playsFree(undefined), false);
});

test("the month's free take comes with its parts to read, never to hear; no other cut take does", () => {
  assert.equal(partsToRead(access("freePart")), true);
  assert.equal(partsToRead(access("freePart", 30, 112, true)), true);
  assert.equal(partsToRead(access("locked")), false);
  assert.equal(partsToRead(access("rough")), false);
  assert.equal(partsToRead(access("whole")), false);
  assert.equal(partsToRead(access("legacy")), false);
  assert.equal(partsToRead(null), false);
});
