/**
 * "Tips for you": Home's one suggestion card, chosen by the API from the account's own activity (GET /api/me/tip).
 *
 * This is what the phone adds: which tip to draw, given what was put away on this phone. A tip's `key` names what it
 * is about (a job, a sheet, a week, a month); × or its action puts that key away, and it stays away until the API's tip
 * is about something else. Pure, a copy of web-site/assets/user-tip.js with the same tests (`userTip.test.ts`).
 *
 * "whatsapp" is a target the API offers only to a client that asks for it (`?targets=whatsapp`, `tipPath`): its tip
 * opens the NoteFusion chat (`url`, a wa.me link) in WhatsApp. Once put away it stays away: the phone stops asking.
 */
import type { UserTip, UserTipState } from "../api/types";

/** Keys remembered: the newest of these; an older one could not come back by then. */
export const TIPS_KEPT = 30;
export const TIP_TARGETS = ["record", "sheet", "practice", "library", "whatsapp"] as const;

/** The WhatsApp tip's key and target, and the only links it may open. */
export const WHATSAPP_TIP = "whatsapp";
const CHAT = /^https:\/\/wa\.me\/[0-9]+(\?[^\s]*)?$/;

/** Whether `url` is a WhatsApp chat link (wa.me), the only kind a tip or its notification may open. */
export function isChatLink(url: unknown): url is string {
  return typeof url === "string" && CHAT.test(url);
}

/** The tip to draw, or null: tips off, none to give, one this build cannot act on, or one already put away. */
export function shownTip(state: UserTipState | null | undefined, away: readonly string[] | null | undefined): UserTip | null {
  const tip = state && state.enabled ? state.tip : null;
  if (!tip || !tip.key || !tip.title || !(TIP_TARGETS as readonly string[]).includes(tip.target)) return null;
  if (tip.target === "sheet" && !tip.sheetId) return null;
  if (tip.target === WHATSAPP_TIP && !isChatLink(tip.url)) return null;
  return (away ?? []).includes(tip.key) ? null : tip;
}

/** The address to ask for the tip: the WhatsApp tip too, unless it was put away on this phone. */
export function tipPath(away: readonly string[] | null | undefined): string {
  return (away ?? []).includes(WHATSAPP_TIP) ? "/api/me/tip" : `/api/me/tip?targets=${WHATSAPP_TIP}`;
}

/** `away` with `key` put away, newest last, at most TIPS_KEPT. */
export function putTipAway(away: readonly string[] | null | undefined, key: string): string[] {
  const list = (away ?? []).filter((k) => k !== key);
  list.push(key);
  return list.slice(-TIPS_KEPT);
}

/** What was put away, as stored for `owner` (the account's id): another account's list is not this one's. */
export function readTipsAway(json: string | null | undefined, owner: string | null): string[] {
  try {
    const v = JSON.parse(json || "null") as { owner?: unknown; keys?: unknown } | null;
    return v && v.owner === owner && Array.isArray(v.keys)
      ? v.keys.filter((k): k is string => typeof k === "string").slice(-TIPS_KEPT)
      : [];
  } catch {
    return [];
  }
}

export function writeTipsAway(away: readonly string[] | null | undefined, owner: string | null): string {
  return JSON.stringify({ owner, keys: (away ?? []).slice(-TIPS_KEPT) });
}
