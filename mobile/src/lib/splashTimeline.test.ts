import { test } from "node:test";
import assert from "node:assert/strict";
import { BRIEF, BRIEF_BARS, INTRO, INTRO_BARS, TAGLINE, WORD, endOf, landedBy, startOf } from "./splashTimeline.ts";

// lib/appReady's HOLD_FIRST_LAUNCH_MS and HOLD_RETURNING_MS: the app takes over then.
const INTRO_HANDOVER = 1700;
const BRIEF_HANDOVER = 650;

test("the intro has landed before the app takes over", () => {
  assert.ok(landedBy(INTRO, INTRO_BARS) <= INTRO_HANDOVER - 50, `landed at ${landedBy(INTRO, INTRO_BARS)}`);
});

test("the brief splash has landed within its 0.6 s", () => {
  assert.ok(landedBy(BRIEF, BRIEF_BARS) <= 600, `landed at ${landedBy(BRIEF, BRIEF_BARS)}`);
  assert.ok(landedBy(BRIEF, BRIEF_BARS) < BRIEF_HANDOVER);
});

test("the intro's runs keep the approved spacing", () => {
  assert.equal(INTRO.bars.gap, 45);
  assert.equal(INTRO.letters.gap, 38);
  assert.equal(INTRO.tagline?.gap, 170);
  assert.equal(INTRO.ripples.gap, 220);
  assert.equal(INTRO.ripples.count, 2);
  assert.equal(TAGLINE.length, 3);
  assert.equal(WORD, "Notefusion");
});

test("the intro runs in order: bars, then the settle, then the mark, ripples as it lands", () => {
  assert.ok(INTRO.settle);
  assert.ok(INTRO.settle.at >= startOf(INTRO.bars, INTRO_BARS - 1), "the last bar has started before four fall");
  assert.ok(INTRO.mark.at >= INTRO.settle.at + INTRO.settle.ms / 2, "the mark comes once the bars have closed up");
  assert.ok(INTRO.ripples.at > INTRO.mark.at && INTRO.ripples.at < INTRO.mark.at + INTRO.mark.ms, "ripples as it lands");
  assert.ok(INTRO.letters.at >= INTRO.mark.at, "the wordmark follows the mark");
  assert.ok(INTRO.tagline && INTRO.tagline.at > INTRO.letters.at, "the tagline follows the wordmark");
});

test("the season's costume drops at 1.0 s on the intro, where its chime is timed", () => {
  assert.equal(INTRO.costume, 1000);
  assert.ok(INTRO.costume >= INTRO.mark.at, "the mark is there to wear it");
});

test("the brief splash has no tagline or drifting letters, and lands bars, mark, ripple and word together", () => {
  assert.equal(BRIEF.tagline, null);
  assert.equal(BRIEF.solfa, null);
  assert.equal(BRIEF.settle, null);
  assert.equal(BRIEF.ripples.count, 1);
  assert.equal(BRIEF.letters.gap, 0);
  const markEnd = BRIEF.mark.at + BRIEF.mark.ms;
  const wordEnd = endOf(BRIEF.letters, WORD.length);
  assert.ok(Math.abs(markEnd - wordEnd) <= 40, "mark and word land together");
});
