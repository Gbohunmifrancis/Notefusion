/**
 * The stave, engraved by the app's own engraver: `mobile/assets/engraver/index.html` (OSMD inlined above
 * `scripts/engraver/page.js`), the page `ScoreView` loads in its WebView. The MusicXML is `lib/musicxml.ts`
 * `buildMusicXml` over the labelled notes, with ScoreView's options; the drawn <svg> is lifted out and inlined in the
 * Result's score card. As in `../lib/score.mjs`, a stub `ReactNativeWebView` collects the page's messages, so a failed
 * render is an error here, never an empty card.
 */

import { join } from "node:path";
import { pathToFileURL } from "node:url";

import { C, MOBILE, confidence, musicxml } from "./app.mjs";

const ENGRAVER = join(MOBILE, "assets", "engraver", "index.html");

/** `notes` labelled (`deriveSolfa`), as ScoreView is handed `view.notes`; `width` the WebView's width in dp. */
export async function engrave(browser, { notes, keyText, timeSignature, width }) {
  const xml = musicxml.buildMusicXml(notes, musicxml.resolveKeySignature(keyText), timeSignature, {
    lyrics: true,
    colorFor: (conf) => (confidence.isDoubtfulNote(conf) ? C.warning : null),
  });
  if (!xml) throw new Error("buildMusicXml returned nothing to engrave");
  // ScoreView's `options`, Night palette, no doubtful notes on a hymnbook sheet.
  const options = {
    ink: C.text,
    pageBackground: C.surface,
    cursorColor: C.accent,
    lyrics: true,
    showCursor: false,
    measureNumberInterval: 1,
    doubtBeats: confidence.doubtfulBeats(notes),
    ringColor: C.warning,
  };

  const page = await browser.newPage({ viewport: { width, height: 1600 } });
  try {
    await page.addInitScript(() => {
      window.__nf = [];
      window.ReactNativeWebView = {
        postMessage: (text) => {
          try {
            window.__nf.push(JSON.parse(text));
          } catch {
            /* not one of ours */
          }
        },
      };
    });
    await page.goto(pathToFileURL(ENGRAVER).href, { waitUntil: "load" });
    await page.waitForFunction(() => window.__nf.some((m) => m.type === "ready"));
    await page.evaluate((payload) => window.NF.render(payload), { xml, options });
    const message = await page
      .waitForFunction(() => window.__nf.find((m) => m.type === "rendered" || m.type === "error") ?? false)
      .then((h) => h.jsonValue());
    if (message.type === "error") throw new Error(`engraver ${message.where}: ${message.message}`);
    const svg = await page.evaluate(() => document.querySelector("#score svg")?.outerHTML ?? null);
    if (!svg) throw new Error("the engraver said rendered but drew no <svg>");
    return { svg, height: message.height, heads: message.heads };
  } finally {
    await page.close();
  }
}
