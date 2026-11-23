/**
 * The Christmas 2026 custom store listing's graphics.
 *
 *   node mobile/store/christmas/render.mjs
 *
 * Into `out/`:
 *
 *   icon-512.png          512 × 512, 32-bit: the app icon (mobile/assets/icon.png) wearing the season's cap where
 *                         components/season/Costume `MarkCostume` puts it on the brand mark (lib/season `costumeOnMark`).
 *   feature-graphic.png   1024 × 500, 24-bit: night navy and pine, the capped icon, "Carols in Tonic Solfa" and
 *                         Silent Night's opening as the engine labels it; the middle 40% left to Play's play button.
 *   xmas-01-carols.png    1080 × 1920, 24-bit: the Hymns tab with the Christmas shelf.
 *   xmas-02-parts.png     the Result's Parts panel on Silent Night: soprano, alto, tenor and bass.
 *   xmas-03-staff.png     the Result's staff view of Silent Night, Solfa | Staff on Staff.
 *
 * Every screen is rebuilt from `mobile/src` (see lib/hymns.mjs, lib/result.mjs), every syllable comes from the app's
 * own solfa engine (`src/lib/solfa.ts`, imported as it ships) over the website's hymn pack and the carol pack's parts,
 * and the stave is engraved by the app's own engraver asset. The build fails rather than write a picture that breaks
 * a rule it checks; the pages it loads stay in `.build/` when it does.
 */

import { createRequire } from "node:module";
import { execSync } from "node:child_process";
import { mkdirSync, readFileSync, rmSync, statSync, writeFileSync } from "node:fs";
import { join } from "node:path";
import { pathToFileURL } from "node:url";

import { CAROLS, C, ICON_PNG, MARK_H, MARK_PNG, MARK_W, SILENT_NIGHT, markCap, opening, partsFor, resultFromHymn } from "./lib/app.mjs";
import { engrave } from "./lib/engrave.mjs";
import { hymnsScreen } from "./lib/hymns.mjs";
import { resultScreen } from "./lib/result.mjs";
import { DEVICE_H, DEVICE_W, FONT_FACES } from "./lib/ui.mjs";
import { H, W, fileUrl, screenshotPage } from "./lib/frame.mjs";
import { inspect } from "../lib/checks.mjs";

const HERE = import.meta.dirname;
const BUILD = join(HERE, ".build");
const OUT = join(HERE, "out");
for (const d of [BUILD, OUT]) mkdirSync(d, { recursive: true });

function playwright() {
  const req = createRequire(import.meta.url);
  try {
    return req("playwright");
  } catch {
    return createRequire(join(execSync("npm root -g").toString().trim(), "/"))("playwright");
  }
}

const browser = await playwright().chromium.launch({ args: ["--allow-file-access-from-files", "--font-render-hinting=none"] });
const problems = [];

/** A PNG's IHDR: what Play reads (size, bit depth, colour type 2 = RGB, 6 = RGBA). */
function pngInfo(path) {
  const b = readFileSync(path);
  return { width: b.readUInt32BE(16), height: b.readUInt32BE(20), depth: b[24], colorType: b[25], bytes: b.length };
}

async function open(html, name, { width, height, scale = 1 }) {
  const path = join(BUILD, `${name}.html`);
  writeFileSync(path, html, "utf8");
  const page = await browser.newPage({ viewport: { width, height }, deviceScaleFactor: scale });
  page.on("pageerror", (e) => problems.push(`${name}: page error ${e.message}`));
  await page.goto(pathToFileURL(path).href, { waitUntil: "load" });
  await page.evaluate(() => document.fonts.ready.then(() => true));
  await page.waitForTimeout(250);
  return page;
}

// ─── The data, from the engine ───────────────────────────────────────────────

const sheet = resultFromHymn(SILENT_NIGHT);
/** The staves' notes: Silent Night's first four, as the engine names them. */
const syl = sheet.notes.slice(0, 4).map((n) => n.solfa + n.octaveMark);
const silentOpening = opening(SILENT_NIGHT);

// ─── The screens, at 3× (1236 × 2745), to be framed ──────────────────────────

