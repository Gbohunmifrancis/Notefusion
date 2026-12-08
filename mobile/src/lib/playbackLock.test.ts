import { test } from "node:test";
import assert from "node:assert/strict";
import { playbackLocked } from "./playbackLock.ts";

const FREE = { known: true, isPro: false };

test("a free account's sheet the server says is the sheet alone is locked", () => {
  assert.equal(playbackLocked({ ...FREE, proFeatures: false }), true);
});

test("a trial or bought sheet keeps playback on a free account", () => {
  assert.equal(playbackLocked({ ...FREE, proFeatures: true }), false);
});

test("Pro has playback on every sheet, whatever the sheet says", () => {
  assert.equal(playbackLocked({ known: true, isPro: true, proFeatures: false }), false);
});

test("an older server's answer, a hymn or a choir's sheet (no field) never locks", () => {
  assert.equal(playbackLocked({ ...FREE }), false);
  assert.equal(playbackLocked({ ...FREE, proFeatures: undefined }), false);
  assert.equal(playbackLocked({ ...FREE, proFeatures: null }), false);
});

test("billing not yet answered fails open, as the quota gates do", () => {
  assert.equal(playbackLocked({ known: false, isPro: false, proFeatures: false }), false);
});

test("a guest's preview and the example always play", () => {
  assert.equal(playbackLocked({ ...FREE, proFeatures: false, guest: true }), false);
  assert.equal(playbackLocked({ ...FREE, proFeatures: false, example: true }), false);
});

// Pay per song: a new-model sheet's playback is the server's `access.playbackOpen`, never `proFeatures` (which an old
// phone reads, and which stays false on a rough sheet an ad opened).
const access = (state: "whole" | "freePart" | "locked" | "rough" | "legacy", playbackOpen: boolean) => ({
  state,
  freeSeconds: 30,
  hiddenSeconds: 60,
  playbackOpen,
});

test("a pay-per-song sheet plays when its access says so, whatever proFeatures says", () => {
  assert.equal(playbackLocked({ ...FREE, proFeatures: false, access: access("rough", true) }), false);
  assert.equal(playbackLocked({ ...FREE, proFeatures: false, access: access("rough", false) }), true);
  assert.equal(playbackLocked({ ...FREE, proFeatures: false, access: access("freePart", false) }), true);
  assert.equal(playbackLocked({ ...FREE, proFeatures: true, access: access("locked", false) }), true);
  assert.equal(playbackLocked({ ...FREE, proFeatures: true, access: access("whole", true) }), false);
});

test("a legacy sheet keeps today's rule, and Pro, a guest and the unanswered account still play", () => {
  assert.equal(playbackLocked({ ...FREE, proFeatures: false, access: access("legacy", false) }), true);
  assert.equal(playbackLocked({ ...FREE, proFeatures: true, access: access("legacy", false) }), false);
  assert.equal(playbackLocked({ known: true, isPro: true, access: access("freePart", false) }), false);
  assert.equal(playbackLocked({ ...FREE, guest: true, access: access("freePart", false) }), false);
  assert.equal(playbackLocked({ known: false, isPro: false, access: access("freePart", false) }), false);
});
