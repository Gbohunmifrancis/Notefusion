// Records a take frame by frame. A live browser screenshot at phone size takes ~80 ms, too slow to film motion in
// real time at full sharpness, so the director moves the page itself, one frame (1/30 s) at a time, and keeps each
// frame's picture: a scroll is drawn at its exact position every frame, a tap's ring grows frame by frame, and a
// still screen is one picture held. Only `live()` films in real time (a recording's ticking clock), at what the
// browser manages, each picture held until the next. Captions and the finger ring are drawn inside the page, in its
// own fonts, so they come out as sharp as the screen.
import fs from "node:fs";
import path from "node:path";

export const FPS = 30;

/** A 9:16 phone screen: 405×720 CSS pixels at 8/3 = 1080×1920, the size TikTok and Reels show whole. */
export const VIDEO_VIEWPORT = { width: 405, height: 720, deviceScaleFactor: 8 / 3 };

const OVERLAY = `
(() => {
  if (document.getElementById("nf-vid")) return;
  const root = document.createElement("div");
  root.id = "nf-vid";
  root.innerHTML = '<div id="nf-vid-cap"></div><div id="nf-vid-ring"></div>';
  const css = document.createElement("style");
  css.textContent = \`
    @font-face { font-family: "NF Geist"; src: url("/assets/fonts/geist-v5-latin.woff2") format("woff2"); font-weight: 100 900; }
    .nf-support-btn { display: none !important; }
    #nf-vid { position: fixed; inset: 0; z-index: 2147483647; pointer-events: none; }
    #nf-vid-cap { position: absolute; left: 22px; right: 22px; top: 92px; display: flex; justify-content: center; }
    #nf-vid-cap span { display: inline; padding: 5px 10px; border-radius: 9px; background: #fff; color: #0b0d12;
      font: 750 22px/1.32 "NF Geist", system-ui, -apple-system, "Segoe UI", Roboto, sans-serif; letter-spacing: -0.01em; text-align: center;
      -webkit-box-decoration-break: clone; box-decoration-break: clone; box-shadow: 0 6px 18px rgba(0,0,0,.25); }
    #nf-vid-cap.hook span { font-size: 27px; }
    #nf-vid.look-blue #nf-vid-cap span { background: #2563EB; color: #fff; }
    #nf-vid.look-ink #nf-vid-cap span { background: rgba(11,13,18,.9); color: #fff; box-shadow: 0 0 0 1.5px rgba(255,255,255,.22), 0 6px 18px rgba(0,0,0,.35); }
    #nf-vid-cap.hidden { display: none; }
    #nf-vid-ring { position: absolute; width: 44px; height: 44px; margin: -22px 0 0 -22px; border-radius: 50%;
      background: rgba(255,255,255,.35); border: 2px solid rgba(255,255,255,.9); box-shadow: 0 0 0 1px rgba(0,0,0,.15);
      opacity: 0; }
  \`;
  document.documentElement.appendChild(css);
  document.documentElement.appendChild(root);
})();
`;

/** How a video's captions look, one per video (angles.mjs turns them): a white box, a blue box, a near-black box. */
export const LOOKS = ["white", "blue", "ink"];

export class Director {
  /**
   * @param {import("playwright-core").Page} page  @param {string} dir  where the frames go
   * @param {{ look?: string }} [style]  the captions' look
   */
  constructor(page, dir, { look = "white" } = {}) {
    this.page = page;
    this.dir = dir;
    this.look = LOOKS.includes(look) ? look : "white";
    /** Each picture and how many frames it is held: [{ file, frames }]. */
    this.shots = [];
    this.n = 0;
    this.caption = { text: "", hook: false };
    fs.mkdirSync(dir, { recursive: true });
  }

  get frames() { return this.shots.reduce((s, x) => s + x.frames, 0); }
  get seconds() { return this.frames / FPS; }

  /** Puts the caption layer (back) on the page: a navigation takes it away. */
  async overlay() {
    await this.page.evaluate(OVERLAY);
    await this.page.evaluate(() => document.fonts.load('750 22px "NF Geist"')).catch(() => {});
    await this.page.evaluate(({ text, hook, look }) => {
      document.getElementById("nf-vid").className = "look-" + look;
      const cap = document.getElementById("nf-vid-cap");
      cap.classList.toggle("hidden", !text);
      cap.classList.toggle("hook", hook);
      cap.innerHTML = "";
      if (text) { const s = document.createElement("span"); s.textContent = text; cap.appendChild(s); }
    }, { ...this.caption, look: this.look });
  }

  async setCaption(text, { hook = false } = {}) {
    this.caption = { text: text || "", hook };
    await this.overlay();
  }

  async picture() {
    const file = path.join(this.dir, `p${String(this.n++).padStart(5, "0")}.jpg`);
    await this.page.screenshot({ path: file, type: "jpeg", quality: 90, scale: "device", animations: "allow" });
    return file;
  }

  /** One picture held for `seconds`. */
  async hold(seconds) {
    const frames = Math.max(1, Math.round(seconds * FPS));
    await this.overlay();
    this.shots.push({ file: await this.picture(), frames });
  }