const staff = await engrave(browser, { notes: sheet.notes, keyText: sheet.key, timeSignature: sheet.timeSignature, width: DEVICE_W - 32 - 2 });
if (staff.heads !== sheet.notes.length) problems.push(`staff: the engraver drew ${staff.heads} heads for ${sheet.notes.length} notes`);

const SCREENS = {
  hymns: hymnsScreen(),
  parts: resultScreen({ sheet, title: SILENT_NIGHT.title, parts: partsFor("silent-night"), panel: "parts", scrollTo: "#partsPanel" }),
  staff: resultScreen({ sheet, title: SILENT_NIGHT.title, view: "staff", staffSvg: staff.svg, scrollTo: "#actions" }),
};

const shots = {};
for (const [name, html] of Object.entries(SCREENS)) {
  const page = await open(html, `screen-${name}`, { width: DEVICE_W, height: DEVICE_H, scale: 3 });
  const check = await inspect(page);
  const facts = await page.evaluate(() => {
    const over = (sel) =>
      [...document.querySelectorAll(sel)].filter((el) => el.scrollWidth > el.clientWidth + 1).map((el) => el.textContent);
    const box = (sel) => document.querySelector(sel)?.getBoundingClientRect() ?? null;
    return {
      cardsCut: over(".carolSolfa"),
      sheet: box("#solfaSheet"),
      dock: box("#dock"),
      panel: box("#partsPanel"),
      readingRow: box("#readingRow"),
      score: box("#score"),
      voices: [...document.querySelectorAll(".voiceName")].map((el) => [el.textContent, el.getBoundingClientRect().top]),
    };
  });
  if (facts.cardsCut.length) problems.push(`${name}: a carol card's solfa is cut: ${facts.cardsCut.join(" / ")}`);
  if (name === "parts") {
    // Nothing of the solfa sheet below may show but the first bar row's top 12 dp (its "1" starts lower).
    if (facts.sheet && DEVICE_H - facts.sheet.top > 12) problems.push(`parts: ${Math.round(DEVICE_H - facts.sheet.top)} dp of the solfa sheet show`);
    const hidden = facts.voices.filter(([, top]) => top > facts.dock.top - 20).map(([v]) => v);
    if (hidden.length) problems.push(`parts: ${hidden.join(", ")} under the dock`);
    if (facts.panel.top < 30) problems.push("parts: the panel's head is under the status bar");
  }
  if (name === "staff" && facts.readingRow.top < 30) problems.push("staff: Solfa | Staff is under the status bar");
  console.log(`  screen ${name}: ${check.below.length} leaf boxes below the fold${name === "hymns" ? " (the list scrolls)" : ""}`);
  const png = join(BUILD, `screen-${name}.png`);
  await page.screenshot({ path: png });
  shots[name] = png;
  await page.close();
}

// ─── The framed screenshots ──────────────────────────────────────────────────

const LOCK_H = 66;
const lockCap = markCap(LOCK_H);
const lockup = {
  mark: fileUrl(MARK_PNG),
  markW: (LOCK_H * MARK_W) / MARK_H,
  markH: LOCK_H,
  cap: lockCap,
};

const FRAMES = [
  {
    file: "xmas-01-carols.png",
    lines: [[["Your carols in"]], [["Tonic Solfa", true]]],
    sub: "Silent Night, Joy to the World and more.",
    screen: shots.hymns,
    side: shots.parts,
    lockup,
    seed: 11,
  },
  {
    file: "xmas-02-parts.png",
    lines: [[["Alto, tenor, bass"]], [["for your choir", true]]],
    sub: "Silent Night in four parts, each one written in solfa.",
    screen: shots.parts,
    side: shots.staff,
    seed: 23,
  },
  {
    file: "xmas-03-staff.png",
    lines: [[["Every carol in"]], [["staff and solfa", true]]],
    sub: "Silent Night engraved, the solfa under every note.",
    screen: shots.staff,
    side: shots.hymns,
    seed: 37,
  },
];

