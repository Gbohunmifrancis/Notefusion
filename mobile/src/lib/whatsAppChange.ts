/**
 * A change to the account's WhatsApp link, told once on this phone (GET /api/whatsapp/me's `lastChange`): connected,
 * replaced by another number, or disconnected, wherever it was made (the website, the chat's "unlink", the code sent from
 * the number). Pure; `lib/useWhatsAppChange` reads and shows it. The web keeps its own copy in
 * web-site/assets/whatsapp-change.js, with the same tests.
 */
import type { WhatsAppLinkChange } from "../api/types.ts";

/** Older than this, a change is not news to a phone that never showed it (a new install, a new sign-in). */
export const WA_CHANGE_MAX_AGE_MS = 7 * 24 * 60 * 60 * 1000;

const KINDS = ["connected", "replaced", "disconnected"];

/** Where this phone keeps the `atUtc` of the change it last showed the account. */
export function waSeenKey(userId: string): string {
  return `nf.waSeen.${userId}`;
}

/** Whether `change` should be shown, given the `atUtc` this phone last showed (or null) and the time now. */
export function waChangeDue(change: WhatsAppLinkChange | null | undefined, seenAtUtc: string | null, nowMs: number): boolean {
  if (!change || !KINDS.includes(change.kind)) return false;
  const at = typeof change.atUtc === "string" ? Date.parse(change.atUtc) : NaN;
  if (Number.isNaN(at) || nowMs - at > WA_CHANGE_MAX_AGE_MS) return false;
  const seen = typeof seenAtUtc === "string" ? Date.parse(seenAtUtc) : NaN;
  return Number.isNaN(seen) || at > seen;
}

export interface WaChangeMessage {
  title: string;
  text: string;
  /** Whether it offers "Open WhatsApp". */
  open: boolean;
}

/** The popup's words. */
export function waChangeMessage(change: WhatsAppLinkChange): WaChangeMessage {
  const number = change.number || "your WhatsApp number";
  if (change.kind === "replaced") {
    return {
      title: "WhatsApp changed",
      text: `Your account now uses ${number} instead of ${change.previousNumber || "your old number"}.`,
      open: true,
    };
  }
  if (change.kind === "disconnected") {
    return {
      title: "WhatsApp disconnected",
      text: `${number} is no longer connected to your NoteFusion account. Send "link" to NoteFusion on WhatsApp to connect it again.`,
      open: false,
    };
  }
  return { title: "WhatsApp connected", text: `NoteFusion will answer ${number}. Send a voice note to try it.`, open: true };
}

/** The chat's address when it is a wa.me link, else null (nothing else is opened). */
export function waChatLink(url: string | null | undefined): string | null {
  return typeof url === "string" && /^https:\/\/wa\.me\/[0-9]+(\?\S*)?$/.test(url) ? url : null;
}
