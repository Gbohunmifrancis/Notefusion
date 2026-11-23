/**
 * The 1080 × 1920 frame the Christmas screenshots stand in, matched to the approved panorama set
 * (`../out/screenshots/01…08`, board q-store): the night-navy field with its horizon glow, faint music staves sweeping in
 * from the sides with notes on them, a few stars; the headline in the top quarter at x 86 — Geist Bold, white
 * (`night.text` #F3F6FB) with one phrase in ice blue (`night.ice` #9CC2FF), the subline under it in #AEB8CB — and the
 * phone, its screen drawn at 1.35 × its dp, tipped a degree, with a second phone turned in 3D at the right edge.
 *
 * The set's headline face is Geist (the app's own), measured off the approved PNGs: 145 → 213 for the first line's
 * capitals, about 95 px a line, the subline 37 px on 48. Every note on the staves carries a syllable the solfa engine
 * gave Silent Night's opening, never one typed here.
 */

import { pathToFileURL } from "node:url";

import { FONT_FACES } from "./ui.mjs";

export const W = 1080;
export const H = 1920;
/** The phone's screen: 412 × 915 dp at 1.35, as the approved set draws it. */
export const SCREEN_SCALE = 1.35;
const SW = Math.round(412 * SCREEN_SCALE);
const SH = Math.round(915 * SCREEN_SCALE);
const BEZEL = 12;

const STAFF_INK = "rgba(132, 160, 222, 0.30)";
const NOTE_INK = "rgba(118, 152, 228, 0.62)";

/** A deterministic sprinkle (mulberry32), so a re-render is the same picture. */
function rng(seed) {
  let a = seed >>> 0;
  return () => {
    a = (a + 0x6d2b79f5) >>> 0;
    let t = a;
    t = Math.imul(t ^ (t >>> 15), t | 1);
    t ^= t + Math.imul(t ^ (t >>> 7), t | 61);
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };
}

/** Five lines along a cubic, `gap` apart, as the set's staves sweep in from an edge. */
function stave([x0, y0], [c1x, c1y], [c2x, c2y], [x1, y1], gap = 15, ink = STAFF_INK) {
  return [0, 1, 2, 3, 4]
    .map((i) => {
      const d = i * gap;
      return `<path d="M${x0} ${y0 + d}C${c1x} ${c1y + d} ${c2x} ${c2y + d} ${x1} ${y1 + d}" fill="none" stroke="${ink}" stroke-width="1.6"/>`;
    })
    .join("");
}

/** A note head on a stave with its stem, and the syllable the engine gave it under it. */
function note(x, y, syl, { open = false, up = true, tilt = -24, size = 1 } = {}) {
  const rx = 17 * size;
  const ry = 11.5 * size;
  const head = open
    ? `<ellipse cx="${x}" cy="${y}" rx="${rx}" ry="${ry}" transform="rotate(${tilt} ${x} ${y})" fill="none" stroke="${NOTE_INK}" stroke-width="3"/>`
    : `<ellipse cx="${x}" cy="${y}" rx="${rx}" ry="${ry}" transform="rotate(${tilt} ${x} ${y})" fill="${NOTE_INK}"/>`;
  const sx = up ? x + rx * 0.9 : x - rx * 0.9;
  const stem = `<path d="M${sx} ${y - 2} L${sx + (up ? 36 : -6) * size} ${y + (up ? -70 : 70) * size}" stroke="${NOTE_INK}" stroke-width="2.4" stroke-linecap="round"/>`;
  const label = syl
    ? `<text x="${x}" y="${y + 54 * size}" text-anchor="middle" font-family="JetBrainsMono_600SemiBold" font-size="${30 * size}" fill="rgba(140,170,232,0.70)">${syl}</text>`
    : "";
  return head + stem + label;
}

/** The field: gradient, horizon glow, stars, staves, notes. `syl` is four syllables from the engine. */
export function background(syl, seed = 7) {
  const r = rng(seed);
  const stars = Array.from({ length: 34 }, () => {
    const x = Math.round(r() * W);
    const y = Math.round(r() * 1900);
    const s = 1.2 + r() * 1.8;
    return `<circle cx="${x}" cy="${y}" r="${s}" fill="rgba(200,212,255,${(0.18 + r() * 0.3).toFixed(2)})"/>`;
  }).join("");
  return `<div style="position:absolute;inset:0;background:
      radial-gradient(ellipse 760px 380px at 50% 760px, rgba(48,84,190,0.34), rgba(48,84,190,0) 72%),
      linear-gradient(180deg,#070B19 0%,#08102A 26%,#0A1331 36%,#0B1534 40%,#0A0F22 56%,#080B15 76%,#06080F 100%)"></div>
  <svg width="${W}" height="${H}" viewBox="0 0 ${W} ${H}" style="position:absolute;inset:0">
    ${stars}
    ${stave([-40, 640], [120, 640], [210, 760], [360, 900])}
    ${stave([1120, 640], [980, 640], [900, 700], [820, 820])}
    ${stave([-40, 1850], [300, 1790], [760, 1800], [1120, 1880], 15, "rgba(132,160,222,0.16)")}
    ${note(118, 768, syl[0], { size: 1 })}
    ${note(268, 880, syl[1], { size: 0.95 })}
    ${note(925, 768, syl[2], { up: false, size: 1 })}
    ${note(150, 1870, "", { size: 0.8 })}
  </svg>`;
}

