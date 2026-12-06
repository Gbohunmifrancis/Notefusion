/**
 * Referral codes, as a singer meets them: typed from a shared message ("k7pq-2mzd"),
 * or inside a link — the app's `notefusion://invite/CODE`, or the website's
 * `https://notefusion.studio/app?ref=CODE` that a singer shares. Mirrors the server's
 * `ReferralRewards.NormaliseCode`: letters and digits only, upper-cased, exactly eight.
 *
 * A regex, not `new URL()`: React Native's URL polyfill does not implement `host` for custom
 * schemes. No React Native imports, so `node --test` can run it.
 */

export const REFERRAL_CODE_LENGTH = 8;

/** The code a singer typed, cleaned up, or null when it cannot be one. */
export function normaliseReferralCode(input: string | null | undefined): string | null {
  if (!input) return null;
  const code = input.replace(/[^a-z0-9]/gi, "").toUpperCase();
  return code.length === REFERRAL_CODE_LENGTH ? code : null;
}

/** The invite link for a code: the website, where a singer without the app lands. */
export function referralInviteUrl(code: string): string {
  return `https://notefusion.studio/app?ref=${code}`;
}

/**
 * The referral code inside a link, or null when the link is not a referral invite. Only the
 * invite shapes match, so `notefusion://join` (a choir invite) and `notefusion://listen` are
 * never touched.
 */
export function referralCodeFromUrl(url: string | null | undefined): string | null {
  if (!url) return null;
  const app = /^notefusion:\/\/\/?invite\/([^/?#]+)/i.exec(url);
  if (app) return normaliseReferralCode(decodeURIComponent(app[1]!));
  const web = /^https:\/\/(?:www\.)?notefusion\.studio\/app(?:\/invite\/([^/?#]+)|\/?\?(?:[^#]*&)?ref=([^&#]+))/i.exec(url);
  if (web) return normaliseReferralCode(decodeURIComponent((web[1] ?? web[2])!));
  return null;
}

/** A pasted message, link or bare code, whichever it is. */
export function referralCodeFromText(text: string | null | undefined): string | null {
  if (!text) return null;
  const link = /(notefusion:\/\/\S+|https:\/\/(?:www\.)?notefusion\.studio\/\S+)/i.exec(text);
  if (link) return referralCodeFromUrl(link[1]);
  return normaliseReferralCode(text);
}

/**
 * The message a singer shares, WhatsApp-friendly: what NoteFusion does, the link, and the code
 * itself for a singer who would rather type it than tap. No claim about accuracy or free
 * transcriptions beyond the free week the programme itself pays.
 */
export function referralShareMessage(name: string, code: string): string {
  const first = name.trim().split(/\s+/)[0] ?? "A singer";
  return (
    `${first} invited you to NoteFusion — hum or sing a tune and get the Tonic Solfa and the sheet music.\n` +
    `${referralInviteUrl(code)}\n` +
    `Referral code: ${code}`
  );
}
