// Write a song (lib/writeSong.ts): the web's write-song.js tests, held to the same cases, plus the phone's own helpers.
import { test } from "node:test";
import assert from "node:assert/strict";
import * as W from "./writeSong.ts";
import type { MusicHome } from "../api/types";

const form = (over: Partial<W.SongForm> = {}): W.SongForm => ({
  words: "", idea: "a harvest thanksgiving", language: "en", style: "highlife", styleText: "",
  voice: "female", pace: "medium", length: "short", meter: "4/4", ...over
});
const home = (over: Partial<MusicHome> = {}): MusicHome => ({
  enabled: true, signedIn: true, pro: true, songsLeft: 7, songsPerMonth: 10, groovesLeft: 30, groovesPerMonth: 30,
  trialSong: null, trialGroove: null, resetsAtUtc: "2027-01-01T00:00:00Z", presets: [], grooveFeels: [], languages: [],
  allowDownload: false, ...over
});
test("words or an idea is enough; neither is not", () => {
  assert.equal(W.validate(form()).ok, true);
  assert.equal(W.validate(form({ idea: "", words: "Praise the Lord, my soul" })).ok, true);
  const none = W.validate(form({ idea: "   ", words: "  " }));
  assert.equal(none.ok, false);
  assert.ok(none.errors.idea);
});

test("the idea, when given, is 3 to 500 characters, trimmed", () => {
  assert.ok(W.validate(form({ idea: "ab" })).errors.idea);
  assert.ok(W.validate(form({ idea: "  ab  ", words: "some words" })).errors.idea, "a short idea is refused even beside words");
  assert.equal(W.validate(form({ idea: "abc" })).ok, true);
  assert.equal(W.validate(form({ idea: "x".repeat(500) })).ok, true);
  assert.ok(W.validate(form({ idea: "x".repeat(501) })).errors.idea);
  assert.equal(W.LIMITS.IDEA_MIN, 3);
  assert.equal(W.LIMITS.IDEA_MAX, 500);
});

test("words are at most 2000 characters; a custom style needs its words, at most 200", () => {
  assert.equal(W.validate(form({ words: "x".repeat(2000) })).ok, true);
  assert.ok(W.validate(form({ words: "x".repeat(2001) })).errors.words);
  assert.ok(W.validate(form({ style: "custom", styleText: "  " })).errors.styleText);
  assert.equal(W.validate(form({ style: "custom", styleText: "slow fuji with organ" })).ok, true);
  assert.ok(W.validate(form({ style: "custom", styleText: "x".repeat(201) })).errors.styleText);
  // A preset's style words are never sent, so a long leftover there is no error.
  assert.equal(W.validate(form({ style: "highlife", styleText: "x".repeat(400) })).ok, true);
});

test("every choice is one of the API's", () => {
  assert.ok(W.validate(form({ language: "fr" })).errors.language);
  assert.ok(W.validate(form({ voice: "child" })).errors.voice);
  assert.ok(W.validate(form({ pace: "frantic" })).errors.pace);
  assert.ok(W.validate(form({ length: "epic" })).errors.length);
  assert.ok(W.validate(form({ meter: "6/8" })).errors.meter);
  assert.ok(W.validate(form({ style: "" })).errors.style);
  assert.equal(W.validate(form({ language: "yo", voice: "male", pace: "lively", length: "full", meter: "3/4" })).ok, true);
});

test("the body sent is trimmed, with a preset's style text left out", () => {
  assert.deepEqual(W.requestBody(form({ words: "  Praise Him  ", idea: "  harvest  ", styleText: "ignored" })), {
    words: "Praise Him", idea: "harvest", language: "en", style: "highlife", styleText: null,
    voice: "female", pace: "medium", length: "short", meter: "4/4"
  });
  const custom = W.requestBody(form({ words: "", style: "custom", styleText: " slow fuji " }));
  assert.equal(custom.words, null);
  assert.equal(custom.styleText, "slow fuji");
});

test("the allowance in words: Pro's month, a free account's one song, switched off", () => {
  assert.equal(W.allowanceLine(home()), "7 of 10 songs left this month");
  assert.equal(W.allowanceLine(home({ songsLeft: 1 })), "1 of 10 songs left this month");
  assert.equal(W.allowanceLine(home({ pro: false, songsLeft: 1, trialSong: true })), "Your free song");
  assert.equal(W.allowanceLine(home({ pro: false, songsLeft: 0, trialSong: false })), "Writing songs is part of Pro");
  assert.equal(W.allowanceLine(home({ enabled: false })), "Coming soon");
  assert.equal(W.allowanceLine(home({ signedIn: false, pro: false, songsLeft: null, trialSong: null })), "One free song to try");
  assert.equal(W.allowanceLine(null), "Coming soon");
});

test("Review Focus 5: switched off, the view says Coming soon and nothing can be sent", () => {
  const off = home({ enabled: false });
  assert.equal(W.gate(off), "soon");
  assert.equal(W.canSend(off, form()), false);
  assert.equal(W.gate(null), "soon");
  assert.equal(W.canSend(null, form()), false);
});

