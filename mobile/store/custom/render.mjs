/**
 * The custom store listings' own graphics (docs/STORE_LISTING_CUSTOM.md): for each listing a feature graphic and the
 * screenshots that lead its set, in that listing's words, before the main listing's screenshots.
 *
 *   node mobile/store/custom/render.mjs
 *
 * Into `out/<listing>/`:
 *
 *   feature-graphic.png   1024 × 500, 24-bit: night navy, the app icon, the listing's headline and its hymn's opening
 *                         as the engine labels it; the middle 40% left to Play's play button.
 *   lead-1.png, lead-2.png (lead-3.png for a translation)
 *                         1080 × 1920, 24-bit: the frame the approved panorama set and the Christmas set stand in.
 *
 * Every screen is the Christmas set's rebuild of `mobile/src` (../christmas/lib: the Result's solfa, staff and Parts
 * views and the Hymns tab, here with no season on), every syllable comes from the app's own solfa engine over the
 * website's hymn pack, the parts are the engine's own harmoniser's (`parts.json`, written by `make_parts.py`), and the
 * stave is engraved by the app's own engraver asset. The app is in English, so a translated listing's screens are too;
 * only its headlines are translated. The build fails rather than write a picture that breaks a rule it checks.
 */

import { createRequire } from "node:module";
import { execSync } from "node:child_process";
import { mkdirSync, readFileSync, rmSync, statSync, writeFileSync } from "node:fs";
import { join } from "node:path";
import { pathToFileURL } from "node:url";

import { PACK, opening, resultFromHymn } from "../christmas/lib/app.mjs";
import { engrave } from "../christmas/lib/engrave.mjs";
import { hymnsScreen } from "../christmas/lib/hymns.mjs";
import { resultScreen } from "../christmas/lib/result.mjs";
import { DEVICE_H, DEVICE_W, FONT_FACES } from "../christmas/lib/ui.mjs";
import { H, W, fileUrl, screenshotPage } from "../christmas/lib/frame.mjs";
import { inspect } from "../lib/checks.mjs";

const HERE = import.meta.dirname;
const BUILD = join(HERE, ".build");
const OUT = join(HERE, "out");
/** The main listing's icon: the custom listings keep it. */
const ICON = join(HERE, "..", "out", "icon-512.png");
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

// ─── The hymns, from the pack and the harmoniser ─────────────────────────────

const partsFile = JSON.parse(readFileSync(join(HERE, "parts.json"), "utf8"));
if (partsFile.packVersion !== PACK.version) {
  throw new Error(`parts.json is for pack ${partsFile.packVersion}, the pack is ${PACK.version}: rerun make_parts.py`);
}

/** The harmoniser's parts as the Result holds them (`{ soprano: { notes, solfaLines: [] }, … }`). */
function partsOf(slug) {
  const rows = partsFile.hymns[slug];
  if (!rows) throw new Error(`parts.json has no ${slug}: add it to make_parts.py`);
  const toEvents = (r) => r.map(([pitchMidi, startBeat, durBeats]) => ({ pitchMidi, startBeat, durBeats, degree: 0, solfa: "", octaveMark: "", conf: 1 }));
  return Object.fromEntries(Object.entries(rows).map(([v, r]) => [v, { notes: toEvents(r), solfaLines: [] }]));
}

const hymn = (slug) => {
  const h = PACK.hymns.find((x) => x.slug === slug);
  if (!h) throw new Error(`the pack has no ${slug}`);
  return h;
};

/** Each hymn a listing shows: its sheet as the Result opens it, the stave engraved, its first four syllables. */
const HYMNS = {};
for (const slug of ["amazing-grace", "thine-be-the-glory"]) {
  const h = hymn(slug);
  const sheet = resultFromHymn(h);
  const staff = await engrave(browser, { notes: sheet.notes, keyText: sheet.key, timeSignature: sheet.timeSignature, width: DEVICE_W - 32 - 2 });
  // A note held over a bar line is drawn as two tied heads, so the engraver may draw more heads than notes, never fewer.
  if (staff.heads < sheet.notes.length) problems.push(`${slug} staff: the engraver drew ${staff.heads} heads for ${sheet.notes.length} notes`);
  HYMNS[slug] = { h, sheet, staff, parts: partsOf(slug), syl: sheet.notes.slice(0, 4).map((n) => n.solfa + n.octaveMark), opening: opening(h) };
}

// ─── The screens, at 3× (1236 × 2745), to be framed ──────────────────────────