for (const f of FRAMES) {
  const html = screenshotPage({ ...f, screen: fileUrl(f.screen), side: f.side ? fileUrl(f.side) : null, syl });
  const page = await open(html, f.file.replace(".png", ""), { width: W, height: H });
  await page.waitForTimeout(300);
  const m = await page.evaluate(() => {
    const head = document.getElementById("head").getBoundingClientRect();
    const sub = document.getElementById("sub");
    const lh = parseFloat(getComputedStyle(sub).lineHeight);
    const lines = [...document.querySelectorAll(".hl")].map((el) => {
      const r = document.createRange();
      r.selectNodeContents(el);
      return r.getBoundingClientRect().right;
    });
    return {
      bottom: head.bottom,
      subLines: Math.round(sub.getBoundingClientRect().height / lh),
      lineRight: Math.max(...lines),
      phoneTop: document.getElementById("phone").getBoundingClientRect().top,
    };
  });
  if (m.bottom > H / 4) problems.push(`${f.file}: text runs to ${Math.round(m.bottom)} px, past the top quarter (${H / 4})`);
  if (m.lineRight > W - 40) problems.push(`${f.file}: a headline line runs to ${Math.round(m.lineRight)} px`);
  if (m.subLines > 2) problems.push(`${f.file}: the subline takes ${m.subLines} lines`);
  if (m.phoneTop < m.bottom + 40) problems.push(`${f.file}: the phone crowds the text`);
  await page.screenshot({ path: join(OUT, f.file) });
  await page.close();
}

// ─── The icon: the app icon with the cap where MarkCostume puts it ──────────

/**
 * In mobile/assets/icon.png the white mark (331 × 438 in brand/mark.png) is drawn at (258, 174), 510 × 676 px of the
 * 1024 square (measured off its pixels). The cap goes on that box exactly as on any mark over 30 px tall. The icon and
 * its cap are then drawn at ICON_FIT about the square's centre, lowered a little, so the cap clears the top edge and
 * Play's rounded mask with room to spare, over the icon at full size (its own blue, so the field is seamless; its mark
 * lies wholly under the scaled copy).
 */
const ICON_MARK = { x: 258, y: 174, h: 676 };
const ICON_FIT = 0.9;
const ICON_DROP = 34;
const iconCap = markCap(ICON_MARK.h);
const iconHtml = `<!doctype html><html><head><meta charset="utf-8"><style>
* { margin: 0; padding: 0; } html, body { width: 1024px; height: 1024px; overflow: hidden; background: transparent; }
</style></head><body>
<!-- The field is the icon itself, unscaled, under the scaled one: the same decoded blue, so no seam where they meet. -->
<img src="${fileUrl(ICON_PNG)}" style="position:absolute;left:0;top:0;width:1024px;height:1024px">
<div style="position:absolute;inset:0;transform-origin:512px 512px;transform:translateY(${ICON_DROP}px) scale(${ICON_FIT})">
  <img src="${fileUrl(ICON_PNG)}" style="position:absolute;left:0;top:0;width:1024px;height:1024px">
  <div style="position:absolute;left:${ICON_MARK.x + iconCap.left}px;top:${ICON_MARK.y + iconCap.top}px;width:${iconCap.width}px;height:${iconCap.height}px">${iconCap.svg}</div>
</div>
</body></html>`;
{
  const page = await open(iconHtml, "icon", { width: 1024, height: 1024, scale: 0.5 });
  // Chromium writes an opaque screenshot as 24-bit RGB; Play asks for a 32-bit icon, so the capture goes through a
  // canvas, whose PNG encoder always writes RGBA (every pixel opaque: the square is full bleed, Play masks it).
  const rgb = await page.screenshot({ omitBackground: true });
  const rgba = await page.evaluate(async (src) => {
    const img = new Image();
    img.src = src;
    await img.decode();
    const c = document.createElement("canvas");
    c.width = img.naturalWidth;
    c.height = img.naturalHeight;
    c.getContext("2d").drawImage(img, 0, 0);
    return c.toDataURL("image/png");
  }, `data:image/png;base64,${rgb.toString("base64")}`);
  writeFileSync(join(OUT, "icon-512.png"), Buffer.from(rgba.split(",")[1], "base64"));
  // The square must stay the icon's blue to its corners (Play masks it), and the cap clear the top edge.
  const capTop = await page.evaluate(() => {
    const svg = document.querySelector("svg g");
    return svg.getBoundingClientRect().top;
  });
  if (capTop < 40) problems.push(`icon: the cap reaches ${Math.round(capTop)} px from the top of 1024`);
  await page.close();
}

