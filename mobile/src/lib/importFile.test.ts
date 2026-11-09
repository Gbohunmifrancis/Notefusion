import { test } from "node:test";
import assert from "node:assert/strict";
import {
  MAX_UPLOAD_BYTES,
  TOO_LARGE_CODE,
  audioRefused,
  canImport,
  fileExtension,
  isPageFile,
  isScoreFile,
  tooLarge,
  tooLargeLine,
} from "./importFile.ts";
import { classifySendFailure } from "./sendQueue.ts";

test("audio the API could not read, or heard no notes in, is recorded again rather than resent", () => {
  assert.equal(audioRefused("UNSUPPORTED_MEDIA"), true);
  assert.equal(audioRefused("INVALID_AUDIO"), true);
  for (const code of ["NETWORK_OFFLINE", "SERVER_ERROR", "JOB_LOST", null, undefined]) assert.equal(audioRefused(code), false, String(code));
});

test("the ending is read in any case, and a dotfile has none", () => {
  assert.equal(fileExtension("Take 1.MP3"), "mp3");
  assert.equal(fileExtension("folder.v2/hymn.musicxml"), "musicxml");
  assert.equal(fileExtension("recording"), "");
  assert.equal(fileExtension(".hidden"), "");
  assert.equal(fileExtension(null), "");
});

test("recordings and scores the worker reads are sent; anything else is refused before the upload", () => {
  for (const name of ["a.wav", "a.flac", "a.ogg", "a.opus", "a.mp3", "a.m4a", "a.aac", "a.webm", "a.mp4", "a.mov", "a.caf", "a.weba"]) {
    assert.ok(canImport(name), name);
  }
  // A photo or PDF of printed music is a score: the worker reads the tune off the page.
  for (const name of ["a.mid", "a.midi", "a.xml", "a.musicxml", "a.mxl", "a.abc", "Hymn 135.JPG", "a.jpeg", "a.png", "a.webp", "Hymns.pdf"]) {
    assert.ok(canImport(name), name);
    assert.ok(isScoreFile(name), name);
  }
  assert.ok(canImport("voice note"), "no ending: sent as a recording");
  assert.equal(canImport("notes.docx"), false);
  assert.equal(canImport("photo.heic"), false);
  assert.equal(isScoreFile("song.mp3"), false);
});

test("a photo or PDF of a page is asked staff or solfa; a score file and a recording are not", () => {
  for (const name of ["hymn.JPG", "page.jpeg", "scan.png", "shot.webp", "Book.pdf"]) assert.ok(isPageFile(name), name);
  for (const name of ["tune.musicxml", "song.mid", "take.m4a", "page", null]) assert.equal(isPageFile(name), false, String(name));
});

test("a file over 25 MB is refused before it is uploaded, in the website's words; an unknown size is sent", () => {
  assert.equal(MAX_UPLOAD_BYTES, 25 * 1024 * 1024);
  assert.equal(tooLarge(MAX_UPLOAD_BYTES), false);
  assert.equal(tooLarge(MAX_UPLOAD_BYTES + 1), true);
  assert.equal(tooLarge(undefined), false);
  assert.equal(tooLarge(null), false);
  assert.equal(tooLargeLine("song.wav"), "That file is over 25 MB. Choose a shorter recording, or one saved as MP3 or M4A.");
  assert.equal(tooLargeLine(null), tooLargeLine("song.wav"));
  assert.equal(tooLargeLine("Hymnal.pdf"), "That file is over 25 MB. Choose a smaller photo, or a PDF with fewer pages.");
});

test("the server's own 413 is a refusal, so the send queue never uploads the same file again", () => {
  assert.equal(classifySendFailure(TOO_LARGE_CODE, 413), "refused");
  // Without the code (the 413 has no body) it read as an unclear answer and was sent again, twice.
  assert.equal(classifySendFailure("UNKNOWN", 413), "server");
});