/**
 * How far under the safe area the Parts panel sits. A short tune's panel ends higher, and the frame must not show the
 * solfa sheet below it (only its first bar row is drawn), so its panel sits lower, the score's foot above it.
 */
const PARTS_PAD = { "amazing-grace": 110 };

const SCREENS = {
  hymns: hymnsScreen({ withSeason: false }),
};
for (const [slug, x] of Object.entries(HYMNS)) {
  SCREENS[`${slug}-solfa`] = resultScreen({ sheet: x.sheet, title: x.h.title });
  SCREENS[`${slug}-staff`] = resultScreen({ sheet: x.sheet, title: x.h.title, view: "staff", staffSvg: x.staff.svg, scrollTo: "#actions" });
  SCREENS[`${slug}-parts`] = resultScreen({ sheet: x.sheet, title: x.h.title, parts: x.parts, panel: "parts", scrollTo: "#partsPanel", scrollPad: PARTS_PAD[slug] ?? 12 });
}

const shots = {};
for (const [name, html] of Object.entries(SCREENS)) {
  const page = await open(html, `screen-${name}`, { width: DEVICE_W, height: DEVICE_H, scale: 3 });
  await inspect(page);
  const facts = await page.evaluate(() => {
    const box = (sel) => document.querySelector(sel)?.getBoundingClientRect() ?? null;
    const over = (sel) =>
      [...document.querySelectorAll(sel)].filter((el) => el.scrollWidth > el.clientWidth + 1).map((el) => el.textContent);
    return {
      cut: over(".rowTitle, .voiceName"),
      sheet: box("#solfaSheet"),
      dock: box("#dock"),
      panel: box("#partsPanel"),
      readingRow: box("#readingRow"),
      voices: [...document.querySelectorAll(".voiceName")].map((el) => [el.textContent, el.getBoundingClientRect().top]),
    };
  });
  if (facts.cut.length) problems.push(`${name}: text cut: ${facts.cut.join(" / ")}`);
  if (name.endsWith("-parts")) {
    if (facts.sheet && DEVICE_H - facts.sheet.top > 12) problems.push(`${name}: ${Math.round(DEVICE_H - facts.sheet.top)} dp of the solfa sheet show`);
    const hidden = facts.voices.filter(([, top]) => top > facts.dock.top - 20).map(([v]) => v);
    if (hidden.length) problems.push(`${name}: ${hidden.join(", ")} under the dock`);
    if (facts.panel.top < 30) problems.push(`${name}: the panel's head is under the status bar`);
  }
  if (name.endsWith("-staff") && facts.readingRow.top < 30) problems.push(`${name}: Solfa | Staff is under the status bar`);
  const png = join(BUILD, `screen-${name}.png`);
  await page.screenshot({ path: png });
  shots[name] = png;
  await page.close();
}

// ─── The listings ────────────────────────────────────────────────────────────

/** A headline: two lines, the second in ice blue. */
const two = (a, b) => [[[a]], [[b, true]]];
const AG = "amazing-grace";
const TG = "thine-be-the-glory";

/**
 * Each listing's words. Its feature graphic carries `feature` (two lines) and its hymn's opening; its lead screenshots
 * come before the main listing's set. Claims are the listing's own (STORE_LISTING_CUSTOM.md): what any account can see
 * on a hymn, nothing that is Pro alone.
 */
