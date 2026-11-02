// The video's plan, written by Claude on the team's ANTHROPIC_API_KEY (the Messages API, a JSON-schema answer):
// which takes, in what order and for how long, the captions on screen, the end card's line, the tune under it, and
// the post's caption, hashtags and alt text. The takes are ids from takes.mjs; nothing Claude writes is run.
// The answer is checked in code (lengths, takes, timing); a plan that fails is asked for again once with the reasons.
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { TAKES, TAKE_IDS, tunesShown } from "./takes.mjs";
import { FREE_TUNES } from "./angles.mjs";

const HERE = path.dirname(fileURLToPath(import.meta.url));
const ROOT = path.resolve(HERE, "../../..");

export const END_CARD_SECONDS = 2.5;
export const TOTAL = { min: 15, max: 35 };
export const LIMITS = { beats: [2, 5], captionWords: 9, hookWords: 7, endWords: 6, postChars: 600, hashtags: [5, 10] };
export const TUNES = ["amazing-grace", "old-hundredth", ...FREE_TUNES.filter((t) => t !== "amazing-grace")];
/** The takes most videos used to be cut from; a video that opens on another feature uses at most one of them. */
export const CORE_TAKES = ["hum-record", "hymnbook", "staff", "solfa", "parts"];

const ENDPOINT = "https://api.anthropic.com/v1/messages";
const API_VERSION = "2026-10-21";
const FALLBACK_BETA = "server-side-fallback-2026-07-01";

export function systemPrompt(root = ROOT) {
  return fs.readFileSync(path.join(HERE, "video-writer.md"), "utf8") + "\n\n---\n\n" +
    fs.readFileSync(path.join(root, "docs/marketing/brand-brief.md"), "utf8");
}

export function schema() {
  const str = { type: "string" };
  return {
    type: "object",
    additionalProperties: false,
    required: ["beats", "endLine", "soundtrack", "caption", "hashtags", "altText", "notes"],
    properties: {
      beats: {
        type: "array",
        items: {
          type: "object", additionalProperties: false, required: ["take", "seconds", "caption"],
          properties: { take: { type: "string", enum: TAKE_IDS }, seconds: { type: "number" }, caption: str },
        },
      },
      endLine: str,
      soundtrack: { type: "string", enum: TUNES },
      caption: str,
      hashtags: { type: "array", items: str },
      altText: str,
      notes: str,
    },
  };
}

/** The takes as Claude is shown them: id, what it shows, its shortest length and the tune it shows. */
export function takeCatalogue() {
  return TAKE_IDS.map((id) => `- ${id} (at least ${TAKES[id].min} s${TAKES[id].tune ? `; shows ${TAKES[id].tune}` : ""}): ${TAKES[id].about}`).join("\n");
}

/**
 * What Claude is asked: the takes, the idea (or the slot's angle, the take it must open on, its format and its tune),
 * the recent posts to be different from, and the last plan's problems.
 */
export function userMessage(idea, problems = [], recent = [], angle = "", { lead = "", format = "", tune = "" } = {}) {
  const given = (idea || "").trim();
  const lines = [
    "The takes you can use:", takeCatalogue(), "",
    "The team's idea for this video:", "<idea>",
    given || (angle ? `(none given; today's angle for this video: ${angle})` : "(none: choose the strongest angle from the brief)"),
    "</idea>",
  ];
  if (!given && lead) {
    lines.push("", `Open on the take "${lead}": it is the first beat, and the video is about that feature. Build the rest`,
      "around it with takes that show other things the app does, not the same hum, staff, solfa and parts sequence every",
      `video uses. At most one of ${CORE_TAKES.join(", ")}, unless the opening take is one of them.`);
  }
  if (!given && format) lines.push("", `How to tell it this time: ${format}`);
  if (!given && tune) lines.push("", `The tune for the piano, unless your takes show a tune: ${tune}.`);
  if (recent.length) {
    lines.push("", "NoteFusion's most recent posts, newest first. This video must open with a different hook, speak to a",
      "different person or moment, and lead with different takes from each of them:", "<recent>",
      ...recent.map((c) => `- ${String(c).replace(/\s+/g, " ").trim().slice(0, 300)}`), "</recent>");
  }
  if (problems.length) lines.push("", "Your last plan had these problems; fix every one:", ...problems.map((p) => `- ${p}`));
  return lines.join("\n");
}

export function requestBody(idea, { model = "claude-opus-5-5", effort = "medium", problems = [], recent = [], angle = "", lead = "", format = "", tune = "" } = {}) {
  return {
    model,
    max_tokens: 16000,
    system: [{ type: "text", text: systemPrompt(), cache_control: { type: "ephemeral" } }],
    messages: [{ role: "user", content: userMessage(idea, problems, recent, angle, { lead, format, tune }) }],
    output_config: { effort, format: { type: "json_schema", schema: schema() } },
    fallbacks: "default",
  };
}

