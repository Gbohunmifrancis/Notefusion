import assert from "node:assert/strict";
import { test } from "node:test";
import { FPS, Director, concatList, ease } from "../video/director.mjs";
import { endCardHtml } from "../video/endcard.mjs";
import { END_CARD_SECONDS, TUNES, answerText, callClaude, check, planVideo, requestBody, schema, systemPrompt } from "../video/plan.mjs";
import { mix, pick, sampleMidi, tune } from "../video/soundtrack.mjs";
import { TAKES, TAKE_IDS } from "../video/takes.mjs";

const GOOD = {
  beats: [
    { take: "hum-record", seconds: 8, caption: "I hummed a hymn into my phone" },
    { take: "solfa", seconds: 5, caption: "It wrote it out in tonic solfa" },
    { take: "parts", seconds: 5, caption: "Soprano, alto, tenor and bass too" },
  ],
  endLine: "Hum it. Read it. Sing it.",
  soundtrack: "old-hundredth",
  caption: "Hum the tune, get the solfa.\nTry it at notefusion.studio",
  hashtags: ["tonicsolfa", "choir", "hymn", "churchmusic", "sightsinging"],
  altText: "A phone screen recording of NoteFusion.",
  notes: "",
};

test("a good plan passes the checks", () => {
  assert.deepEqual(check(GOOD), []);
});

test("the checks name each problem in words Claude can act on", () => {
  const bad = {
    ...GOOD,
    beats: [
      { take: "dance", seconds: 3, caption: "x" },
      { take: "hum-record", seconds: 2, caption: "This revolutionary app is the best one you will ever ever use" },
    ],
    endLine: "",
    soundtrack: "jingle",
    hashtags: ["one"],
  };
  const p = check(bad).join(" | ");
  assert.match(p, /"dance" is not a take/);
  assert.match(p, /hum-record\) needs at least 7 seconds/);
  assert.match(p, /at most 9/);
  assert.match(p, /forbids/);
  assert.match(p, /end line/);
  assert.match(p, /soundtrack/);
  assert.match(p, /hashtags/);
  assert.match(p, /runs .* s with the end card/);
});

