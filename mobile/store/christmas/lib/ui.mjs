/**
 * The page every screen is drawn on, and the pieces several screens share, at 412 × 915 CSS px: one CSS px is one
 * React Native dp (a Pixel 7's window), so every number below is the number in the stylesheet it names.
 *
 * As in `../lib/screens.mjs` (the first set's tooling), four React Native defaults are kept on purpose: every div is a
 * column flex container, `position: relative`, `box-sizing: border-box` and `flex-shrink: 0`, so a too-tall column
 * overflows instead of squeezing. Fonts are the app's own files under the app's own family names (`Geist_600SemiBold`,
 * `JetBrainsMono_600SemiBold`…), so a style is written with the family the stylesheet names and no weight, as in RN.
 */

import { join } from "node:path";
import { pathToFileURL } from "node:url";

import { C, ICON_GLYPHS, MOBILE } from "./app.mjs";

export const DEVICE_W = 412;
export const DEVICE_H = 915;
/** A gesture-navigation phone's safe area: the status bar over the window, the gesture bar under it. */
export const INSET_TOP = 30;
export const INSET_BOTTOM = 20;

const FONTS = join(MOBILE, "node_modules", "@expo-google-fonts");
const url = (p) => pathToFileURL(p).href;
const face = (family, dir, file) =>
  `@font-face { font-family: "${family}"; src: url("${url(join(FONTS, dir, file))}"); }`;

/** The faces `lib/appReady` loads, under the names `fonts` / `nightFonts` use. */
export const FONT_FACES = [
  face("Geist_400Regular", "geist/400Regular", "Geist_400Regular.ttf"),
  face("Geist_500Medium", "geist/500Medium", "Geist_500Medium.ttf"),
  face("Geist_600SemiBold", "geist/600SemiBold", "Geist_600SemiBold.ttf"),
  face("Geist_700Bold", "geist/700Bold", "Geist_700Bold.ttf"),
  face("JetBrainsMono_500Medium", "jetbrains-mono/500Medium", "JetBrainsMono_500Medium.ttf"),
  face("JetBrainsMono_600SemiBold", "jetbrains-mono/600SemiBold", "JetBrainsMono_600SemiBold.ttf"),
  face("Nunito_900Black", "nunito/900Black", "Nunito_900Black.ttf"),
].join("\n");

const RESET = `
* { margin: 0; padding: 0; box-sizing: border-box; flex-shrink: 0; }
/* Yoga has no automatic minimum size: a flex: 1 column is its share of the height, never its content's. */
div { display: flex; flex-direction: column; position: relative; min-height: 0; min-width: 0; }
span { white-space: pre; }
html, body { width: ${DEVICE_W}px; height: ${DEVICE_H}px; overflow: hidden; }
body { background: ${C.bg}; color: ${C.text}; font-family: Geist_400Regular, sans-serif;
  -webkit-font-smoothing: antialiased; text-rendering: geometricPrecision; }
.t { white-space: pre; }
.row { flex-direction: row; }
.clip1 { white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
/* Screen.tsx: the safe area, the canvas, the 16 dp gutter. */
.safe { width: ${DEVICE_W}px; height: ${DEVICE_H}px; background: ${C.bg}; padding-top: ${INSET_TOP}px; overflow: hidden; }
`;

/** A whole page: fonts, the RN reset, a screen's own CSS and its markup. */
export function page(css, body) {
  return `<!doctype html><html><head><meta charset="utf-8"><style>${FONT_FACES}${RESET}${css}</style></head><body>${body}</body></html>`;
}

// ─── components/Icon ────────────────────────────────────────────────────────

/** components/Icon: the stroked line at 1.75 on the 24 grid, the solid marks, the 20% wash when `filled`. */
export function icon(name, size = 20, color = C.text, { filled = false, strokeWidth = 1.75, style = "" } = {}) {
  const g = ICON_GLYPHS[name];
  if (!g) throw new Error(`no icon "${name}" in design/iconGlyphs.ts`);
  return (
    `<svg width="${size}" height="${size}" viewBox="0 0 24 24" style="flex-shrink:0;${style}">` +
    (filled && g.w ? `<path d="${g.w}" fill="${color}" fill-opacity="0.2"/>` : "") +
    `<path d="${g.s}" fill="none" stroke="${color}" stroke-width="${strokeWidth}" stroke-linecap="round" stroke-linejoin="round"/>` +
    (g.k ? `<path d="${g.k}" fill="${color}"/>` : "") +
    `</svg>`
  );
}

// ─── The OS chrome ──────────────────────────────────────────────────────────

/** Android's status bar over the safe area's top inset (light content on Night). */
export function statusBar() {
  const ink = C.text;
  return `<div style="position:absolute;left:0;right:0;top:0;height:${INSET_TOP}px;flex-direction:row;align-items:center;justify-content:space-between;padding:4px 22px 0 24px;z-index:50">
  <span style="font-family:Geist_500Medium;font-size:13.5px;color:${ink};letter-spacing:0.2px">9:41</span>
  <div class="row" style="align-items:center;gap:6px">
    <svg width="15" height="12" viewBox="0 0 15 12"><path d="M7.5 11.2 0.6 4.3a9.8 9.8 0 0 1 13.8 0z" fill="${ink}"/></svg>
    <svg width="13" height="12" viewBox="0 0 13 12"><path d="M12.5 0.5v11h-11z" fill="${ink}"/></svg>
    <svg width="9" height="14" viewBox="0 0 9 14"><rect x="2.5" y="0" width="4" height="1.6" rx=".6" fill="${ink}"/><rect x=".8" y="1.4" width="7.4" height="12.2" rx="1.6" fill="none" stroke="${ink}" stroke-width="1.3"/><rect x="2.1" y="4.2" width="4.8" height="8.1" rx=".6" fill="${ink}"/></svg>
  </div>
</div>`;
}