const LISTINGS = [
  {
    dir: "a-song-to-solfa",
    feature: ["Any song in", "Tonic Solfa"],
    hymn: AG,
    leads: [
      { lines: two("Your song in", "solfa and staff"), sub: "Hum it, sing it, upload it or paste its link.", screen: `${AG}-staff`, side: `${AG}-parts` },
      { lines: two("Every part in", "Tonic Solfa"), sub: "Alto, tenor and bass, each named from its doh.", screen: `${AG}-parts`, side: `${AG}-solfa` },
    ],
  },
  {
    dir: "b-hum-to-sheet-music",
    feature: ["Hum it.", "Get sheet music."],
    hymn: AG,
    leads: [
      { lines: two("Hum a tune.", "Get sheet music."), sub: "Sing or hum it, and it comes back in bars.", screen: `${AG}-staff`, side: `${AG}-solfa` },
      { lines: two("With its doh,", "tempo and time"), sub: "Every note named from its doh, ready to sing.", screen: `${AG}-solfa`, side: "hymns" },
    ],
  },
  {
    dir: "c-choir-parts",
    feature: ["Alto, tenor, bass", "for your choir"],
    hymn: AG,
    leads: [
      { lines: two("Alto, tenor, bass", "for your choir"), sub: "Amazing Grace in four parts, each one in solfa.", screen: `${AG}-parts`, side: `${AG}-staff` },
      { lines: two("Hymns ready", "for rehearsal"), sub: "Solfa and staff for every hymn, even offline.", screen: "hymns", side: `${AG}-parts` },
    ],
  },
  {
    dir: "d-worship-songs",
    feature: ["Worship songs in", "Tonic Solfa"],
    hymn: AG,
    leads: [
      { lines: two("Hymns and songs", "in Tonic Solfa"), sub: "Find a hymn, or hum the song your church sings.", screen: "hymns", side: `${AG}-staff` },
      { lines: two("The solfa under", "every note"), sub: "Amazing Grace in staff, its solfa beneath.", screen: `${AG}-staff`, side: `${AG}-parts` },
    ],
  },
  {
    dir: "easter-2027",
    feature: ["Easter hymns in", "Tonic Solfa"],
    hymn: TG,
    leads: [
      { lines: two("Easter hymns in", "Tonic Solfa"), sub: "Thine Be the Glory, Jesus Christ Is Risen Today…", screen: `${TG}-staff`, side: `${TG}-solfa` },
      { lines: two("Four parts for", "Easter Sunday"), sub: "Thine Be the Glory for soprano, alto, tenor and bass.", screen: `${TG}-parts`, side: `${TG}-staff` },
    ],
  },
  {
    dir: "fr-FR",
    lang: "fr",
    feature: ["Votre chanson", "en sol-fa"],
    hymn: AG,
    leads: [
      { lines: two("Fredonnez un air,", "lisez-le en sol-fa"), sub: "La partition, le sol-fa sous chaque note.", screen: `${AG}-staff`, side: `${AG}-parts` },
      { lines: two("Alto, ténor, basse", "pour votre chœur"), sub: "Amazing Grace à quatre voix, chacune en sol-fa.", screen: `${AG}-parts`, side: "hymns" },
      { lines: two("Des cantiques", "prêts à chanter"), sub: "Sol-fa et partition, même hors ligne.", screen: "hymns", side: `${AG}-staff` },
    ],
  },
  {
    dir: "pt-BR",
    lang: "pt",
    feature: ["Sua música", "em solfa"],
    hymn: AG,
    leads: [
      { lines: two("Cantarole e", "leia em solfa"), sub: "A partitura, com o solfa sob cada nota.", screen: `${AG}-staff`, side: `${AG}-parts` },
      { lines: two("Quatro vozes", "para o seu coral"), sub: "Amazing Grace em quatro vozes, cada uma em solfa.", screen: `${AG}-parts`, side: "hymns" },
      { lines: two("Hinos prontos", "para cantar"), sub: "Solfa e partitura, mesmo offline.", screen: "hymns", side: `${AG}-staff` },
    ],
  },
];

// ─── The framed screenshots ──────────────────────────────────────────────────

let seed = 41;
for (const L of LISTINGS) {
  mkdirSync(join(OUT, L.dir), { recursive: true });
  const syl = HYMNS[L.hymn].syl;
  for (const [i, f] of L.leads.entries()) {
    const file = `lead-${i + 1}.png`;
    let html = screenshotPage({ lines: f.lines, sub: f.sub, screen: fileUrl(shots[f.screen]), side: f.side ? fileUrl(shots[f.side]) : null, syl, seed: seed++ });
    if (L.lang) html = html.replace("<html>", `<html lang="${L.lang}">`);
    const page = await open(html, `${L.dir}-${file.replace(".png", "")}`, { width: W, height: H });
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
    const where = `${L.dir}/${file}`;
    if (m.bottom > H / 4) problems.push(`${where}: text runs to ${Math.round(m.bottom)} px, past the top quarter (${H / 4})`);
    if (m.lineRight > W - 40) problems.push(`${where}: a headline line runs to ${Math.round(m.lineRight)} px`);
    if (m.subLines > 2) problems.push(`${where}: the subline takes ${m.subLines} lines`);
    if (m.phoneTop < m.bottom + 40) problems.push(`${where}: the phone crowds the text`);
    await page.screenshot({ path: join(OUT, L.dir, file) });
    await page.close();
  }
}

// ─── The feature graphics ────────────────────────────────────────────────────

const FG_W = 1024;
const FG_H = 500;
/** Play may lay a play button over the middle: nothing that matters between these. */
const MIDDLE = [FG_W * 0.3, FG_W * 0.7];
const EDGE = 48;

