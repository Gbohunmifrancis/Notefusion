// Stills of the real app for briefing outside video tools (docs/marketing/muse): every take filmed as make.mjs films
// it, against the same demo data, and its last picture kept as a clean 1080×1920 PNG (no caption, no tap ring).
// Run from the repo root after the site is built (node tools/blog/build.mjs).
//
//   node tools/social/video/stills.mjs --out docs/marketing/muse/screens [--theme dark|light] [--take id ...]
import fs from "node:fs";
import path from "node:path";
import { parseArgs } from "node:util";
import { Director } from "./director.mjs";
import { IDENTIFY, openStudio } from "./studio.mjs";
import { TAKES } from "./takes.mjs";

const { values } = parseArgs({
  options: {
    out: { type: "string" }, theme: { type: "string", default: "dark" }, take: { type: "string", multiple: true },
    chromium: { type: "string" }, seconds: { type: "string", default: "8" },
  },
});
if (!values.out) { console.error("Usage: node tools/social/video/stills.mjs --out DIR [--theme dark|light] [--take id ...]"); process.exit(2); }
const ids = values.take?.length ? values.take : Object.keys(TAKES);
const out = path.resolve(values.out);
fs.mkdirSync(out, { recursive: true });
const studio = await openStudio({ theme: values.theme, executablePath: values.chromium || process.env.CHROMIUM_PATH });
const frames = path.join(out, ".frames");
try {
  for (const id of ids) {
    const page = await studio.newPage();
    try {
      const d = new Director(page, path.join(frames, id));
      await page.goto(studio.origin + "/", { waitUntil: "domcontentloaded" });
      await d.setCaption("");
      await TAKES[id].run(d, { origin: studio.origin, seconds: Number(values.seconds), identify: IDENTIFY });
      await page.evaluate(() => {
        for (const sel of ["#nf-vid-cap", "#nf-vid-ring"]) { const el = document.getElementById(sel.slice(1)); if (el) el.style.display = "none"; }
      });
      await page.waitForTimeout(400);
      const file = path.join(out, `${id}${values.theme === "light" ? "-light" : ""}.png`);
      await page.screenshot({ path: file, type: "png", scale: "device", animations: "disabled" });
      console.log(`[stills] ${id} → ${path.relative(process.cwd(), file)}`);
    } catch (e) {
      console.error(`[stills] ${id} failed: ${e.message.split("\n")[0]}`);
    } finally {
      await page.close();
    }
  }
} finally {
  await studio.close();
  fs.rmSync(frames, { recursive: true, force: true });
}
if (studio.errors.length) console.error(`[stills] page errors: ${studio.errors.join("; ").slice(0, 300)}`);