// ─── The feature graphic ─────────────────────────────────────────────────────

const FG_W = 1024;
const FG_H = 500;
/** Play may lay a play button over the middle: nothing that matters between these. */
const MIDDLE = [FG_W * 0.3, FG_W * 0.7];
const EDGE = 48;
/** Snow over the field: the season's flakes (white, faint), scattered by a seeded generator so the picture repeats. */
function flakes(count, seed) {
  let a = seed >>> 0;
  const r = () => {
    a = (a + 0x6d2b79f5) >>> 0;
    let t = Math.imul(a ^ (a >>> 15), a | 1);
    t ^= t + Math.imul(t ^ (t >>> 7), t | 61);
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };
  return Array.from({ length: count }, () => {
    const x = (r() * FG_W).toFixed(1);
    const y = (r() * FG_H).toFixed(1);
    return `<circle cx="${x}" cy="${y}" r="${(1 + r() * 1.8).toFixed(2)}" fill="${C.snow}" fill-opacity="${(0.12 + r() * 0.32).toFixed(2)}"/>`;
  }).join("");
}

/**
 * Decoration under Play's button: Silent Night's first four notes as heads on the stave that crosses the middle, each
 * at its pitch's place (a line is two steps), from the engine's own notes. No syllables: the words to read are right.
 */
function staveNotes() {
  const curve = (t, i) => {
    const u = 1 - t;
    const P = [[-20, 330], [260, 270], [700, 420], [1044, 330]];
    const x = u * u * u * P[0][0] + 3 * u * u * t * P[1][0] + 3 * u * t * t * P[2][0] + t * t * t * P[3][0];
    const y = u * u * u * P[0][1] + 3 * u * u * t * P[1][1] + 3 * u * t * t * P[2][1] + t * t * t * P[3][1];
    return [x, y + i * 11];
  };
  const at = (x) => {
    let t = 0;
    for (let k = 0; k < 40; k++) t += (x - curve(t, 0)[0]) / 1100;
    return curve(t, 0)[1];
  };
  // Treble-staff steps above the bottom line (E4): a step is half a line gap; letters as a flat key spells them.
  const LETTER = [0, 1, 1, 2, 2, 3, 4, 4, 5, 5, 6, 6];
  const step = (midi) => (Math.floor(midi / 12) - 1) * 7 + LETTER[midi % 12] - (4 * 7 + 2);
  return sheet.notes
    .slice(0, 4)
    .map((n, k) => {
      const x = 400 + k * 76;
      const y = at(x) + 44 - step(n.pitchMidi) * 5.5;
      return `<ellipse cx="${x}" cy="${y.toFixed(1)}" rx="10" ry="7" transform="rotate(-24 ${x} ${y.toFixed(1)})" fill="rgba(118,152,228,0.34)"/>` +
        `<path d="M${x + 9} ${(y - 2).toFixed(1)}l0 -40" stroke="rgba(118,152,228,0.34)" stroke-width="2" stroke-linecap="round"/>`;
    })
    .join("");
}

