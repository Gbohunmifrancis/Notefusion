/**
 * The weak-result card: what to say when a sheet did not come out clearly (overall confidence under `CONFIDENCE.clear`, `WEAK_BELOW`),
 * in a coach's words. How well a sheet comes out depends on what it was made from, so the card names the likely cause
 * for this kind of input (a mic take, an uploaded file, a song with its band, a link, a photo or PDF, a choir, chords, an
 * instrument over a band), then the way on: Pro's Fix a note and Trim for a free account, the same two tools for a
 * member, and a few tips for a cleaner recording. Never "the app failed", never a percentage.
 *
 * A copy of the web's `web-site/assets/weak-result.js` (the same tests, `weakResult.test.ts` ↔
 * `web-site/tests/weak-result.test.mjs`): change both together.
 */

/**
 * The line under which a sheet is weak: `CONFIDENCE.clear` in `lib/confidence` (kept as a number here so this file
 * imports nothing; `weakResult.test.ts` checks the two agree).
 */
export const WEAK_BELOW = 0.75;

export type WeakCause =
  | "mic"
  | "upload"
  | "song"
  | "link"
  | "preview"
  | "instruments"
  | "choir"
  | "chords"
  | "page"
  | "recording";

/** What the client knows it sent; null when it cannot tell (a sheet opened from the Library). */
export type WeakInput = "mic" | "upload" | "link" | "page" | null;

export interface WeakResultFacts {
  confidence: number | null | undefined;
  pro?: boolean;
  input?: WeakInput;
  mode?: string | null;
  /** It came from a link (the result's `source`). */
  linked?: boolean;
  /** The store's short preview stood in for the song. */
  preview?: boolean;
  /** The voice was lifted out of a band. */
  separated?: boolean;
  /** The lead instrument was read. */
  instruments?: boolean;
}

export interface WeakResultCard {
  cause: WeakCause;
  title: string;
  why: string;
  offer: string;
  /** A free account's button to Pro; null for a member. */
  proButton: string | null;
  /** A member's button to Fix a note; null for a free account. */
  fixButton: string | null;
  tipsButton: string;
  tips: string[];
  /** A recording is there to trim (never a photo or a PDF). */
  trim: boolean;
}

const LEAD = "How well a sheet comes out depends on the recording. ";

const TIPS_VOICE: readonly string[] = [
  "Sing or play one line, on your own.",
  "Hold the phone close, no more than an arm's length away.",
  "Find a quiet room, with no TV, fan or music behind you."
];

