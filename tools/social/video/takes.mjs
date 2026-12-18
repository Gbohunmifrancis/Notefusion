// The takes a video is cut from: each the real site (web-site/, built from content/) on a 9:16 phone screen, against
// the mocked API's demo data (Amazing Grace from its hymn page, Old Hundredth with its four parts, a Playful singer's
// Practice tab and arcade stages written by the app's own practice code), played by a script: taps, a hum into the
// recorder, typing, scrolls. Each says the tune it shows (`tune`, null for none), so the piano under it can match.
// Claude picks and orders them by id and writes the captions; it never writes code that runs here. No take opens
// the admin console or shows a real person, payment or count.

import fs from "node:fs";
import path from "node:path";
import { ROOT, SITE_DIR, graceSheet, practiceDemo } from "../lib/shoot.mjs";

const SHEET = "#sheet svg";
/** The page a photographed-score take sends: the engraved Amazing Grace the worker's own sheet check reads. */
const PAGE_PHOTO = path.join(ROOT, "server/app/data/sheet_check/amazing-grace.png");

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

/** Opens a result tool (Slow & loop, Transpose, Fix a note, See chords) on a demo sheet from its row of actions. */
async function openTool(d, origin, title, tool) {
  await openSheet(d, origin, title);
  await d.hold(0.4);
  await d.tap(`.result-actions .act[data-tool="${tool}"]`);
  await d.page.waitForTimeout(900);
}

/**
 * The Practice tab, its top settled: the hero (today's lesson) drawn and the Arcade's folded row opened, so its four
 * game cards are on the page for the scroll down to them and for a game's tap.
 */
async function openPractice(d, origin) {
  await d.page.goto(origin + "/app/?view=practice", { waitUntil: "load", timeout: 45_000 });
  await d.page.waitForSelector("#pv-drill", { timeout: 20_000 });
  await d.page.waitForSelector("#pv-fold-arcade .pv-fold-row", { timeout: 20_000 });
  await d.page.$eval("#pv-fold-arcade .pv-fold-row", (b) => { if (b.getAttribute("aria-expanded") !== "true") b.click(); });
  await d.page.waitForSelector("#pv-fold-arcade .pv-game-card", { timeout: 20_000 });
  await d.page.evaluate(() => { document.documentElement.style.scrollBehavior = "auto"; window.scrollTo(0, 0); });
  await d.page.evaluate(() => document.fonts && document.fonts.ready);
  await d.page.waitForTimeout(800);
}

/**
 * An arcade game from the Practice tab: its tile, the intro, then `rounds` rounds answered right (the demo deal's own
 * answers), each with its green panel, held for what is left of `seconds`.
 */
async function playGame(d, origin, game, seconds, rounds = 2) {
  const deal = practiceDemo()["game:" + game];
  await openPractice(d, origin);
  await d.page.$eval(`.pv-game-card[data-game="${game}"]`, (el) => el.scrollIntoView({ block: "center" }));
  await d.hold(0.6);
  await d.tap(`.pv-game-card[data-game="${game}"]`);
  await d.page.waitForSelector("#pg-start", { timeout: 15_000 });
  await d.page.waitForTimeout(500);
  await d.hold(0.9);
  await d.tap("#pg-start");
  for (let i = 0; i < rounds; i++) {
    const r = deal.rounds[i];
    await d.page.waitForSelector(".pg-tile:not([disabled])", { timeout: 10_000 });
    await d.page.waitForTimeout(300);
    await d.hold(game === "staff" ? 0.4 : 0.9);
    // The tile to tap: a syllable's by its letters, a hymn's or a scale's by its place among the choices.
    await d.page.evaluate(({ game, r }) => {
      const tiles = [...document.querySelectorAll(".pg-tile:not([disabled])")];
      tiles.forEach((t) => t.removeAttribute("data-nf-pick"));
      let pick = null;
      if (game === "hymn") pick = tiles[(r.hymns || []).findIndex((h) => h.slug === r.answer)];
      else if (game === "which-scale") pick = tiles[(r.scales || []).findIndex((x) => x.code === r.answer)];
      else pick = tiles.find((t) => (t.querySelector("b") || {}).textContent === r.answer);
      if (pick) pick.setAttribute("data-nf-pick", "1");
    }, { game, r });
    await d.tap("[data-nf-pick]");
    // Staff to solfa moves on by itself a moment after a right tap: the key's green is seen, then the next note.
    if (game === "staff") {
      await d.hold(i === rounds - 1 ? Math.max(1, seconds - 4.3 - rounds * 1.1) : 0.35);
      continue;
    }
    await d.page.waitForSelector("#pg-next", { timeout: 10_000 });
    await d.page.$eval("#pg-next", (el) => el.scrollIntoView({ block: "end" }));
    await d.hold(i === rounds - 1 ? Math.max(1.2, seconds - 4.5 - rounds * 1.8) : 1.1);
    if (i < rounds - 1) await d.tap("#pg-next");
  }
}