const words = (s) => String(s || "").trim().split(/\s+/).filter(Boolean).length;
const BANNED = /\b(ai-powered|revolutionary|game-?changer|#1|the best)\b/i;

/**
 * The plan's problems, in words Claude can act on; [] when it is good. With `lead` (a scheduled video's angle), the
 * first beat must be that take and, unless it is one of them, at most one of the core takes may follow.
 */
export function check(plan, { lead = "" } = {}) {
  const p = [];
  const beats = Array.isArray(plan?.beats) ? plan.beats : [];
  if (lead && beats.length && beats[0].take !== lead) p.push(`The first beat must be the take "${lead}" (you opened on "${beats[0].take}").`);
  if (lead && !CORE_TAKES.includes(lead)) {
    const core = beats.filter((b) => CORE_TAKES.includes(b.take)).length;
    if (core > 1) p.push(`Use at most one of ${CORE_TAKES.join(", ")} in this video (you used ${core}); show other features instead.`);
  }
  const ids = beats.map((b) => b.take);
  if (new Set(ids).size !== ids.length) p.push("Use each take once.");
  if (beats.length < LIMITS.beats[0] || beats.length > LIMITS.beats[1]) p.push(`Use ${LIMITS.beats[0]} to ${LIMITS.beats[1]} beats (you used ${beats.length}).`);
  beats.forEach((b, i) => {
    const take = TAKES[b.take];
    if (!take) { p.push(`Beat ${i + 1}: "${b.take}" is not a take.`); return; }
    if (!(b.seconds >= take.min)) p.push(`Beat ${i + 1} (${b.take}) needs at least ${take.min} seconds.`);
    if (b.seconds > 12) p.push(`Beat ${i + 1} is too long: 12 seconds at most.`);
    const max = i === 0 ? LIMITS.hookWords : LIMITS.captionWords;
    if (!words(b.caption)) p.push(`Beat ${i + 1} has no caption.`);
    else if (words(b.caption) > max) p.push(`Beat ${i + 1}'s caption has ${words(b.caption)} words; at most ${max}.`);
    if (BANNED.test(b.caption)) p.push(`Beat ${i + 1}'s caption uses a word the brief forbids.`);
  });
  const total = beats.reduce((s, b) => s + (Number(b.seconds) || 0), 0) + END_CARD_SECONDS;
  if (total < TOTAL.min || total > TOTAL.max) p.push(`The video runs ${total.toFixed(1)} s with the end card; make it ${TOTAL.min}–${TOTAL.max} s.`);
  if (!words(plan?.endLine) || words(plan.endLine) > LIMITS.endWords) p.push(`The end line needs 1 to ${LIMITS.endWords} words.`);
  const shown = tunesShown(beats);
  if (!TUNES.includes(plan?.soundtrack)) p.push(`The soundtrack must be one of ${TUNES.join(", ")}.`);
  else if (shown.length && !shown.includes(plan.soundtrack)) p.push(`The takes show ${shown.join(" and ")}: the soundtrack must be ${shown.length > 1 ? "one of them" : "that tune"}.`);
  if (!String(plan?.caption || "").trim() || plan.caption.length > LIMITS.postChars) p.push(`The post caption needs 1 to ${LIMITS.postChars} characters.`);
  if (BANNED.test(plan?.caption || "") || BANNED.test(plan?.endLine || "")) p.push("The caption or end line uses a word the brief forbids.");
  const tags = Array.isArray(plan?.hashtags) ? plan.hashtags : [];
  if (tags.length < LIMITS.hashtags[0] || tags.length > LIMITS.hashtags[1]) p.push(`Give ${LIMITS.hashtags[0]} to ${LIMITS.hashtags[1]} hashtags.`);
  const emoji = (beats.map((b) => b.caption).join(" ").match(/\p{Extended_Pictographic}/gu) || []).length;
  if (emoji > 1) p.push("At most one emoji across the captions.");
  return p;
}

/** The text of Claude's answer: its last text block (thinking blocks come first). */
export function answerText(body) {
  if (body?.stop_reason === "refusal") throw new Error("Claude declined to plan this idea; try different words.");
  if (body?.stop_reason === "max_tokens") throw new Error("Claude's answer ran too long; try again.");
  const text = (body?.content || []).filter((c) => c.type === "text").map((c) => c.text).at(-1);
  if (!text) throw new Error("Claude's answer had no plan in it.");
  return text;
}

/**
 * One call, a retry after a busy answer (429, 529, 5xx or no answer) honouring retry-after up to 20 s.
 * `fetchFn` is for the tests.
 */
export async function callClaude(body, { apiKey, fetchFn = fetch, sleep = (ms) => new Promise((r) => setTimeout(r, ms)) } = {}) {
  if (!apiKey) throw new Error("ANTHROPIC_API_KEY is not set.");
  for (let attempt = 1; ; attempt++) {
    let res = null;
    try {
      res = await fetchFn(ENDPOINT, {
        method: "POST",
        headers: { "content-type": "application/json", "x-api-key": apiKey, "anthropic-version": API_VERSION, "anthropic-beta": FALLBACK_BETA },
        body: JSON.stringify(body),
        signal: AbortSignal.timeout(180_000),
      });
    } catch { res = null; }
    const busy = !res || res.status === 429 || res.status === 529 || res.status >= 500;
    if (res && res.ok) return res.json();
    if (busy && attempt < 3) {
      const after = Number(res?.headers?.get?.("retry-after"));
      await sleep(Math.min(20, after > 0 ? after : 5 * attempt) * 1000);
      continue;
    }
    let reason = res ? `HTTP ${res.status}` : "no answer";
    try { const e = await res.json(); if (e?.error?.message) reason = e.error.message; } catch { /* not JSON */ }
    throw new Error(busy ? `Claude is busy (${reason}); try again in a few minutes.` : `Claude refused the request: ${reason}`);
  }
}

/** Plans the video: Claude's plan, checked, asked again once with its problems. */
export async function planVideo(idea, opts = {}) {
  let problems = [];
  for (let round = 0; round < 2; round++) {
    const body = await callClaude(requestBody(idea, { ...opts, problems }), opts);
    let plan;
    try { plan = JSON.parse(answerText(body)); } catch (e) { problems = [`Your answer was not the JSON asked for (${e.message}).`]; continue; }
    problems = check(plan, { lead: (idea || "").trim() ? "" : opts.lead });
    if (!problems.length) return { plan, usage: body.usage || null, model: body.model || opts.model };
  }
  throw new Error(`Claude's plan still had problems: ${problems.join(" ")}`);
}