/** The phone body around a screen image (`src` a 412 × 915 dp capture at any scale). */
function phone(src, { dim = false } = {}) {
  const radius = 64;
  return `<div style="position:relative;width:${SW + BEZEL * 2}px;height:${SH + BEZEL * 2}px;padding:${BEZEL}px;border-radius:${radius}px;
      background:linear-gradient(160deg,#1A1E27 0%,#0B0D12 30%,#090B10 70%,#171B23 100%);
      box-shadow:0 0 0 2px #262B36, 0 40px 90px rgba(0,0,0,0.55), inset 0 0 0 1px rgba(255,255,255,0.05)">
    <div style="position:relative;width:${SW}px;height:${SH}px;border-radius:${radius - BEZEL}px;overflow:hidden;background:#07090E">
      <img src="${src}" style="display:block;width:${SW}px;height:${SH}px${dim ? ";filter:brightness(0.78)" : ""}">
      <div style="position:absolute;left:${SW / 2 - 9}px;top:13px;width:18px;height:18px;border-radius:9px;background:#05060A;box-shadow:inset 0 0 0 3px #12151C"></div>
    </div>
  </div>`;
}

const esc = (s) => String(s).replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;");

/**
 * A screenshot. `lines` are the headline's two lines, each an array of [text, accent?] runs; `sub` the subline;
 * `lockup` the capped brand lockup above the headline (the first screenshot's place, as 01 has it).
 */
export function screenshotPage({ lines, sub, screen, side = null, syl, lockup = null, seed = 7 }) {
  const headTop = lockup ? 214 : 134;
  const phoneTop = lockup ? 640 : 605;
  const head = lines
    .map(
      (runs) =>
        `<div class="hl">${runs.map(([t, accent]) => `<span${accent ? ' class="ice"' : ""}>${esc(t)}</span>`).join("")}</div>`,
    )
    .join("");
  const lock = lockup
    ? `<div style="position:absolute;left:84px;top:112px;display:flex;align-items:center;gap:20px">
        <div style="position:relative;width:${lockup.markW}px;height:${lockup.markH}px">
          <img src="${lockup.mark}" style="position:absolute;inset:0;width:100%;height:100%">
          <div style="position:absolute;left:${lockup.cap.left}px;top:${lockup.cap.top}px;width:${lockup.cap.width}px;height:${lockup.cap.height}px">${lockup.cap.svg}</div>
        </div>
        <span style="font-family:Nunito_900Black;font-size:52px;line-height:60px;color:#F3F6FB;letter-spacing:-0.5px">Notefusion</span>
      </div>`
    : "";
  return `<!doctype html><html><head><meta charset="utf-8"><style>
${FONT_FACES}
* { margin: 0; padding: 0; box-sizing: border-box; }
html, body { width: ${W}px; height: ${H}px; overflow: hidden; background: #070B19; }
body { -webkit-font-smoothing: antialiased; text-rendering: geometricPrecision; }
.head { position: absolute; left: 86px; right: 60px; top: ${headTop}px; }
.hl { font-family: Geist_700Bold; font-size: 96px; line-height: 95px; letter-spacing: -3.4px; color: #F3F6FB; white-space: nowrap; }
.ice { color: #9CC2FF; }
.sub { margin-top: ${lockup ? 22 : 24}px; font-family: Geist_400Regular; font-size: 37px; line-height: 48px; letter-spacing: -0.2px; color: #AEB8CB; }
</style></head><body>
${background(syl, seed)}
${lock}
<div class="head" id="head">${head}<div class="sub" id="sub">${esc(sub)}</div></div>
${
  side
    ? `<div style="position:absolute;left:850px;top:${phoneTop + 175}px;transform-origin:0 0;transform:perspective(2200px) rotateY(-30deg) rotateZ(-1.5deg) scale(0.9)">${phone(side, { dim: true })}</div>`
    : ""
}
<div id="phone" style="position:absolute;left:${(W - SW) / 2 - BEZEL + 8}px;top:${phoneTop}px;transform-origin:50% 0;transform:perspective(3000px) rotateX(3deg) rotateY(-4deg) rotateZ(1deg)">${phone(screen)}</div>
</body></html>`;
}

export const fileUrl = (p) => pathToFileURL(p).href;
