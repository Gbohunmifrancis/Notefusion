// The browser a video is filmed in: the built site served on 127.0.0.1, a 9:16 phone, the demo API (lib/shoot.mjs)
// with the job's wait, Chromium's fake microphone for the recorder, signed in as "NoteFusion Demo".
import { BLOCKED, CDN, mockApi, relay, serveSite, SITE_DIR } from "../lib/shoot.mjs";
import { VIDEO_VIEWPORT } from "./director.mjs";

export const IDENTIFY = {
  match: { slug: "amazing-grace", title: "Amazing Grace", tune: "NEW BRITAIN", url: "https://notefusion.studio/hymns/amazing-grace", kind: "hymn", confidence: 0.32, firstLine: "Amazing grace! how sweet the sound" },
  notesHeard: 16, tooShort: false, secondsHeard: 15,
};

/** Resolves { origin, browser, newPage, close }. */
export async function openStudio({ siteDir = SITE_DIR, executablePath, relayCdn = false, chromium, theme = "dark" } = {}) {
  if (!chromium) ({ chromium } = await import("playwright-core"));
  const { server, origin } = await serveSite(siteDir);
  const browser = await chromium.launch({
    executablePath: executablePath || undefined,
    args: ["--use-fake-ui-for-media-stream", "--use-fake-device-for-media-stream", "--autoplay-policy=no-user-gesture-required"],
  });
  const ctx = await browser.newContext({
    viewport: { width: VIDEO_VIEWPORT.width, height: VIDEO_VIEWPORT.height }, deviceScaleFactor: VIDEO_VIEWPORT.deviceScaleFactor,
    isMobile: true, hasTouch: true, colorScheme: theme, locale: "en-GB", timezoneId: "Europe/London",
    permissions: ["microphone"],
  });
  await ctx.route(BLOCKED, (r) => r.abort());
  if (relayCdn) await ctx.route(CDN, relay);
  await mockApi(ctx, siteDir, { readyAfterMs: 1400 });
  await ctx.addInitScript((t) => {
    try {
      localStorage.setItem("nf.web.theme", t);
      localStorage.setItem("nf.web.onboarded", "1");
      localStorage.setItem("nf.web.source", "record");
      localStorage.setItem("nf.web.tokens", JSON.stringify({ accessToken: "demo", refreshToken: "demo", expiresAt: "2099-01-01T00:00:00Z" }));
      localStorage.setItem("nf.web.notify.asked", "1");
      localStorage.setItem("nf.web.sounds", "off");
      // The cookie notice answered (rejected: no ads, no analytics), so it never covers a shot or catches a tap.
      localStorage.setItem("nf.consent", JSON.stringify({ v: 1, choice: "rejected", at: "2026-01-01T00:00:00Z" }));
    } catch { /* private mode */ }
  }, theme);
  const errors = [];
  return {
    origin, errors,
    async newPage() {
      const page = await ctx.newPage();
      page.on("pageerror", (e) => errors.push(String(e)));
      return page;
    },
    async close() { await browser.close(); server.close(); },
  };
}
