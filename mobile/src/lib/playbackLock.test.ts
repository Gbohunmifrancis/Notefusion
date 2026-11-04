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
