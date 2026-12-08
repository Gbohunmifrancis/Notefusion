/**
 * Pro, in sight for a free account (board t-pro-nudge): the Go Pro pill in the tab headers, the Pro card on Home and the
 * line under a locked sheet's actions. Nothing here blocks or covers anything: the card hides for three days on its ×,
 * the pill and the line stay. The web app shows the same (web-site/assets/app.js `renderProNudges`), same words.
 */

/** How long the Pro card stays away after its ×. */
export const PRO_CARD_SNOOZE_MS = 3 * 24 * 60 * 60 * 1000;

/** AsyncStorage: when the card may come back (ms since 1970), per device. */
export const PRO_CARD_KEY = "nf.proCard.hiddenUntil";

export const PRO_CARD_TITLE = "Hear every sheet played";

/**
 * The card's title. With pay per song on (`payPerSong`), a free account's sheets are cut or wait behind Unlock this song,
 * so Pro is what reads every song whole.
 */
export function proCardTitle(payPerSong?: boolean): string {
  return payPerSong ? "Every song whole, with Pro" : PRO_CARD_TITLE;
}

/**
 * The line under the card's title: the price where the plans have answered, else what Pro adds (with pay per song,
 * song links are no longer Pro's alone: a free account sends them and unlocks the song).
 */
export function proCardLine(price: string | null, payPerSong?: boolean): string {
  return price ?? (payPerSong ? "Every sheet whole, playback, the parts and no ads" : "Playback, Learn my part, song links and no ads");
}

/** Under a locked sheet's actions. */
export const PRO_LINE = "Hear this sheet played and learn your part with Pro";

/** A free account the server has answered for: Pro members, guests and an account not yet read see none of it. */
export function freeAccount(s: { signedIn: boolean; known: boolean; isPro: boolean }): boolean {
  return s.signedIn && s.known && !s.isPro;
}

/** Whether the card shows now: a free account, and not put away in the last three days. */
export function proCardShown(s: { signedIn: boolean; known: boolean; isPro: boolean }, hiddenUntil: number | null, now: number): boolean {
  return freeAccount(s) && (hiddenUntil == null || !(hiddenUntil > now));
}

/** When a card put away now comes back. */
export function proCardHiddenUntil(now: number): number {
  return now + PRO_CARD_SNOOZE_MS;
}