test("the hook is held to seven words, later captions to nine", () => {
  const long = { ...GOOD, beats: [{ ...GOOD.beats[0], caption: "one two three four five six seven eight" }, ...GOOD.beats.slice(1)] };
  assert.match(check(long).join(" "), /Beat 1's caption has 8 words; at most 7/);
  const fine = { ...GOOD, beats: [GOOD.beats[0], { ...GOOD.beats[1], caption: "one two three four five six seven eight nine" }, GOOD.beats[2]] };
  assert.deepEqual(check(fine), []);
});

test("every take has a minimum and a description, and the schema offers exactly them", () => {
  for (const id of TAKE_IDS) {
    assert.ok(TAKES[id].min >= 3, id);
    assert.ok(TAKES[id].about.length > 40, id);
  }
  assert.deepEqual(schema().properties.beats.items.properties.take.enum, TAKE_IDS);
  assert.equal(END_CARD_SECONDS, 2.5);
});

test("the request: the model, a cached system prompt with the brand brief, the schema, effort and fallbacks", () => {
  const body = requestBody("choir directors", { model: "claude-opus-5-5", effort: "medium" });
  assert.equal(body.model, "claude-opus-5-5");
  assert.equal(body.max_tokens, 16000);
  assert.equal(body.system[0].cache_control.type, "ephemeral");
  assert.match(body.system[0].text, /video planner/);
  assert.match(body.system[0].text, /Claims we must NOT make/);
  assert.equal(body.output_config.effort, "medium");
  assert.equal(body.output_config.format.type, "json_schema");
  assert.equal(body.fallbacks, "default");
  assert.equal(body.thinking, undefined);
  assert.match(body.messages[0].content, /<idea>\nchoir directors\n<\/idea>/);
  assert.match(body.messages[0].content, /hum-record \(at least 7 s; shows old-hundredth\)/);
  assert.match(body.messages[0].content, /game-scale \(at least 6 s\)/);
  const again = requestBody("x", { problems: ["Beat 1 has no caption."] });
  assert.match(again.messages[0].content, /fix every one:\n- Beat 1 has no caption\./);
  assert.ok(systemPrompt().length > 3000);
});

test("the answer is the last text block; a refusal or a cut-off answer says so", () => {
  assert.equal(answerText({ content: [{ type: "thinking", thinking: "" }, { type: "text", text: "{}" }] }), "{}");
  assert.throws(() => answerText({ stop_reason: "refusal", content: [] }), /declined/);
  assert.throws(() => answerText({ stop_reason: "max_tokens", content: [] }), /too long/);
  assert.throws(() => answerText({ content: [] }), /no plan/);
});

function reply(status, body, headers = {}) {
  return { status, ok: status >= 200 && status < 300, headers: { get: (k) => headers[k.toLowerCase()] ?? null }, json: async () => body };
}

test("a busy Claude is asked again after its retry-after; the key and headers go with every call", async () => {
  const seen = [], slept = [];
  const answers = [reply(529, { error: { message: "overloaded" } }, { "retry-after": "2" }), reply(200, { content: [{ type: "text", text: "{}" }] })];
  const body = await callClaude({ a: 1 }, {
    apiKey: "k", sleep: async (ms) => slept.push(ms),
    fetchFn: async (url, init) => { seen.push({ url, init }); return answers.shift(); },
  });
  assert.deepEqual(body.content[0].text, "{}");
  assert.deepEqual(slept, [2000]);
  assert.equal(seen.length, 2);
  assert.equal(seen[0].url, "https://api.anthropic.com/v1/messages");
  assert.equal(seen[0].init.headers["x-api-key"], "k");
  assert.equal(seen[0].init.headers["anthropic-version"], "2026-10-21");
  assert.equal(seen[0].init.headers["anthropic-beta"], "server-side-fallback-2026-07-01");
});

test("a refused request says Claude's reason; no key never calls", async () => {
  await assert.rejects(callClaude({}, { apiKey: "k", fetchFn: async () => reply(400, { error: { message: "max_tokens is too large" } }) }), /refused the request: max_tokens is too large/);
  await assert.rejects(callClaude({}, { apiKey: "", fetchFn: async () => assert.fail("called") }), /ANTHROPIC_API_KEY/);
  const slept = [];
  await assert.rejects(callClaude({}, { apiKey: "k", sleep: async (ms) => slept.push(ms), fetchFn: async () => reply(429, {}) }), /busy/);
  assert.equal(slept.length, 2);
});

test("a plan with problems is sent back once with them, and the fixed plan is taken", async () => {
  const sent = [];
  const plans = [{ ...GOOD, endLine: "" }, GOOD];
  const out = await planVideo("idea", {
    apiKey: "k",
    fetchFn: async (_, init) => { sent.push(JSON.parse(init.body)); return reply(200, { model: "claude-opus-5-5", usage: { input_tokens: 1 }, content: [{ type: "text", text: JSON.stringify(plans.shift()) }] }); },
  });
  assert.equal(out.plan.endLine, GOOD.endLine);
  assert.equal(out.model, "claude-opus-5-5");
  assert.equal(sent.length, 2);
  assert.match(sent[1].messages[0].content, /end line needs/);
});

test("piano samples: names, the nearest sample and its rate with the tuning taken out", () => {
  assert.equal(sampleMidi("C4"), 60);
  assert.equal(sampleMidi("Ds4"), 63);
  assert.equal(sampleMidi("A0".replace("0", "4")), 69);
  assert.throws(() => sampleMidi("E4"));
  const bank = [{ midi: 60, cents: 0 }, { midi: 63, cents: 10 }];
  assert.equal(pick(bank, 60).rate, 1);
  assert.equal(pick(bank, 64).sample.midi, 63);
  assert.ok(Math.abs(pick(bank, 64).rate - Math.pow(2, 0.9 / 12)) < 1e-12);
});

test("the mix puts each note at its beat, loops the tune and fills exactly the length", () => {
  const rate = 1000;
  const data = new Float32Array(5000).fill(1);
  const tune = { notes: [{ pitchMidi: 60, startBeat: 0, durBeats: 1 }, { pitchMidi: 60, startBeat: 2, durBeats: 1 }], tempo: 60, beatsPerBar: 4 };
  const out = mix(tune, 10, { rate, samples: [{ midi: 60, cents: 0, data }] }, { gain: 1, startAt: 0 });
  assert.equal(out.length, 10_000);
  assert.ok(out[500] > 0.99);      // first note held
  assert.ok(out[1600] < 0.01);     // gone after its release
  assert.ok(out[2500] > 0.99);     // second note at beat 2
  assert.ok(out[7500] > 0.99);     // looped: a round is 3 beats + a bar's rest = 7 s
  assert.ok(out[6500] < 0.01);
});

test("ease starts and ends still and passes the middle at half way", () => {
  assert.equal(ease(0), 0);
  assert.equal(ease(1), 1);
  assert.equal(ease(0.5), 0.5);
  assert.ok(ease(0.1) < 0.1 && ease(0.9) > 0.9);
});

test("the concat list holds each picture its frames and lists the last one twice", () => {
  const list = concatList([{ file: "/a/p1.jpg", frames: 30 }, { file: "/a/it's.jpg", frames: 3 }]);
  assert.equal(list, "ffconcat version 1.0\nfile '/a/p1.jpg'\nduration 1.000000\nfile '/a/it'\\''s.jpg'\nduration 0.100000\nfile '/a/it'\\''s.jpg'\n");
});

test("fit stretches or trims a take to its length on its last picture", () => {
  const d = Object.create(Director.prototype);
  d.shots = [{ frames: 40 }, { frames: 10 }];
  d.fit(3);
  assert.equal(d.shots[1].frames, 3 * FPS - 40);
  d.fit(1);
  assert.equal(d.shots[1].frames, 1);
});

test("the end card escapes its line and credits the piano", () => {
  const html = endCardHtml("Hum <it> & \"read\" it");
  assert.match(html, /Hum &lt;it&gt; &amp; &quot;read&quot; it/);
  assert.match(html, /Salamander Grand Piano V3 by Alexander Holm, CC BY 3.0/);
  assert.match(html, /notefusion\.studio/);
});

test("the recent posts go to Claude so the next video takes another angle", () => {
  const body = requestBody("", { recent: ["Hum it.\n\n#choir", "Four parts from one hum"] });
  assert.match(body.messages[0].content, /<recent>\n- Hum it\. #choir\n- Four parts from one hum\n<\/recent>/);
  assert.match(body.messages[0].content, /\(none: choose the strongest angle from the brief\)/);
  assert.doesNotMatch(requestBody("x").messages[0].content, /<recent>/);
});

test("each two-hour slot of a day opens on its own feature, told its own way, and the look alternates", async () => {
  const { ANGLES, FORMATS, FREE_TUNES, angleFor } = await import("../video/angles.mjs");
  const day = [...Array(12)].map((_, s) => angleFor(new Date(Date.UTC(2026, 10, 2, s * 2, 47))));
  assert.equal(new Set(day.map((d) => d.angle)).size, 12);
  assert.equal(new Set(day.map((d) => d.lead)).size, 12);
  assert.equal(new Set(day.map((d) => d.format)).size, 12);
  assert.deepEqual(day.slice(0, 2).map((d) => d.theme), ["dark", "light"]);
  assert.equal(new Set(day.map((d) => d.look)).size, 3);
  const tomorrow = angleFor(new Date(Date.UTC(2026, 10, 3, 0, 47)));
  assert.notEqual(tomorrow.angle, day[0].angle);
  assert.notEqual(tomorrow.format, day[0].format);
  // One angle per take: every feature gets its turn, and each lead is a take the director can film.
  assert.deepEqual(ANGLES.map((a) => a.lead).sort(), [...TAKE_IDS].sort());
  assert.ok(FORMATS.length >= 12);
  for (const t of FREE_TUNES) assert.ok(TUNES.includes(t), t);
  const body = requestBody("", { angle: "Choir directors", lead: "game-staff", format: "A quiz to the viewer.", tune: "abide-with-me" });
  assert.match(body.messages[0].content, /today's angle for this video: Choir directors/);
  assert.match(body.messages[0].content, /Open on the take "game-staff"/);
  assert.match(body.messages[0].content, /How to tell it this time: A quiz to the viewer\./);
  assert.match(body.messages[0].content, /The tune for the piano, unless your takes show a tune: abide-with-me\./);
  const mine = requestBody("my idea", { angle: "Choir directors", lead: "game-staff", format: "A quiz." }).messages[0].content;
  assert.doesNotMatch(mine, /today's angle|Open on the take|How to tell it/);
});

test("a scheduled video opens on its angle's take and does not fall back on the old sequence", () => {
  const plan = {
    ...GOOD,
    beats: [
      { take: "game-staff", seconds: 8, caption: "Can you read this note?" },
      { take: "game-which-note", seconds: 8, caption: "Now name it by ear" },
    ],
    soundtrack: "abide-with-me",
  };
  assert.deepEqual(check(plan, { lead: "game-staff" }), []);
  assert.match(check(plan, { lead: "transpose" }).join(" "), /first beat must be the take "transpose"/);
  const old = { ...GOOD, beats: [{ take: "fix-note", seconds: 6, caption: "One note was wrong" }, ...GOOD.beats] };
  assert.match(check(old, { lead: "fix-note" }).join(" "), /at most one of hum-record/);
  // A video that opens on a core take may use the others.
  assert.deepEqual(check(GOOD, { lead: "hum-record" }), []);
  const twice = { ...GOOD, beats: [...GOOD.beats, GOOD.beats[1]] };
  assert.match(check(twice).join(" "), /each take once/);
});

test("the piano plays the tune the takes show, and any tune when they show none", () => {
  assert.deepEqual(check({ ...GOOD, soundtrack: "amazing-grace" }), []);
  assert.match(check({ ...GOOD, soundtrack: "abide-with-me" }).join(" "), /The takes show old-hundredth and amazing-grace: the soundtrack must be one of them/);
  const games = { ...GOOD, beats: [{ take: "game-which-note", seconds: 8, caption: "Name this note" }, { take: "game-scale", seconds: 8, caption: "Now the scale" }] };
  assert.deepEqual(check({ ...games, soundtrack: "lead-kindly-light" }), []);
  assert.match(check({ ...games, soundtrack: "jingle" }).join(" "), /soundtrack must be one of/);
});

test("every tune a plan may choose is one the piano can play: a hymn page's own notes, or Old Hundredth", () => {
  for (const id of TUNES) {
    const t = tune(id);
    assert.ok(t.notes.length >= 20 && t.tempo > 0 && t.beatsPerBar > 0, id);
  }
  assert.throws(() => tune("../secrets"), /No tune/);
});

test("the practice demo the arcade takes play is a whole deal of each game, answers included", async () => {
  const { practiceDemo } = await import("../lib/shoot.mjs");
  const demo = practiceDemo();
  assert.equal(demo.progress.track, "playful");
  assert.ok(demo.next.notes.length > 0);
  for (const game of ["which-note", "staff", "hymn", "which-scale"]) {
    const deal = demo["game:" + game];
    assert.equal(deal.game, game);
    assert.ok(deal.rounds.length >= 4, game);
    for (const r of deal.rounds) assert.ok(r.choices.includes(r.answer), `${game} round ${r.index}`);
  }
});