/**
 * The Piano tab on Amazing Grace, the roll's instance kept on the page (window.__nfRoll, and the key a note waits on
 * as window.__nfTarget) so a take can find the key to tap.
 */
async function openPiano(d, origin) {
  await openSheet(d, origin, "Amazing Grace");
  await d.page.evaluate(() => {
    let real;
    Object.defineProperty(window, "NfPianoRoll", {
      configurable: true,
      get() { return real; },
      set(v) {
        const create = v.create;
        real = { ...v, create(canvas, scroller, on) {
          const roll = create(canvas, scroller, on), waitOn = roll.waitOn;
          roll.waitOn = (midi) => { window.__nfTarget = midi; return waitOn(midi); };
          window.__nfRoll = { canvas, scroller };
          return roll;
        } };
      },
    });
  });
  await d.hold(0.4);
  await d.tap("#tab-roll");
  await d.page.waitForFunction(() => !!window.__nfRoll, null, { timeout: 15_000 });
  await d.page.waitForTimeout(900);
  await d.page.$eval("#roll-scroll", (el) => { document.documentElement.style.scrollBehavior = "auto"; el.scrollIntoView({ block: "end" }); window.scrollBy(0, 70); });
  await d.page.waitForTimeout(300);
}

/** Where the key a note waits on sits on the screen: the roll's own layout (piano-roll.js) for the tune's notes. */
async function waitingKey(d, midis) {
  return d.page.evaluate((midis) => {
    const target = window.__nfTarget, { canvas, scroller } = window.__nfRoll;
    if (target == null) return null;
    const coarse = matchMedia("(pointer: coarse)").matches;
    const keys = window.NfPianoRoll.keyboard(midis, scroller.clientWidth, coarse ? 48 : 28);
    const k = keys.find((x) => x.midi === target);
    if (!k) return null;
    const box = canvas.getBoundingClientRect(), h = box.height;
    const keysH = Math.max(110, Math.min(160, h * 0.3)), rollH = h - keysH;
    return { x: box.left + k.x + k.w / 2, y: box.top + rollH + keysH * (k.black ? 0.3 : 0.78) };
  }, midis);
}