  /** Every frame its own picture, `draw(k)` setting the page for k in [0, 1] first. */
  async animate(seconds, draw) {
    const frames = Math.max(2, Math.round(seconds * FPS));
    await this.overlay();
    for (let i = 0; i < frames; i++) {
      await draw(i / (frames - 1));
      this.shots.push({ file: await this.picture(), frames: 1 });
    }
  }

  /**
   * Scrolls `by` CSS pixels over `seconds`, eased in and out: the window, or the first scrollable element at or
   * around `selector`. Stops short at the end of what there is to scroll.
   */
  async scroll(by, seconds, selector = null) {
    const start = await this.page.evaluate((sel) => {
      let el = null;
      if (sel) {
        el = document.querySelector(sel);
        while (el && el !== document.body) {
          const oy = getComputedStyle(el).overflowY;
          if ((oy === "auto" || oy === "scroll") && el.scrollHeight > el.clientHeight) break;
          el = el.parentElement;
        }
        if (el === document.body) el = null;
      }
      document.documentElement.style.scrollBehavior = "auto";
      window.__nfScroller = el;
      return el ? el.scrollTop : window.scrollY;
    }, selector);
    await this.animate(seconds, (k) => this.page.evaluate(({ y }) => {
      const el = window.__nfScroller;
      if (el) el.scrollTop = y; else window.scrollTo(0, y);
    }, { y: start + by * ease(k) }));
  }

  /** A finger tap on `selector`: the ring lands and grows (0.3 s), then the tap itself. */
  async tap(selector, { click = true } = {}) {
    const el = this.page.locator(selector).first();
    await el.scrollIntoViewIfNeeded();
    const box = await el.boundingBox();
    if (!box) throw new Error(`Nothing to tap at ${selector}.`);
    await this.ring(box.x + box.width / 2, box.y + box.height / 2);
    if (click) await el.click();
  }

  /** A finger tap at a point on the screen (a key on the piano's canvas): the ring, then the click there. */
  async tapAt(x, y) {
    await this.ring(x, y);
    await this.page.mouse.click(x, y);
  }

  async ring(x, y) {
    await this.animate(0.3, (k) => this.page.evaluate(({ x, y, k }) => {
      const r = document.getElementById("nf-vid-ring");
      r.style.left = x + "px"; r.style.top = y + "px";
      r.style.opacity = String(k < 0.7 ? 1 : 1 - (k - 0.7) / 0.3);
      r.style.transform = `scale(${0.6 + 0.6 * k})`;
    }, { x, y, k }));
    await this.page.evaluate(() => { document.getElementById("nf-vid-ring").style.opacity = "0"; });
  }

  /** Types `text` into the field at `selector` a letter at a time over `seconds`, as a thumb types it. */
  async type(selector, text, seconds) {
    await this.page.locator(selector).first().scrollIntoViewIfNeeded();
    await this.page.focus(selector);
    await this.animate(seconds, (k) => this.page.evaluate(({ sel, v }) => {
      const el = document.querySelector(sel);
      el.value = v;
      el.dispatchEvent(new Event("input", { bubbles: true }));
    }, { sel: selector, v: text.slice(0, Math.round(text.length * Math.min(1, k * 1.15))) }));
  }

  /**
   * Films in real time for `seconds` (what moves on its own: a recording's clock and level), each picture held
   * until the next one is taken.
   */
  async live(seconds) {
    await this.overlay();
    const t0 = Date.now();
    let last = null, lastAt = 0;
    while (Date.now() - t0 < seconds * 1000) {
      const at = (Date.now() - t0) / 1000;
      const file = await this.picture();
      if (last) last.frames = Math.max(1, Math.round((at - lastAt) * FPS));
      last = { file, frames: 1 };
      lastAt = at;
      this.shots.push(last);
    }
    if (last) last.frames = Math.max(1, Math.round((seconds - lastAt) * FPS));
  }

  /** Stretches or trims the take to exactly `seconds` by changing how long its last picture is held. */
  fit(seconds) {
    const want = Math.round(seconds * FPS);
    const last = this.shots.at(-1);
    if (!last) return;
    const others = this.frames - last.frames;
    last.frames = Math.max(1, want - others);
  }
}

/** Ease in and out (quadratic): a hand starting and stopping a scroll. */
export function ease(k) {
  return k < 0.5 ? 2 * k * k : 1 - Math.pow(-2 * k + 2, 2) / 2;
}

/** The ffmpeg concat list for the pictures, each held its frames. */
export function concatList(shots) {
  const lines = ["ffconcat version 1.0"];
  for (const s of shots) lines.push(`file '${s.file.replace(/'/g, "'\\''")}'`, `duration ${(s.frames / FPS).toFixed(6)}`);
  // The concat demuxer drops the last file's duration unless the file is listed once more.
  if (shots.length) lines.push(`file '${shots.at(-1).file.replace(/'/g, "'\\''")}'`);
  return lines.join("\n") + "\n";
}