test("what the view shows each account, and when it may send", () => {
  assert.equal(W.gate(home()), "form");
  assert.equal(W.canSend(home(), form()), true);
  assert.equal(W.canSend(home(), form({ idea: "" })), false, "an invalid form is not sent");
  assert.equal(W.gate(home({ songsLeft: 0 })), "month");
  assert.equal(W.canSend(home({ songsLeft: 0 }), form()), false);
  assert.equal(W.gate(home({ pro: false, songsLeft: 1, trialSong: true })), "form");
  assert.equal(W.gate(home({ pro: false, songsLeft: 0, trialSong: false })), "pro");
  assert.equal(W.canSend(home({ pro: false, songsLeft: 0, trialSong: false }), form()), false);
  assert.equal(W.gate(home({ signedIn: false, pro: false, songsLeft: null })), "signin");
});

test("the stages in words, in order", () => {
  assert.deepEqual(W.STAGES, ["writing", "composing", "reading", "ready"]);
  assert.equal(W.stageWords("writing"), "Writing the words");
  assert.equal(W.stageWords("composing"), "Composing the song");
  assert.equal(W.stageWords("reading"), "Reading the notes");
  assert.equal(W.stageWords("ready"), "Your song is ready");
  assert.equal(W.stageWords("failed"), "This song didn't come out");
  assert.equal(W.stageWords("anything"), "Starting");
});

test("a failed song says why in plain words, never its code", () => {
  for (const code of ["AI_DECLINED", "MUSIC_REFUSED", "MUSIC_READ_FAILED", null]) {
    const words = W.failureWords(code);
    assert.ok(words.length > 10);
    assert.doesNotMatch(words, /[A-Z]{3,}_/);
  }
  assert.match(W.failureWords("AI_DECLINED"), /idea|words/i);
  assert.match(W.failureWords("MUSIC_STALLED"), /didn't count/);
});

test("the practice groove: its allowance, its lock and the meters it is made for", () => {
  assert.equal(W.grooveLine(home({ groovesLeft: 12 })), "12 of 30 grooves left this month");
  assert.equal(W.grooveLine(home({ pro: false, groovesLeft: 1, trialGroove: true })), "Your free groove");
  assert.equal(W.grooveLine(home({ pro: false, groovesLeft: 0, trialGroove: false })), "Grooves are part of Pro");
  assert.equal(W.grooveLine(home({ enabled: false })), "Coming soon");
  assert.equal(W.grooveLocked(home({ pro: false, trialGroove: false })), true);
  assert.equal(W.grooveLocked(home({ pro: false, trialGroove: true })), false, "the trial is open");
  assert.equal(W.grooveLocked(home()), false);
  assert.equal(W.grooveLocked(home({ enabled: false, pro: false, trialGroove: false })), false, "switched off it is Coming soon, never a lock");
  assert.equal(W.grooveLocked(null), false);
  assert.equal(W.grooveFits("4/4"), true);
  assert.equal(W.grooveFits("3/4"), true);
  assert.equal(W.grooveFits("6/8"), false);
  assert.equal(W.validateFeel({ feel: "highlife" }).ok, true);
  assert.ok(W.validateFeel({ feel: "custom", feelText: " " }).errors.feelText);
  assert.ok(W.validateFeel({ feel: "custom", feelText: "x".repeat(201) }).errors.feelText);
  assert.ok(W.validateFeel({ feel: "" }).errors.feel);
});

test("a written song's band is a file only while the API said allowDownload; unread or unanswered is off", () => {
  assert.equal(W.filesOpen({ writtenSong: false, allowDownload: false }), true);
  assert.equal(W.filesOpen({ writtenSong: false }), true);
  assert.equal(W.filesOpen({ writtenSong: true, allowDownload: true }), true);
  assert.equal(W.filesOpen({ writtenSong: true, allowDownload: false }), false);
  assert.equal(W.filesOpen({ writtenSong: true }), false);
  assert.equal(W.filesOpen({ writtenSong: true, allowDownload: null }), false);
  assert.equal(W.filesOpen({ writtenSong: true, allowDownload: "true" }), false);
});

test("a lost send's song is the one not there before; a song on its way is followed again", () => {
  assert.equal(W.freshSongId(["a", "b"], [{ id: "c" }, { id: "a" }]), "c");
  assert.equal(W.freshSongId(["a"], [{ id: "a" }]), null);
  assert.equal(W.freshSongId([], null), null);
  assert.equal(W.runningSong([{ id: "1", stage: "ready" }, { id: "2", stage: "composing" }])?.id, "2");
  assert.equal(W.runningSong([{ id: "1", stage: "failed" }]), null);
});

test("the day the month's songs come back, or next month when unknown", () => {
  assert.equal(W.resetsOn(home({ resetsAtUtc: null })), "next month");
  assert.equal(W.resetsOn(home({ resetsAtUtc: "not a date" })), "next month");
  assert.ok(W.resetsOn(home()).length > 0);
});