export const TAKES = {
  "hum-record": {
    about: "Opens the app, taps Record, hums for a few seconds (the clock and level move), stops; the app reads it and the tune comes back written as staff notation (the demo take is Old Hundredth, offered as its hymnbook version). The core promise in one take.",
    min: 7,
    tune: "old-hundredth",
    async run(d, { origin, seconds }) {
      await humAndSend(d, origin, Math.max(2.5, Math.min(5, seconds - 4)));
      await d.hold(1.2);
    },
  },
  hymnbook: {
    about: "Right after a hummed take, the app recognises the hymn and asks \"This sounds like All People That on Earth Do Dwell. Use the hymnbook version?\" above the sheet.",
    min: 6,
    tune: "old-hundredth",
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
    tune: "amazing-grace",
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
    tune: "amazing-grace",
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
    tune: "old-hundredth",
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
    tune: "old-hundredth",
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
    tune: "amazing-grace",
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
    tune: "amazing-grace",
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
    tune: null,
    async run(d, { origin, seconds }) {
      await d.page.goto(origin + "/", { waitUntil: "load", timeout: 45_000 });
      await d.page.evaluate(() => document.fonts && document.fonts.ready);
      await d.hold(0.8);
      await d.scroll(900, Math.max(1.5, seconds - 1.4));
      await d.hold(0.6);
    },
  },
  "practice-path": {
    about: "The Practice tab: a nine-day streak, XP and the grade across the top, today's lesson card with its drill in solfa, Doh the bird and the big Start lesson button, then scrolls down past the folded rows (today's quests, the Arcade) to the Arcade's four games. Practice that feels like a game.",
    min: 4,
    tune: null,
    async run(d, { origin, seconds }) {
      await openPractice(d, origin);
      await d.hold(Math.min(2, seconds / 3));
      await d.scroll(900, Math.max(1.5, seconds - 2.6));
      await d.hold(0.6);
    },
  },
  "game-which-note": {
    about: "Arcade game Which note? on the Practice tab: the piano plays doh, then a note; the singer taps the syllable on the ladder of solfa (m, s, d'...) and it turns green: right. Ear training as a game.",
    min: 7,
    tune: null,
    async run(d, { origin, seconds }) { await playGame(d, origin, "which-note", seconds); },
  },
  "game-staff": {
    about: "Arcade game Note race (Staff to solfa): a note appears on the treble stave with its key (\"Doh is ...\") and a clock running; the player taps its solfa syllable before time runs out, then the next. Learning to read the staff through solfa.",
    min: 7,
    tune: null,
    async run(d, { origin, seconds }) { await playGame(d, origin, "staff", seconds, 4); },
  },
  "game-hymn": {
    about: "Arcade game Name that hymn: the piano plays a hymn's opening, three hymns to pick from; the right one turns green and shows its opening in solfa with a link to the hymn's page.",
    min: 6,
    tune: "praise-my-soul-the-king-of-heaven",
    async run(d, { origin, seconds }) { await playGame(d, origin, "hymn", seconds, 1); },
  },
  "game-scale": {
    about: "Arcade game Which scale?: a scale played up and back down on the piano (major, minor, pentatonic and more); the player picks its name and the right one shows its solfa.",
    min: 6,
    tune: null,
    async run(d, { origin, seconds }) { await playGame(d, origin, "which-scale", seconds, 1); },
  },
  "piano-roll": {
    about: "Amazing Grace on the app's Piano tab: the notes fall onto the keys of a piano keyboard as it plays, at half speed, each note and each key labelled with its solfa (d r m s...). See which key to press.",
    min: 4,
    tune: "amazing-grace",
    async run(d, { origin, seconds }) {
      await openPiano(d, origin);
      await d.hold(0.5);
      await d.tap('.roll-speed [data-rate="0.5"]');
      await d.tap("#roll-play");
      await d.live(Math.max(2, seconds - 1.7));
      await d.page.evaluate(() => document.getElementById("roll-play").click());
    },
  },
  "play-along": {
    about: "Play along on the Piano tab: the falling notes stop and wait on each note of Amazing Grace, its key ringed in blue, until it is tapped; a finger taps the keys one by one and the tune moves on (\"Play s · note 3 of 31\").",
    min: 6,
    tune: "amazing-grace",
    async run(d, { origin, seconds }) {
      const midis = graceSheet(SITE_DIR).notes.map((n) => Math.round(n.pitchMidi)).filter((m) => m > 0);
      await openPiano(d, origin);
      await d.tap("#roll-along");
      await d.page.waitForTimeout(500);
      await d.page.$eval("#roll-scroll", (el) => { el.scrollIntoView({ block: "end" }); window.scrollBy(0, 70); });
      await d.hold(0.8);
      for (let i = 0; i < 8 && d.seconds < seconds - 1.4; i++) {
        // The roll falls to the next note in real time and waits there: filmed live until it lands.
        for (let w = 0; w < 6 && (await d.page.evaluate(() => window.__nfTarget)) == null; w++) await d.live(0.3);
        const at = await waitingKey(d, midis);
        if (!at) break;
        await d.tapAt(at.x, at.y);
        await d.page.evaluate(() => { window.__nfTarget = null; });
        await d.live(0.3);
      }
      await d.hold(0.6);
    },
  },
  "slow-loop": {
    about: "Slow & loop on Amazing Grace: the speed set to 0.75x and Loop bars ticked (bars 1 to 4), then Play: hear a hard passage slowly, over and over, until it is learned.",
    min: 5,
    tune: "amazing-grace",
    async run(d, { origin, seconds }) {
      await openTool(d, origin, "Amazing Grace", "rehearse");
      await d.page.selectOption("#rate", "0.75");
      await d.page.evaluate(() => document.getElementById("rate").dispatchEvent(new Event("change")));
      await d.hold(0.5);
      await d.tap("#loop-on");
      await d.hold(0.5);
      await d.tap("#rehearse-play");
      await d.hold(Math.max(1.2, seconds - 3.2));
    },
  },
  transpose: {
    about: "Transpose for my choir on Amazing Grace: the minus button pressed twice, the key moves from G major down to F major (\"Transpose to F major\") and the singers' ranges are checked (\"comfortable\"); the solfa reads exactly as before, only Doh moves.",
    min: 5,
    tune: "amazing-grace",
    async run(d, { origin, seconds }) {
      await openTool(d, origin, "Amazing Grace", "transpose-section");
      await d.hold(0.6);
      await d.tap("#tr-down");
      await d.hold(0.5);
      await d.tap("#tr-down");
      await d.hold(Math.max(1.2, seconds - 3.5));
    },
  },
  "fix-note": {
    about: "Fix a note in words on Amazing Grace: types \"change note 5 to s\" into the box, taps Change it, and the sheet is rewritten with that note changed (with Undo). Correct a sheet the way you would tell a choir member.",
    min: 6,
    tune: "amazing-grace",
    async run(d, { origin, seconds }) {
      await openTool(d, origin, "Amazing Grace", "fix-section");
      await d.type("#fix-text", "change note 5 to s", 1.6);
      await d.hold(0.3);
      await d.tap("#fix-apply");
      await d.page.waitForTimeout(1200);
      await d.page.$eval("#fix-said", (el) => el.scrollIntoView({ block: "center" }));
      await d.hold(Math.max(1.2, seconds - 3.6));
    },
  },
  "song-link": {
    about: "The app's Song link tab: a YouTube link to a hymn recording pasted in, the app finds the song (its title and length) and lets you pick the part to transcribe, taps Transcribe, and the tune comes back as a sheet. Works with YouTube, Spotify and Apple Music links.",
    min: 8,
    tune: "old-hundredth",
    async run(d, { origin, seconds }) {
      await openApp(d, origin);
      await d.page.evaluate(() => window.scrollTo(0, 0));
      await d.hold(0.5);
      await d.tap("#src-tab-link");
      await d.page.waitForTimeout(300);
      await d.type("#link-url", "https://youtu.be/notefusion-demo", 1.2);
      await d.page.waitForFunction(() => !document.querySelector("#link-section .link-looking") && document.getElementById("link-section").children.length > 0, null, { timeout: 10_000 }).catch(() => {});
      await d.page.waitForTimeout(500);
      await d.page.$eval("#link-submit", (el) => el.scrollIntoView({ block: "end" }));
      await d.hold(Math.min(2, Math.max(1.2, seconds - 7)));
      await d.tap("#link-submit");
      await d.live(1.6);
      await d.page.waitForSelector("#result:not(.hidden)", { timeout: 30_000 });
      await d.page.waitForSelector(SHEET, { timeout: 30_000 });
      await settleSheet(d);
      await d.hold(1.2);
    },
  },
  "sheet-photo": {
    about: "The app's Sheet music tab: a photo of a printed hymn page (Amazing Grace) is chosen, the app reads the page and gives the tune back in staff notation and tonic solfa, ready to check, play and transpose.",
    min: 7,
    tune: "amazing-grace",
    async run(d, { origin, seconds }) {
      await openApp(d, origin);
      await d.page.evaluate(() => window.scrollTo(0, 0));
      await d.hold(0.5);
      await d.tap("#src-tab-sheet");
      await d.page.waitForTimeout(400);
      await d.hold(0.7);
      // A file chosen goes at once, as on a phone after the camera.
      await d.page.setInputFiles("#sheet-input", { name: "amazing-grace.png", mimeType: "image/png", buffer: fs.readFileSync(PAGE_PHOTO) });
      await d.live(1.6);
      await d.page.waitForSelector("#result:not(.hidden)", { timeout: 30_000 });
      await d.page.waitForSelector(SHEET, { timeout: 30_000 });
      await settleSheet(d);
      await d.hold(Math.max(1.2, seconds - 4.6));
    },
  },
  library: {
    about: "The app's Library: every tune transcribed lands there by itself; types \"grace\" in the search and Amazing Grace is found.",
    min: 4,
    tune: null,
    async run(d, { origin, seconds }) {
      await d.page.goto(origin + "/app/?view=library", { waitUntil: "load", timeout: 45_000 });
      await d.page.waitForSelector("#lib-search", { timeout: 15_000 });
      await d.page.waitForTimeout(900);
      await d.hold(1);
      await d.type("#lib-search", "grace", 0.9);
      await d.page.waitForTimeout(400);
      await d.hold(Math.max(1.2, seconds - 2.2));
    },
  },
};

export const TAKE_IDS = Object.keys(TAKES);

/** The tunes a plan's takes show (a sheet, a hymn's page, the piano), so the piano under the video can play one of them. */
export function tunesShown(beats) {
  return [...new Set((beats || []).map((b) => TAKES[b.take]?.tune).filter(Boolean))];
}
