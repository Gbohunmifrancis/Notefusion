/**
 * "What is this recording?" — the two answers the Record screen offers for audio from outside the
 * app (an imported file, a phone held up to a speaker), in the order and with the cost each has on
 * this account (board a-core/03). Pure, so the cost lines are tested (`recordKind.test.ts`); the
 * screen draws them as choice rows in the bottom sheet.
 *
 * The costs follow the allowance rules: a song with instruments (its voice isolated first) is one
 * of Pro's songs this month, or a bought song on a free account; a hummed or sung tune is free on
 * Pro and one of the week's free ones (then a bought one) on a free account. A free account's trial
 * (everything Pro has) is spent before either, by a song or a tune. Billing not yet known
 * shows no cost at all rather than a wrong one.
 */

export type RecordingKind = "song" | "voice";

export interface KindBilling {
  /** The billing state has been read; until then nothing is said about cost. */
  known: boolean;
  isPro: boolean;
  /** Pro's songs left this month, when the server sent it. */
  songCreditsRemaining?: number | null;
  /** This week's free ones left. */
  freeRemaining: number;
  /** The free trial left (a song or a tune, with everything Pro has); absent from an older server. */
  trialRemaining?: number;
  /** Bought transcriptions left. */
  boughtRemaining: number;
  /** Pay per song (the server's `payPerSong`): every take is read whole and unlocked after; nothing is spent to send. */
  payPerSong?: boolean;
  /** Songs held to unlock with, under pay per song. */
  songCredits?: number;
  /** This month's free take (its first 30 seconds) is still there, under pay per song. */
  freeTakeAvailable?: boolean;
}

export interface KindChoice {
  kind: RecordingKind;
  title: string;
  icon: "song" | "sing";
  /** The answer given last time: listed first and marked. */
  lastTime: boolean;
  /** What it costs here, as a short chip; undefined when billing is not known. */
  cost?: string;
}

const TITLES: Record<RecordingKind, string> = {
  song: "A song with instruments",
  voice: "A tune I hummed or sang",
};

function boughtLine(n: number): string {
  return n === 1 ? "Uses your last bought song" : `Uses 1 of your ${n} bought songs`;
}

function trialLine(n: number): string {
  return n === 1 ? "Uses the last of your trial" : `Uses 1 of the ${n} left in your trial`;
}

/** Under pay per song a song and a tune cost the same: nothing to send, an unlock to see it all. */
function payPerSongCost(b: KindBilling): string {
  const n = b.songCredits ?? 0;
  if (n > 0) return n === 1 ? "Unlock it with your last song" : `Unlock it with 1 of your ${n} songs`;
  return b.freeTakeAvailable ? "This month's free take: its first 30 seconds" : "Read now, unlock it after";
}

function songCost(b: KindBilling): string | undefined {
  if (!b.known) return undefined;
  if (!b.isPro && b.payPerSong) return payPerSongCost(b);
  if (b.isPro) {
    const n = b.songCreditsRemaining;
    if (typeof n !== "number") return undefined;
    if (n <= 0) return "No songs left this month";
    return n === 1 ? "Your last song this month" : `1 of your ${n} songs this month`;
  }
  // The trial comes first, then a bought song.
  if ((b.trialRemaining ?? 0) > 0) return trialLine(b.trialRemaining!);
  return b.boughtRemaining > 0 ? boughtLine(b.boughtRemaining) : "Needs Pro or a bought song";
}

function tuneCost(b: KindBilling): string | undefined {
  if (!b.known) return undefined;
  if (b.isPro) return "Costs nothing";
  if (b.payPerSong) return payPerSongCost(b);
  // A submit spends the trial first, then a free one, then a bought one.
  if ((b.trialRemaining ?? 0) > 0) return trialLine(b.trialRemaining!);
  if (b.freeRemaining > 0) {
    return b.freeRemaining === 1 ? "Uses your last free one this week" : `Uses 1 of ${b.freeRemaining} free this week`;
  }
  return b.boughtRemaining > 0 ? boughtLine(b.boughtRemaining) : undefined;
}

/** Where the audio came from, and whether this phone has answered the question before. */
export interface KindContext {
  answered: boolean;
  fromMic: boolean;
}

/**
 * The answer put first before anyone has given one. A take from the mic is a hummed or sung tune (a phone held
 * up to a speaker is the exception); a file from the phone is a song, unless this account cannot send a song
 * (free, no trial left, none bought), when offering it first only led to "Songs need Pro" and a second choice.
 */
export function defaultKind(fromMic: boolean, billing: KindBilling): RecordingKind {
  if (fromMic) return "voice";
  const cannotSendSong =
    billing.known && !billing.isPro && !billing.payPerSong && (billing.trialRemaining ?? 0) <= 0 && billing.boughtRemaining <= 0;
  return cannotSendSong ? "voice" : "song";
}

/** The two answers: the one given last time first (and marked), else the likelier one for where the audio came from. */
export function recordKindChoices(
  remembered: RecordingKind,
  billing: KindBilling,
  context: KindContext = { answered: true, fromMic: false },
): KindChoice[] {
  const first = context.answered ? remembered : defaultKind(context.fromMic, billing);
  const song: KindChoice = {
    kind: "song",
    title: TITLES.song,
    icon: "song",
    lastTime: context.answered && remembered === "song",
    cost: songCost(billing),
  };
  const voice: KindChoice = {
    kind: "voice",
    title: TITLES.voice,
    icon: "sing",
    lastTime: context.answered && remembered === "voice",
    cost: tuneCost(billing),
  };
  return first === "song" ? [song, voice] : [voice, song];
}
