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
 * transcriptions.
 */
export function referralShareMessage(name: string, code: string): string {
  const first = name.trim().split(/\s+/)[0] ?? "A singer";
  return (
    `${first} invited you to NoteFusion — hum or sing a tune and get the Tonic Solfa and the sheet music.\n` +
    `${referralInviteUrl(code)}\n` +
    `Referral code: ${code}`
  );
}

/** The parts of `GET /api/referrals/me` the status line reads (older servers send no counts: they read as none). */
export interface ReferralStatusCounts {
  invitedCount: number;
  rewardedCount: number;
  choirReferredMembers: number;
  choirRewardThreshold: number;
  choirRewardGrantedAtUtc: string | null;
  countedCount?: number;
  waitingCount?: number;
  peoplePerWeek?: number;
  paused?: boolean;
}

function plural(n: number, one: string, many: string): string {
  return `${n} ${n === 1 ? one : many}`;
}

/**
 * What the invites have earned, as sentences: who joined and counted, how many more make the next free week, the weeks
 * earned, the choir's month. A mirror of web-site/assets/referral.js `statusLines` (same tests).
 */
export function referralStatusLines(s: ReferralStatusCounts): string[] {
  const perWeek = s.peoplePerWeek || 10;
  const counted = s.countedCount ?? 0;
  const waiting = s.waitingCount ?? 0;
  const weeks = s.rewardedCount ?? 0;
  if (s.paused) return ["Your invite rewards are paused. Chat with us if you think that's a mistake."];
  const lines: string[] = [];
  if (!s.invitedCount) {
    lines.push(`No one has joined with your code yet. Every ${perWeek} people who join and use NoteFusion earn you a free week of Pro.`);
  } else {
    lines.push(
      `${plural(s.invitedCount, "person", "people")} joined, ${counted} counted. ` +
        `${plural(perWeek - (counted % perWeek), "more person", "more people")} for your next free week of Pro.`,
    );
    if (waiting > 0)
      lines.push(`${plural(waiting, "person is", "people are")} still in their first week: people count once they've used NoteFusion for a week.`);
    if (weeks > 0) lines.push(`${plural(weeks, "free week", "free weeks")} earned.`);
  }
  lines.push(
    s.choirRewardGrantedAtUtc
      ? "Your choir earned a free month."
      : `${s.choirReferredMembers ?? 0} of ${s.choirRewardThreshold} invited singers in your choir for a free month.`,
  );
  return lines;
}

/** One invite as the server sends it (`ReferralInvite` in api/types; kept here so `node --test` needs no imports). */
export interface ReferralInviteIn {
  firstName: string;
  joinedAtUtc: string;
  state: string;
  reason: string | null;
}

export interface ReferralInviteRow {
  name: string;
  /** "Joined 14 Dec", in this phone's time; empty when the date cannot be read. */
  joined: string;
  state: string;
  /** Counted · Waiting · Won't count. */
  label: string;
  /** The server's own sentence (`ReferralChecks.ForOwner`), shown as it comes. */
  reason: string;
}

const MONTHS = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];
const STATE_LABELS: Record<string, string> = { counted: "Counted", waiting: "Waiting", wontCount: "Won't count" };

/**
 * The invites one by one, from `GET /api/referrals/me`'s `invites` (newest first, first names only). A mirror of
 * web-site/assets/referral.js `inviteRows` (same tests).
 */
export function referralInviteRows(s: { invites?: ReferralInviteIn[] } | null | undefined): ReferralInviteRow[] {
  return (s?.invites ?? []).map((i) => {
    const d = new Date(i.joinedAtUtc);
    return {
      name: i.firstName || "Someone",
      joined: Number.isNaN(d.getTime()) ? "" : `Joined ${d.getDate()} ${MONTHS[d.getMonth()]}`,
      state: i.state,
      label: STATE_LABELS[i.state] ?? "Waiting",
      reason: i.reason ?? "",
    };
  });
}
