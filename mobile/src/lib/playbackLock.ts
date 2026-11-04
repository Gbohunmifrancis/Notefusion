/**
 * Whether a sheet's playback and Learn my part are locked for the account looking at it.
 *
 * After the trial a free account's weekly transcription is the sheet alone: no playback (the dock's play, Rehearse's
 * slow & loop) and no Learn my part. A sheet made on the trial, or paid for with a bought transcription, keeps them for
 * good, and Pro has them on every sheet. The server says which per sheet: `proFeatures` on the job and on the saved
 * sheet (`ProGate.For`, `Transcription.Unlocked`).
 *
 * Locked only when all of it is known: an account (never a guest's preview or the example), billing answered and not
 * Pro (a dropped request must not lock a paying customer out, as the quota gates fail open), and the sheet's own
 * `proFeatures === false`. Absent — an older server, a hymn from the book, a choir's shared sheet — is never locked.
 */
export interface PlaybackLockInput {
  /** A guest's preview in the signed-out stack: not an account's sheet. */
  guest?: boolean;
  /** "See an example": the bundled hymn, which plays for everyone. */
  example?: boolean;
  /** The subscription has been read from the server (`useSubscription().known`). */
  known: boolean;
  isPro: boolean;
  /** The sheet's `proFeatures`, from its job or its saved record; undefined when the server did not say. */
  proFeatures?: boolean | null;
}

export function playbackLocked(input: PlaybackLockInput): boolean {
  if (input.guest || input.example) return false;
  if (!input.known || input.isPro) return false;
  return input.proFeatures === false;
}

/** The line the locked player shows, and what a locked Learn my part says. */
export const PLAYBACK_LOCK_LINE = "Playback and Learn my part are Pro.";