/** Stars over the field, seeded so the picture repeats. */
function stars(count, s) {
  let a = s >>> 0;
  const r = () => {
    a = (a + 0x6d2b79f5) >>> 0;
    let t = Math.imul(a ^ (a >>> 15), a | 1);
    t ^= t + Math.imul(t ^ (t >>> 7), t | 61);
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };
  return Array.from({ length: count }, () =>
    `<circle cx="${(r() * FG_W).toFixed(1)}" cy="${(r() * FG_H).toFixed(1)}" r="${(0.8 + r() * 1.4).toFixed(2)}" fill="rgba(200,212,255,${(0.14 + r() * 0.3).toFixed(2)})"/>`,
  ).join("");
}

/** The hymn's first four notes as heads on the stave that crosses the middle, each at its pitch's place. */
function staveNotes(notes) {
  const curve = (t) => {
    const u = 1 - t;
    const P = [[-20, 330], [260, 270], [700, 420], [1044, 330]];
    return [
      u * u * u * P[0][0] + 3 * u * u * t * P[1][0] + 3 * u * t * t * P[2][0] + t * t * t * P[3][0],
      u * u * u * P[0][1] + 3 * u * u * t * P[1][1] + 3 * u * t * t * P[2][1] + t * t * t * P[3][1],
    ];
  };
  const at = (x) => {
    let t = 0;
    for (let k = 0; k < 40; k++) t += (x - curve(t)[0]) / 1100;
    return curve(t)[1];
  };
  const LETTER = [0, 1, 1, 2, 2, 3, 4, 4, 5, 5, 6, 6];
  const step = (midi) => (Math.floor(midi / 12) - 1) * 7 + LETTER[midi % 12] - (4 * 7 + 2);
  return notes
    .slice(0, 4)
    .map((n, k) => {
      const x = 400 + k * 76;
      const y = at(x) + 44 - step(n.pitchMidi) * 5.5;
      return `<ellipse cx="${x}" cy="${y.toFixed(1)}" rx="10" ry="7" transform="rotate(-24 ${x} ${y.toFixed(1)})" fill="rgba(118,152,228,0.34)"/>` +
        `<path d="M${x + 9} ${(y - 2).toFixed(1)}l0 -40" stroke="rgba(118,152,228,0.34)" stroke-width="2" stroke-linecap="round"/>`;
    })
    .join("");
}

const esc = (s) => String(s).replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;");