/** Each cause: the card's title, why it was hard, and three tips. */
export const CAUSES: Record<WeakCause, { title: string; why: string; tips: readonly string[] }> = {
  mic: {
    title: "Your recording made this one hard to hear",
    why: LEAD + "Background noise, music playing under your voice, several people singing at once or a phone held far away all blur the tune.",
    tips: TIPS_VOICE
  },
  upload: {
    title: "Your recording made this one hard to hear",
    why: LEAD + "Background noise, music under the tune, several voices at once or a file squeezed small all blur the notes.",
    tips: [
      "Choose a recording of one voice or instrument, on its own.",
      "Use the original file, not one forwarded or recorded off a speaker.",
      "Or record the tune yourself, close to the phone in a quiet room."
    ]
  },
  song: {
    title: "This song's mix made the tune hard to hear",
    why: LEAD + "In a song the singer is lifted out of the band first, and a loud band, backing vocals, effects like auto-tune or a low-quality file blur the tune.",
    tips: [
      "Use the studio recording at good quality, not a copy played off a speaker.",
      "Choose a part where the lead singer is clear and alone.",
      "Or record yourself singing the tune."
    ]
  },
  link: {
    title: "The song you linked was hard to hear",
    why: "How well a sheet comes out depends on the audio the link plays. A live video, a remix, a crowd or a band louder than the singer all blur the tune.",
    tips: [
      "Link the official studio version, not a live video, cover or remix.",
      "Choose a part where the singer is clear.",
      "Or record yourself singing the tune."
    ]
  },
  preview: {
    title: "Only the song's short preview could be read",
    why: "How well a sheet comes out depends on the audio. Only the store's short preview of this song could be read, and its busy mix blurs the tune.",
    tips: [
      "Upload the song's audio file instead.",
      "Or link another upload of the same song, the official studio version.",
      "Or record yourself singing the tune."
    ]
  },
  instruments: {
    title: "The band made the lead instrument hard to hear",
    why: LEAD + "The lead instrument is lifted out of the band first, and a busy band, other instruments on the same notes or a quiet solo blur its line.",
    tips: [
      "Choose a part where the instrument plays alone.",
      "Use a good-quality file, not a copy played off a speaker.",
      "Or record the instrument on its own."
    ]
  },
  choir: {
    title: "Your recording made the parts hard to tell apart",
    why: LEAD + "A room that echoes, a phone far from the choir or one part much louder than the others blur each voice.",
    tips: [
      "Record from the middle, close to the choir.",
      "Keep the room quiet and every part at an even level.",
      "For the clearest sheet, record one part at a time."
    ]
  },
  chords: {
    title: "Your recording made the chords hard to hear",
    why: LEAD + "Drums, a voice singing over the chords or an instrument far from the phone blur the harmony.",
    tips: [
      "Record the instrument close, without singing over it.",
      "Keep drums and other instruments out of it.",
      "Let each chord ring clearly before the next."
    ]
  },
  page: {
    title: "Your photo made this page hard to read",
    why: "How well a sheet comes out depends on the page you send. A dark, blurred or tilted photo, or a page cut off at the edges, hides notes.",
    tips: [
      "Lay the page flat in good light, with no shadow across it.",
      "Take the photo straight on, with the whole page in the picture.",
      "Send the PDF when you have one."
    ]
  },
  recording: {
    title: "The recording made this one hard to hear",
    why: LEAD + "Background noise, music under the tune, several voices at once or a phone held far away all blur the notes.",
    tips: TIPS_VOICE
  }
};

/** Which cause fits what was sent and what the result says of itself. */
export function weakCause(o: Omit<WeakResultFacts, "confidence">): WeakCause {
  if (o.input === "page") return "page";
  if (o.preview) return "preview";
  if (o.instruments) return "instruments";
  if (o.linked || o.input === "link") return "link";
  if (o.mode === "choir") return "choir";
  if (o.mode === "chords") return "chords";
  if (o.separated) return "song";
  if (o.input === "mic") return "mic";
  if (o.input === "upload") return "upload";
  return "recording";
}

/**
 * The card for a sheet, or null when it came out clearly (or says nothing of how sure it is). `pro` is a member's
 * version: the same cause, Fix a note and Trim, no upsell.
 */
export function weakResultCard(o: WeakResultFacts | null | undefined): WeakResultCard | null {
  if (!o) return null;
  const conf = o.confidence;
  if (typeof conf !== "number" || !Number.isFinite(conf) || conf >= WEAK_BELOW) return null;
  const cause = weakCause(o);
  const c = CAUSES[cause];
  const page = cause === "page";
  return {
    cause,
    title: c.title,
    why: c.why,
    offer: o.pro
      ? page
        ? "Correct any note that came out wrong with Fix a note."
        : "Correct any note that came out wrong with Fix a note, or trim the recording to its clean part."
      : page
        ? "Fix every wrong note with Pro."
        : "Fix every wrong note and trim the recording to the clean part with Pro.",
    proButton: o.pro ? null : "Fix it with Pro",
    fixButton: o.pro ? "Fix a note" : null,
    tipsButton: page ? "Tips for a clearer photo" : "Tips for a cleaner recording",
    tips: [...c.tips],
    trim: !page,
  };
}

/** What the lock says when a free account reaches for a note-fixing tool. */
export const FIX_LOCK = {
  title: "Fixing notes is Pro",
  text: "Correct any wrong note, by tapping it or in words, and trim the recording to its clean part with Pro.",
} as const;
