// One video: Claude's plan (or --plan-file) → each take filmed frame by frame → the end card → the piano under it →
// a 1080×1920 H.264 MP4 at 30 fps with AAC sound, its poster frame, and post.json (caption, hashtags, alt text, notes,
// the plan, the model and tokens it used). Run from the repo root after the site is built (node tools/blog/build.mjs).
//
//   node tools/social/video/make.mjs --idea "choir directors and the four parts" --out out/video
//   node tools/social/video/make.mjs --plan-file plan.json --out out/video        (no Claude call)
import { execFileSync } from "node:child_process";
import fs from "node:fs";
import path from "node:path";
import { parseArgs } from "node:util";
import { Director, FPS, concatList } from "./director.mjs";
import { endCardHtml } from "./endcard.mjs";
import { angleFor } from "./angles.mjs";
import { END_CARD_SECONDS, check, planVideo } from "./plan.mjs";
import { writeSoundtrack } from "./soundtrack.mjs";
import { IDENTIFY, openStudio } from "./studio.mjs";
import { TAKES } from "./takes.mjs";

/** The whole video: every beat's pictures, then the end card's. */
export async function film(plan, { out, theme = "dark", look = "white", executablePath, relayCdn = false, chromium, log = console.log } = {}) {
  const studio = await openStudio({ theme, executablePath, relayCdn, chromium });
  const shots = [];
  try {
    for (const [i, beat] of plan.beats.entries()) {
      const page = await studio.newPage();
      const d = new Director(page, path.join(out, "frames", `beat-${i + 1}`), { look });
      const started = Date.now();
      await page.goto(studio.origin + "/", { waitUntil: "domcontentloaded" });
      await d.setCaption(beat.caption, { hook: i === 0 });
      await TAKES[beat.take].run(d, { origin: studio.origin, seconds: beat.seconds, identify: IDENTIFY });
      d.fit(beat.seconds);
      shots.push(...d.shots);
      log(`[video] beat ${i + 1} ${beat.take}: ${d.seconds.toFixed(1)} s, ${d.shots.length} pictures, ${((Date.now() - started) / 1000).toFixed(0)} s to film`);
      await page.close();
    }
    const page = await studio.newPage();
    await page.goto(studio.origin + "/", { waitUntil: "domcontentloaded" });
    await page.setContent(endCardHtml(plan.endLine), { waitUntil: "load" });
    await page.evaluate(() => document.fonts.ready);
    const d = new Director(page, path.join(out, "frames", "end"));
    await d.hold(END_CARD_SECONDS);
    shots.push(...d.shots);
    await page.close();
    if (studio.errors.length) log(`[video] page errors: ${studio.errors.join("; ").slice(0, 400)}`);
  } finally {
    await studio.close();
  }
  return shots;
}

/** Encodes the pictures and the soundtrack into video.mp4 and the poster; returns their paths and the length. */
export function encode(shots, soundtrack, out) {
  const list = path.join(out, "frames", "list.ffconcat");
  fs.writeFileSync(list, concatList(shots));
  const seconds = shots.reduce((s, x) => s + x.frames, 0) / FPS;
  const music = writeSoundtrack(soundtrack, seconds, path.join(out, "frames", "music.wav"));
  const video = path.join(out, "video.mp4");
  execFileSync("ffmpeg", ["-y", "-loglevel", "error", "-f", "concat", "-safe", "0", "-i", list, "-i", music,
    "-vf", `fps=${FPS},scale=1080:1920:flags=lanczos,format=yuv420p`, "-c:v", "libx264", "-preset", "medium", "-crf", "19",
    "-profile:v", "high", "-c:a", "aac", "-b:a", "192k", "-shortest", "-movflags", "+faststart", video]);
  const poster = path.join(out, "poster.jpg");
  execFileSync("ffmpeg", ["-y", "-loglevel", "error", "-ss", "1.0", "-i", video, "-frames:v", "1", "-q:v", "3", poster]);
  return { video, poster, seconds };
}

async function main() {
  const { values } = parseArgs({
    options: {
      idea: { type: "string", default: "" }, "plan-file": { type: "string" }, out: { type: "string", default: "out/video" },
      theme: { type: "string", default: "dark" }, "executable-path": { type: "string" }, "relay-cdn": { type: "boolean", default: false },
      "keep-frames": { type: "boolean", default: false }, "avoid-file": { type: "string" },
    },
  });
  // "auto" (the scheduled runs): the day's slot sets the angle and alternates dark and light.
  const rotation = angleFor();
  const theme = values.theme === "auto" ? rotation.theme : values.theme;
  const angle = values.idea.trim() ? "" : rotation.angle;
  const look = angle ? rotation.look : "white";
  const out = path.resolve(values.out);
  fs.rmSync(out, { recursive: true, force: true });
  fs.mkdirSync(out, { recursive: true });

  let plan, model = null, usage = null;
  if (values["plan-file"]) {
    plan = JSON.parse(fs.readFileSync(values["plan-file"], "utf8"));
    const problems = check(plan);
    if (problems.length) throw new Error(`The plan file has problems: ${problems.join(" ")}`);
  } else {
    // The recent posts' captions (GET /api/social/automation/recent), so a scheduled video says something new.
    let recent = [];
    if (values["avoid-file"] && fs.existsSync(values["avoid-file"])) {
      try { recent = JSON.parse(fs.readFileSync(values["avoid-file"], "utf8")).captions || []; } catch { recent = []; }
    }
    ({ plan, model, usage } = await planVideo(values.idea, {
      recent,
      angle,
      ...(angle ? { lead: rotation.lead, format: rotation.format, tune: rotation.tune } : {}),
      apiKey: process.env.ANTHROPIC_API_KEY,
      model: process.env.ANTHROPIC_MODEL || "claude-opus-5-5",
      effort: process.env.ANTHROPIC_EFFORT || "medium",
    }));
    console.log(`[video] planned by ${model}: ${plan.beats.map((b) => `${b.take} ${b.seconds}s`).join(" → ")}`);
  }

  const shots = await film(plan, { out, theme, look, executablePath: values["executable-path"], relayCdn: values["relay-cdn"] });
  const { video, poster, seconds } = encode(shots, plan.soundtrack, out);
  const caption = `${plan.caption.trim()}\n\n${plan.hashtags.map((t) => "#" + String(t).replace(/^#+/, "")).join(" ")}`;
  fs.writeFileSync(path.join(out, "caption.txt"), caption);
  fs.writeFileSync(path.join(out, "post.json"), JSON.stringify({
    video: path.basename(video), poster: path.basename(poster), seconds: Number(seconds.toFixed(2)), bytes: fs.statSync(video).size,
    caption, altText: plan.altText, notes: plan.notes, angle: angle || null, format: angle ? rotation.format : null, theme, look, plan, model, usage,
  }, null, 2) + "\n");
  if (!values["keep-frames"]) fs.rmSync(path.join(out, "frames"), { recursive: true, force: true });
  console.log(`[video] ${video}: ${seconds.toFixed(1)} s, ${(fs.statSync(video).size / 1e6).toFixed(1)} MB`);
}

if (import.meta.url === `file://${process.argv[1]}`) {
  main().catch((e) => { console.error(`[video] ${e.message}`); process.exit(1); });
}