for (const [i, L] of LISTINGS.entries()) {
  const x = HYMNS[L.hymn];
  const html = `<!doctype html><html${L.lang ? ` lang="${L.lang}"` : ""}><head><meta charset="utf-8"><style>
${FONT_FACES}
* { margin: 0; padding: 0; box-sizing: border-box; }
html, body { width: ${FG_W}px; height: ${FG_H}px; overflow: hidden; background: #070B19; }
body { -webkit-font-smoothing: antialiased; text-rendering: geometricPrecision; }
.key { position: absolute; }
.w { font-family: Geist_700Bold; font-size: 44px; line-height: 48px; letter-spacing: -1.4px; color: #F3F6FB; white-space: nowrap; }
.w, #chip { display: inline-block; }
</style></head><body>
<div style="position:absolute;inset:0;background:
  radial-gradient(ellipse 440px 330px at 182px 250px, rgba(48,84,190,0.55), rgba(48,84,190,0) 70%),
  radial-gradient(ellipse 520px 300px at 850px 250px, rgba(48,84,190,0.26), rgba(48,84,190,0) 72%),
  radial-gradient(ellipse 600px 240px at 512px 520px, rgba(48,84,190,0.30), rgba(48,84,190,0) 70%),
  linear-gradient(180deg,#070B19 0%,#08102A 55%,#0A1331 100%)"></div>
<svg width="${FG_W}" height="${FG_H}" style="position:absolute;inset:0">
  ${[0, 1, 2, 3, 4]
    .map((k) => `<path d="M-20 ${330 + k * 11}C260 ${270 + k * 11} 700 ${420 + k * 11} 1044 ${330 + k * 11}" fill="none" stroke="rgba(132,160,222,0.20)" stroke-width="1.3"/>`)
    .join("")}
  ${stars(30, 7 + i)}
  ${staveNotes(x.sheet.notes)}
</svg>
<img class="key" id="tile" src="${fileUrl(ICON)}" style="left:72px;top:134px;width:220px;height:220px;border-radius:50px;box-shadow:0 24px 60px rgba(0,0,0,0.45), 0 0 0 1px rgba(255,255,255,0.06)">
<div class="key" id="words" style="left:732px;top:130px;width:${FG_W - 732 - EDGE}px">
  <div><span class="w">${esc(L.feature[0])}</span></div>
  <div><span class="w" style="color:#9CC2FF">${esc(L.feature[1])}</span></div>
  <div style="margin-top:30px;font-family:Geist_500Medium;font-size:14px;line-height:18px;letter-spacing:1.6px;text-transform:uppercase;color:#AEB8CB">${esc(x.h.title)}</div>
  <div id="chip" style="margin-top:10px;padding:9px 14px;border-radius:14px;border:1px solid rgba(118,152,228,0.38);background:rgba(48,84,190,0.22);
    font-family:JetBrainsMono_600SemiBold;font-size:20px;letter-spacing:1.4px;color:#F3F6FB;white-space:nowrap">${esc(x.opening)}</div>
</div>
<script>
  // Run once the fonts are in (render.mjs calls it): both headline lines at one size, the largest (44 px at most) that fits the room beside the middle; the chip the same.
  window.fit = () => {
  const room = ${FG_W - 732 - EDGE};
  const lines = [...document.querySelectorAll(".w")];
  const widest = Math.max(...lines.map((el) => el.getBoundingClientRect().width));
  const size = Math.min(44, Math.floor((44 * room) / widest));
  for (const el of lines) { el.style.fontSize = size + "px"; el.style.lineHeight = Math.round(size * 1.1) + "px"; el.style.letterSpacing = (-1.4 * size / 44).toFixed(2) + "px"; }
  const chip = document.getElementById("chip");
  const cw = chip.getBoundingClientRect().width;
  if (cw > room) chip.style.fontSize = Math.floor((20 * (room - 30)) / (cw - 30)) + "px";
  };
</script>
</body></html>`;
  const page = await open(html, `${L.dir}-feature`, { width: FG_W, height: FG_H });
  await page.evaluate(() => window.fit());
  const boxes = await page.evaluate(() =>
    [...document.querySelectorAll(".key, .key *")].map((el) => {
      const r = el.getBoundingClientRect();
      const range = document.createRange();
      range.selectNodeContents(el);
      const t = range.getBoundingClientRect();
      return { what: el.id || el.textContent.trim().slice(0, 20), l: r.left, r: Math.max(r.right, t.right), t: r.top, b: r.bottom, rr: r.right, tr: t.right };
    }),
  );
  for (const b of boxes) {
    if (b.r > MIDDLE[0] && b.l < MIDDLE[1]) problems.push(`${L.dir} feature: "${b.what}" reaches into the middle 40% (${Math.round(b.l)}–${Math.round(b.r)})`);
    if (b.l < EDGE || b.r > FG_W - EDGE || b.t < EDGE || b.b > FG_H - EDGE) problems.push(`${L.dir} feature: "${b.what}" is within ${EDGE} px of an edge (${Math.round(b.l)},${Math.round(b.t)}–${Math.round(b.r)},${Math.round(b.b)})`);
  }
  await page.screenshot({ path: join(OUT, L.dir, "feature-graphic.png") });
  await page.close();
}

await browser.close();

// ─── What Play checks ────────────────────────────────────────────────────────

for (const L of LISTINGS) {
  const specs = [["feature-graphic.png", 1024, 500], ...L.leads.map((_, i) => [`lead-${i + 1}.png`, 1080, 1920])];
  for (const [file, w, h] of specs) {
    const path = join(OUT, L.dir, file);
    const info = pngInfo(path);
    const ok = info.width === w && info.height === h && info.depth === 8 && info.colorType === 2 && info.bytes < 8 * 1024 * 1024;
    console.log(`  ${L.dir}/${file}: ${info.width}×${info.height}, ${info.colorType === 2 ? "24-bit RGB" : `colour type ${info.colorType}`}, ${Math.round(statSync(path).size / 1024)} KB`);
    if (!ok) problems.push(`${L.dir}/${file}: not ${w}×${h} 24-bit RGB under 8 MB`);
  }
}

if (problems.length === 0) rmSync(BUILD, { recursive: true, force: true });
console.log(problems.length ? `\nPROBLEMS (${problems.length}), pages kept in .build/:\n  ${problems.join("\n  ")}` : "\nAll checks clean.");
if (problems.length) process.exitCode = 1;
