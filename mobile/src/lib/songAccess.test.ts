// npm test — the phone's copy of web-site/assets/song-access.js: what a pay-per-song sheet shows (the same cases as
// web-site/tests/song-access.test.mjs, then the phone's own few).
import { test } from "node:test";
import assert from "node:assert/strict";
import {
  clock,
  creditsNote,
  extrasOpen,
  freeTakeLine,
  isCut,
  learnPartOpen,
  lockedLimitLine,
  notesWithin,
  partsToRead,
  playableNotes,
  playUpToSeconds,
  rewardOffered,
  state,
  trimAvailable,
  unlockHead,
  unlockLine,
} from "./songAccess.ts";
import type { SongAccessDto } from "../api/types";

const access = (s: SongAccessDto["state"], free = 30, hidden = 112, playback = false): SongAccessDto => ({
  state: s,
  freeSeconds: free,
  hiddenSeconds: hidden,
  playbackOpen: playback,
});

test("a job's state is its access, a visitor's hidden take is hidden, and none is legacy", () => {
  assert.equal(state({ access: access("whole") }), "whole");
  assert.equal(state({ access: access("freePart") }), "freePart");
  assert.equal(state({ access: access("locked") }), "locked");
  assert.equal(state({ access: access("rough") }), "rough");
  assert.equal(state({ access: access("legacy") }), "legacy");
  assert.equal(state({ hidden: true, access: null }), "hidden");
  assert.equal(state({}), "legacy");
  assert.equal(state({ access: { state: "something new" } as unknown as SongAccessDto }), "legacy");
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

const sub = (o: Record<string, unknown>) => ({
  payPerSong: true,
  isActive: false,
  freeTakeAvailable: true,
  freeTakeResetsAtUtc: "2027-01-01T00:00:00Z",
  freeTakeSeconds: 30,
  songCredits: 0,
  lockedTakesLeftToday: 3,
  ...o,
});

test("the month's free take is said while it is there", () => {
  assert.equal(freeTakeLine(sub({}), "Africa/Lagos"), "This month's free take shows its first 30 seconds");
});

test("a used free take says when the next one comes, in the reader's zone", () => {
  const used = sub({ freeTakeAvailable: false });
  assert.equal(freeTakeLine(used, "Africa/Lagos"), "Next free take 1 Jan, 1am");
  assert.equal(freeTakeLine(used, "America/New_York"), "Next free take 31 Dec, 7pm");
  assert.equal(freeTakeLine(used, "UTC"), "Next free take 1 Jan, 12am");
  assert.equal(freeTakeLine(sub({ freeTakeAvailable: false, freeTakeResetsAtUtc: null }), "UTC"), "Next free take on the 1st of the month");
});

test("no free-take line with the switch off, for Pro, or without a subscription", () => {
  assert.equal(freeTakeLine(sub({ payPerSong: false }), "UTC"), null);
  assert.equal(freeTakeLine(sub({ isActive: true }), "UTC"), null);
  assert.equal(freeTakeLine(null, "UTC"), null);
});

test("the day's cap on locked takes is said only when it is reached", () => {
  assert.equal(lockedLimitLine(sub({ lockedTakesLeftToday: 2 })), null);
  assert.equal(
    lockedLimitLine(sub({ lockedTakesLeftToday: 0 })),
    "You've sent 3 songs to unlock today. Unlock one of them, or send more tomorrow",
  );
  assert.equal(
    lockedLimitLine(sub({ lockedTakesLeftToday: 0, freeTakeAvailable: true })),
    "You've sent 3 songs to unlock today. Unlock one of them, or send more tomorrow",
  );
  assert.equal(lockedLimitLine(sub({ lockedTakesLeftToday: 0, payPerSong: false })), null);
  assert.equal(lockedLimitLine(sub({ lockedTakesLeftToday: 0, isActive: true })), null);
});

test("a song's extras and its one Trim are the server's word, never read off a whole state", () => {
  assert.equal(extrasOpen({ ...access("whole"), extrasOpen: true, trimAvailable: true }), true);
  assert.equal(trimAvailable({ ...access("whole"), extrasOpen: true, trimAvailable: true }), true);
  assert.equal(extrasOpen({ ...access("whole"), extrasOpen: true, trimAvailable: false }), true);
  assert.equal(trimAvailable({ ...access("whole"), extrasOpen: true, trimAvailable: false }), false);
  assert.equal(extrasOpen({ ...access("whole"), extrasOpen: true }), true);
  assert.equal(trimAvailable({ ...access("whole"), extrasOpen: true }), false);
  assert.equal(extrasOpen(access("whole")), false);
  assert.equal(trimAvailable(access("whole")), false);
  assert.equal(extrasOpen({ ...access("whole"), extrasOpen: false, trimAvailable: false }), false);
  for (const s of ["freePart", "locked", "rough", "legacy"] as const) {
    assert.equal(extrasOpen(access(s)), false, s);
    assert.equal(trimAvailable(access(s)), false, s);
  }
  assert.equal(extrasOpen(null), false);
  assert.equal(trimAvailable(undefined), false);
});

// ── The phone's own ──────────────────────────────────────────────────────────────────────────────────────────────

test("the bar's head: a locked take by its title and length, the free part by how much of it shows", () => {
  assert.equal(unlockHead(access("locked", 0, 160), "Calm Down"), "Calm Down · 2:40");
  assert.equal(unlockHead(access("locked", 0, 0), "Calm Down"), "Calm Down");
  assert.equal(unlockHead(access("locked", 0, 160), ""), "Your recording · 2:40");
  assert.equal(unlockHead(access("freePart", 30, 112), "Calm Down"), "That's the first 0:30 of 2:22");
  assert.equal(unlockHead(access("freePart", 30, 0), "Calm Down"), "That's the first 0:30 of 0:30");
  assert.equal(unlockHead(access("whole"), "Calm Down"), null);
});

test("the credits note under the button", () => {
  assert.equal(creditsNote(0), null);
  assert.equal(creditsNote(1), "Uses 1 of your 1 song to unlock.");
  assert.equal(creditsNote(4), "Uses 1 of your 4 songs to unlock.");
});

test("an ad is offered only where it opens the free part's playback, or as today on a legacy sheet", () => {
  assert.equal(rewardOffered(null), true);
  assert.equal(rewardOffered(access("legacy")), true);
  assert.equal(rewardOffered(access("freePart")), true);
  assert.equal(rewardOffered(access("rough")), true);
  assert.equal(rewardOffered(access("locked")), false);
  assert.equal(rewardOffered(access("whole")), false);
});

test("playback on a free part or a rough sheet goes to its first seconds only, opened or not yet", () => {
  assert.equal(playUpToSeconds(access("rough", 30, 0, true)), 30);
  assert.equal(playUpToSeconds(access("freePart", 30, 112, true)), 30);
  assert.equal(playUpToSeconds(access("rough", 30, 0, false)), 30);
  assert.equal(playUpToSeconds(access("whole", 30, 0, true)), null);
  assert.equal(playUpToSeconds(access("legacy", 0, 0, true)), null);
  assert.equal(playUpToSeconds(null), null);
});

test("the notes an opened free part plays: those that start inside its seconds of the recording", () => {
  const n = (startBeat: number) => ({ startBeat, durBeats: 1 });
  const notes = [n(0), n(10), n(19.5), n(20), n(40)];
  // 120 BPM from the recording's start: a beat is half a second, so 30 s is beat 60 (all of them); 10 s is beat 20.
  assert.deepEqual(notesWithin(notes, 10, { tempo: 120, beatOriginSec: 0 }).map((x) => x.startBeat), [0, 10, 19.5]);
  // Beat 0 four seconds in: 10 s is beat 12.
  assert.deepEqual(notesWithin(notes, 10, { tempo: 120, beatOriginSec: 4 }).map((x) => x.startBeat), [0, 10]);
  // The song's own beat times: beat i at i seconds.
  const times = Array.from({ length: 50 }, (_, i) => i);
  assert.deepEqual(notesWithin(notes, 20, { tempo: 60, beatTimesSec: times }).map((x) => x.startBeat), [0, 10, 19.5]);
  assert.equal(notesWithin(notes, null, { tempo: 120 }), notes);
});

// R20: every way the phone plays a sheet's notes goes through playableNotes.
test("what any player may sound: the free seconds once an ad opened them, nothing before, all of a whole or legacy sheet", () => {
  const n = (startBeat: number) => ({ startBeat, durBeats: 1 });
  const notes = [n(0), n(10), n(59.5), n(60), n(120)];
  const clock = { tempo: 120, beatOriginSec: 0 }; // 30 s is beat 60
  const starts = (a: SongAccessDto | null | undefined) => playableNotes(notes, a, clock).map((x) => x.startBeat);
  assert.deepEqual(starts(access("rough", 30, 0, true)), [0, 10, 59.5]);
  assert.deepEqual(starts(access("freePart", 30, 112, true)), [0, 10, 59.5]);
  assert.deepEqual(starts(access("rough", 30, 0, false)), []);
  assert.deepEqual(starts(access("freePart", 30, 112, false)), []);
  assert.deepEqual(starts(access("locked", 0, 160, false)), []);
  assert.deepEqual(starts(access("locked", 0, 160, true)), []);
  assert.equal(playableNotes(notes, access("whole", 30, 0, true), clock), notes);
  assert.equal(playableNotes(notes, access("whole", 30, 0, false), clock), notes);
  assert.equal(playableNotes(notes, access("legacy", 0, 0, false), clock), notes);
  assert.equal(playableNotes(notes, null, clock), notes);
  assert.equal(playableNotes(notes, undefined, clock), notes);
});

test("Learn my part and Sing it back: closed on a free part, a rough sheet and a locked take, ad or not", () => {
  for (const open of [true, false]) {
    assert.equal(learnPartOpen(access("rough", 30, 0, open)), false);
    assert.equal(learnPartOpen(access("freePart", 30, 112, open)), false);
    assert.equal(learnPartOpen(access("locked", 0, 160, open)), false);
  }
  assert.equal(learnPartOpen(access("whole")), true);
  assert.equal(learnPartOpen(access("legacy")), true);
  assert.equal(learnPartOpen(null), true);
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
