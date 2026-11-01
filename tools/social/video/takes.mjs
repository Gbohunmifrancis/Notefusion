// The takes a video is cut from: each the real site (web-site/, built from content/) on a 9:16 phone screen, against
// the mocked API's demo data (Amazing Grace from its hymn page, Old Hundredth with its four parts), played by a
// script: taps, a hum into the recorder, scrolls. Claude picks and orders them by id and writes the captions; it
// never writes code that runs here. No take opens the admin console or shows a real person, payment or count.

const SHEET = "#sheet svg";

async function openApp(d, origin) {
  await d.page.goto(origin + "/app/", { waitUntil: "load", timeout: 45_000 });
  await d.page.waitForLoadState("networkidle", { timeout: 8_000 }).catch(() => {});
}

/** Opens one of the demo sheets from the app's recent list, the sheet drawn and settled. */
async function openSheet(d, origin, title) {
  await openApp(d, origin);
  await d.page.waitForSelector(".recent-item", { state: "attached" });
  await d.page.evaluate((t) => [...document.querySelectorAll(".recent-item")].find((b) => b.textContent === t).click(), title);
  await d.page.waitForSelector("#result:not(.hidden)");
  await d.page.waitForSelector(SHEET, { timeout: 30_000 });
  await settleSheet(d);
}

async function settleSheet(d) {
  await d.page.evaluate(() => window.dispatchEvent(new Event("resize")));
  await d.page.waitForTimeout(1200);
  // The result card just under the sticky bar, as a person scrolls to it.
  await d.page.evaluate(() => {
    document.documentElement.style.scrollBehavior = "auto";
    const r = document.getElementById("result");
    const bars = [...document.querySelectorAll("header, .topbar, .app-topbar")].filter((el) => ["sticky", "fixed"].includes(getComputedStyle(el).position));
    const under = bars.reduce((m, el) => Math.max(m, el.getBoundingClientRect().height), 0);
    if (r) window.scrollTo(0, r.getBoundingClientRect().top + window.scrollY - under - 8);
  });
  await d.page.evaluate(() => document.fonts && document.fonts.ready);
}

/** The sheet full screen (the app's own expand button), the music at the top of its frame. */
async function fullScreen(d, frame) {
  await d.tap("#r-expand");
  await d.page.waitForTimeout(900);
  await d.page.evaluate(() => window.dispatchEvent(new Event("resize")));
  await d.page.waitForSelector(`${frame} svg`, { timeout: 30_000 });
  await d.page.waitForTimeout(1500);
}

/** A take into the recorder (Chromium's fake microphone), stopped, sent; the mocked job answers after a wait. */
async function humAndSend(d, origin, humSeconds) {
  await openApp(d, origin);
  await d.page.evaluate(() => window.scrollTo(0, 0));
  await d.hold(0.6);
  await d.tap("#src-tab-record");
  await d.page.waitForTimeout(300);
  await d.tap("#rec-btn");
  await d.page.waitForTimeout(400);
  await d.live(humSeconds);
  await d.tap(".nf-rec-stop");
  await d.page.waitForSelector(".nf-rec-use", { state: "visible" });
  await d.hold(0.7);
  await d.tap(".nf-rec-use");
  // The app's wait (queued, then reading) in real time, until the sheet is back.
  await d.live(1.6);
  await d.page.waitForSelector("#result:not(.hidden)", { timeout: 30_000 });
  await d.page.waitForSelector(SHEET, { timeout: 30_000 });
  await settleSheet(d);
}