const featureHtml = `<!doctype html><html><head><meta charset="utf-8"><style>
${FONT_FACES}
* { margin: 0; padding: 0; box-sizing: border-box; }
html, body { width: ${FG_W}px; height: ${FG_H}px; overflow: hidden; background: #070B19; }
body { -webkit-font-smoothing: antialiased; text-rendering: geometricPrecision; }
.key { position: absolute; }
</style></head><body>
<div style="position:absolute;inset:0;background:
  radial-gradient(ellipse 440px 330px at 182px 250px, rgba(46,138,102,0.62), rgba(46,138,102,0) 70%),
  radial-gradient(ellipse 520px 300px at 850px 250px, rgba(46,138,102,0.30), rgba(46,138,102,0) 72%),
  radial-gradient(ellipse 600px 240px at 512px 520px, rgba(48,84,190,0.30), rgba(48,84,190,0) 70%),
  linear-gradient(180deg,#070B19 0%,#08102A 55%,#0A1331 100%)"></div>
<svg width="${FG_W}" height="${FG_H}" style="position:absolute;inset:0">
  ${[0, 1, 2, 3, 4]
    .map((i) => `<path d="M-20 ${330 + i * 11}C260 ${270 + i * 11} 700 ${420 + i * 11} 1044 ${330 + i * 11}" fill="none" stroke="rgba(132,160,222,0.20)" stroke-width="1.3"/>`)
    .join("")}
  ${flakes(48, 5)}
  ${staveNotes()}
</svg>
<img class="key" id="tile" src="${fileUrl(join(OUT, "icon-512.png"))}" style="left:72px;top:134px;width:220px;height:220px;border-radius:50px;box-shadow:0 24px 60px rgba(0,0,0,0.45), 0 0 0 1px rgba(255,255,255,0.06)">
<div class="key" id="words" style="left:732px;top:130px;width:${FG_W - 732 - EDGE}px">
  <div style="font-family:Geist_700Bold;font-size:44px;line-height:48px;letter-spacing:-1.4px;color:#F3F6FB">Carols in</div>
  <div style="font-family:Geist_700Bold;font-size:44px;line-height:48px;letter-spacing:-1.4px;color:#9CC2FF;white-space:nowrap">Tonic Solfa</div>
  <div style="margin-top:30px;font-family:Geist_500Medium;font-size:14px;line-height:18px;letter-spacing:1.6px;text-transform:uppercase;color:${C.candle}">${SILENT_NIGHT.title}</div>
  <div style="margin-top:10px;align-self:flex-start;display:inline-block;padding:9px 14px;border-radius:14px;border:1px solid ${C.pineLine};background:${C.pineSoft};
    font-family:JetBrainsMono_600SemiBold;font-size:20px;letter-spacing:1.4px;color:#F3F6FB;white-space:nowrap">${silentOpening}</div>
</div>
</body></html>`;
{
  const page = await open(featureHtml, "feature-graphic", { width: FG_W, height: FG_H });
  const boxes = await page.evaluate(() =>
    [...document.querySelectorAll(".key, .key *")].map((el) => {
      const r = el.getBoundingClientRect();
      return { what: el.id || el.textContent.trim().slice(0, 20), l: r.left, r: r.right, t: r.top, b: r.bottom };
    }),
  );
  for (const b of boxes) {
    if (b.r > MIDDLE[0] && b.l < MIDDLE[1]) problems.push(`feature: "${b.what}" reaches into the middle 40% (${Math.round(b.l)}–${Math.round(b.r)})`);
    if (b.l < EDGE || b.r > FG_W - EDGE || b.t < EDGE || b.b > FG_H - EDGE) problems.push(`feature: "${b.what}" is within ${EDGE} px of an edge`);
  }
  await page.screenshot({ path: join(OUT, "feature-graphic.png") });
  await page.close();
}

await browser.close();

// ─── What Play checks ────────────────────────────────────────────────────────

const SPECS = [
  ["icon-512.png", 512, 512, 6, 1024 * 1024],
  ["feature-graphic.png", 1024, 500, 2, 15 * 1024 * 1024],
  ...FRAMES.map((f) => [f.file, 1080, 1920, 2, 8 * 1024 * 1024]),
];
for (const [file, w, h, colorType, maxBytes] of SPECS) {
  const info = pngInfo(join(OUT, file));
  const ok = info.width === w && info.height === h && info.depth === 8 && info.colorType === colorType && info.bytes < maxBytes;
  console.log(`  ${file}: ${info.width}×${info.height}, ${info.colorType === 6 ? "32-bit RGBA" : info.colorType === 2 ? "24-bit RGB" : `colour type ${info.colorType}`}, ${Math.round(statSync(join(OUT, file)).size / 1024)} KB`);
  if (!ok) problems.push(`${file}: not ${w}×${h} ${colorType === 6 ? "RGBA" : "RGB"} under ${maxBytes} bytes`);
}

if (problems.length === 0) rmSync(BUILD, { recursive: true, force: true });
console.log(problems.length ? `\nPROBLEMS (${problems.length}), pages kept in .build/:\n  ${problems.join("\n  ")}` : "\nAll checks clean.");
if (problems.length) process.exitCode = 1;