/** The gesture-navigation handle under the window. */
export function gestureBar() {
  return `<div style="position:absolute;left:0;right:0;bottom:6px;height:5px;align-items:center;z-index:50"><div style="width:108px;height:4px;border-radius:2px;background:rgba(243,246,251,0.55)"></div></div>`;
}

// ─── components/Avatar (HeaderAvatar: 38, Pro's gold ring) ─────────────────

/** `gradients.premium` on a 3 px ring, `darkShadow.premiumGlow`, the initials in `premium` on `surface`. */
export function headerAvatar(initials = "GO") {
  const size = 38;
  const inner = size - 6;
  return `<div style="width:${size}px;height:${size}px;border-radius:${size / 2}px;padding:3px;align-items:center;justify-content:center;
    background:linear-gradient(135deg,#FBBF24,#F59E0B 33%,#D97706 66%,#B45309);box-shadow:0 2px 8px rgba(251,191,36,0.22)">
    <div style="width:${inner}px;height:${inner}px;border-radius:${inner / 2}px;background:${C.surface};align-items:center;justify-content:center;overflow:hidden">
      <span style="font-family:Geist_700Bold;font-size:${Math.round(size * 0.33)}px;color:${C.premium}">${initials}</span>
    </div>
  </div>`;
}

// ─── components/TabHeader ───────────────────────────────────────────────────

export function tabHeader(title, eyebrow) {
  return `<div class="row" style="align-items:center;min-height:48px;margin-top:8px;margin-bottom:16px;gap:12px">
  <div style="flex:1">
    ${eyebrow ? `<span class="clip1" style="font-family:Geist_500Medium;font-size:12px;line-height:17px;letter-spacing:1px;text-transform:uppercase;color:${C.textFaint}">${eyebrow}</span>` : ""}
    <span style="font-family:Geist_600SemiBold;font-size:24px;line-height:30px;letter-spacing:-0.5px;color:${C.text};margin-top:1px">${title}</span>
  </div>
  <div class="row" style="align-items:center;gap:12px">${headerAvatar()}</div>
</div>`;
}

// ─── navigation/TabNavigator FloatingTabBar ─────────────────────────────────

const CELLS = [
  ["Home", "home"],
  ["Library", "library"],
  ["Record", "mic"],
  ["Practice", "practice"],
  ["Hymns", "hymns"],
];

/** The floating glass pill (64 tall, 32 radius), its record button (52, ink, the halo at rest) and four cells. */
export function tabBar(current) {
  const cells = CELLS.map(([name, glyph]) => {
    const on = name === current;
    if (name === "Record") {
      // RecordHalo at rest under Reduce Motion's middle (0.14 on Night): a still frame of the breath.
      return `<div style="flex:1;height:100%;align-items:center;justify-content:center">
        <div style="width:52px;height:52px;align-items:center;justify-content:center">
          <div style="position:absolute;width:116px;height:116px;left:-32px;top:-32px;opacity:0.17;border-radius:58px;
            background:radial-gradient(circle,${C.primary} 0%,${C.primary} 42%,rgba(27,95,224,0.38) 66%,rgba(27,95,224,0) 100%)"></div>
          <div style="width:52px;height:52px;border-radius:26px;align-items:center;justify-content:center;background:${C.ink};box-shadow:0 6px 14px rgba(27,95,224,0.5)">
            ${icon("mic", 26, C.onAccent)}
          </div>
        </div>
      </div>`;
    }
    return `<div style="flex:1;height:100%;align-items:center;justify-content:center">
      ${icon(glyph, 24, on ? C.link : C.textFaint, { filled: on })}
      <span style="margin-top:3px;font-family:${on ? "Geist_600SemiBold" : "Geist_500Medium"};font-size:12px;color:${on ? C.text : C.textFaint}">${name}</span>
    </div>`;
  }).join("");
  return `<div style="position:absolute;left:0;right:0;bottom:0;padding:0 16px ${Math.max(INSET_BOTTOM, 8) + 4}px;z-index:20">
  <div class="row" style="align-items:center;height:64px;border-radius:32px;padding:0 8px;background:${C.glass};border:1px solid ${C.border};
    box-shadow:0 10px 24px rgba(0,0,0,0.35)">${cells}</div>
</div>`;
}

// ─── components/Button ──────────────────────────────────────────────────────

/** Button: primary · secondary · text, md 48 / sm 40; the icon 18 (16 at sm) before the label. */
export function button(label, { variant = "primary", size = "md", glyph = null, iconRight = false, style = "" } = {}) {
  const h = size === "sm" ? 40 : 48;
  const pad = variant === "text" ? 12 : size === "sm" ? 16 : 22;
  const color = variant === "primary" ? C.onAccent : variant === "text" ? C.link : C.text;
  const fill =
    variant === "primary"
      ? `background:${C.primary};box-shadow:0 6px 9px rgba(27,95,224,0.3);`
      : variant === "secondary"
        ? `background:${C.surfaceAlt};border:1px solid ${C.controlEdge};`
        : "";
  const g = glyph ? icon(glyph, size === "sm" ? 16 : 18, color) : "";
  return `<div class="row" style="min-height:${h}px;padding:6px ${pad}px;border-radius:999px;align-items:center;justify-content:center;${fill}${style}">
    <div class="row" style="align-items:center;gap:8px">${iconRight ? "" : g}<span style="font-family:Geist_600SemiBold;font-size:${size === "sm" ? 15 : 16}px;color:${color}">${label}</span>${iconRight ? g : ""}</div>
  </div>`;
}