export const TAKES = {
  "hum-record": {
    about: "Opens the app, taps Record, hums for a few seconds (the clock and level move), stops; the app reads it and the tune comes back written as staff notation (the demo take is Old Hundredth, offered as its hymnbook version). The core promise in one take.",
    min: 7,
    async run(d, { origin, seconds }) {
      await humAndSend(d, origin, Math.max(2.5, Math.min(5, seconds - 4)));
      await d.hold(1.2);
    },
  },
  hymnbook: {
    about: "Right after a hummed take, the app recognises the hymn and asks \"This sounds like All People That on Earth Do Dwell. Use the hymnbook version?\" above the sheet.",
    min: 6,
    async run(d, { origin, seconds }) {
      await humAndSend(d, origin, 2.5);
      await d.page.waitForSelector("#r-hymnbook:not(.hidden)", { timeout: 15_000 });
      await d.page.evaluate(() => { const el = document.getElementById("r-hymnbook"); el.scrollIntoView({ block: "center" }); });
      await d.hold(Math.max(1.5, seconds - 5.5));
    },
  },
  staff: {
    about: "Amazing Grace open in the app as staff notation (3/4, its pickup note), scrolled slowly through the score.",
    min: 3,
    async run(d, { origin, seconds }) {
      await openSheet(d, origin, "Amazing Grace");
      await d.hold(0.5);
      await fullScreen(d, "#sheet");
      await d.hold(0.7);
      await d.scroll(420, Math.max(1.5, seconds - 2), SHEET);
      await d.hold(0.6);
    },
  },
  solfa: {
    about: "Amazing Grace open in the app; taps the Tonic Solfa tab and the tune is shown in solfa (Doh is G), scrolled bar by bar.",
    min: 4,
    async run(d, { origin, seconds }) {
      await openSheet(d, origin, "Amazing Grace");
      await d.hold(0.5);
      await d.tap('.result-tabs .tab[data-view="solfa"]');
      await d.page.waitForTimeout(600);
      await d.tap("#r-expand");
      await d.page.waitForTimeout(900);
      await d.hold(0.8);
      await d.scroll(360, Math.max(1.5, seconds - 2.4), "#r-solfa");
      await d.hold(0.6);
    },
  },
  parts: {
    about: "Old Hundredth open in the app; taps Four parts and the soprano, alto, tenor and bass lines are shown, scrolled through.",
    min: 4,
    async run(d, { origin, seconds }) {
      await openSheet(d, origin, "Old Hundredth");
      await d.hold(0.5);
      await d.tap('#tab-parts');
      await d.page.waitForSelector("#sheet-parts svg", { timeout: 30_000 });
      await d.page.waitForTimeout(800);
      await fullScreen(d, "#sheet-parts");
      await d.hold(0.7);
      await d.scroll(520, Math.max(1.5, seconds - 2.6), "#sheet-parts svg");
      await d.hold(0.6);
    },
  },
  "learn-part": {
    about: "Old Hundredth open; taps Learn my part: choose soprano, alto, tenor or bass, loop a few bars, slow them down, sing it back.",
    min: 4,
    async run(d, { origin, seconds }) {
      await openSheet(d, origin, "Old Hundredth");
      await d.hold(0.5);
      await d.tap('.result-actions .act[data-tool="practice"]');
      await d.page.waitForSelector("#tool-modal:not(.hidden)");
      await d.page.waitForTimeout(800);
      await d.hold(Math.max(1.5, seconds - 0.8));
    },
  },
  "hymn-finder": {
    about: "The free hymn finder page after a hummed line: \"This sounds like Amazing Grace\", with its first line and a link to its solfa.",
    min: 3,
    async run(d, { origin, seconds, identify }) {
      await d.page.goto(origin + "/hymns/identify/", { waitUntil: "load", timeout: 45_000 });
      await d.page.waitForFunction(() => !!window.NfHymnIdentify);
      await d.hold(Math.min(1.2, seconds / 3));
      await d.page.evaluate((a) => window.NfHymnIdentify.render(a), identify);
      await d.page.$eval("#identify-result", (el) => { document.documentElement.style.scrollBehavior = "auto"; el.scrollIntoView({ block: "center" }); });
      await d.page.waitForTimeout(400);
      await d.hold(Math.max(1.5, seconds - 1.2));
    },
  },
  "hymn-library": {
    about: "The free hymn library: scrolls the list, then Amazing Grace's page with its solfa line by line under the words.",
    min: 5,
    async run(d, { origin, seconds }) {
      await d.page.goto(origin + "/hymns/", { waitUntil: "load", timeout: 45_000 });
      await d.hold(0.6);
      await d.scroll(700, Math.max(1.2, (seconds - 2) / 2));
      await d.page.goto(origin + "/hymns/amazing-grace/", { waitUntil: "load", timeout: 45_000 });
      await d.page.evaluate(() => document.fonts && document.fonts.ready);
      await d.hold(0.5);
      await d.scroll(800, Math.max(1.2, (seconds - 2) / 2));
      await d.hold(0.4);
    },
  },
  home: {
    about: "The NoteFusion home page: record, upload or paste a link and get the tune back in tonic solfa and staff notation; scrolled.",
    min: 3,
    async run(d, { origin, seconds }) {
      await d.page.goto(origin + "/", { waitUntil: "load", timeout: 45_000 });
      await d.page.evaluate(() => document.fonts && document.fonts.ready);
      await d.hold(0.8);
      await d.scroll(900, Math.max(1.5, seconds - 1.4));
      await d.hold(0.6);
    },
  },
};

export const TAKE_IDS = Object.keys(TAKES);
