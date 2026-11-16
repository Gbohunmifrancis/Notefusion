/**
 * The support chat's words, as the website's chat shows them (a mirror of `web-site/assets/support.js` `linkParts` and
 * `lastSeen`, same cases in `chatText.test.ts`): web addresses as links, and the team's "online" or "last seen".
 */

export interface TextPart {
  text: string;
  /** Set for a link: an http(s) address, checked. */
  href?: string;
}

/**
 * A message's words as runs of text and links: every http(s) address (or one starting www.), the punctuation that ends a
 * sentence left outside it. Anything else (javascript:, data:, a mail address) stays text.
 */
export function linkParts(input: string | null | undefined): TextPart[] {
  const parts: TextPart[] = [];
  const text = String(input ?? '');
  const re = /\b(?:https?:\/\/|www\.)[^\s<>"'`]+/gi;
  let at = 0;
  let m: RegExpExecArray | null;
  while ((m = re.exec(text))) {
    const raw = trimLinkEnd(m[0]);
    const href = /^www\./i.test(raw) ? `https://${raw}` : raw;
    if (!isWebAddress(href)) continue;
    if (m.index > at) parts.push({ text: text.slice(at, m.index) });
    parts.push({ text: raw, href });
    at = m.index + raw.length;
    re.lastIndex = at;
  }
  if (at < text.length || parts.length === 0) parts.push({ text: text.slice(at) });
  return parts;
}

/** An http(s) address with a host: the only kind the chat opens. (React Native's URL is partial, so this is read by hand.) */
export function isWebAddress(href: string): boolean {
  return /^https?:\/\/[^\s/?#:@]+(?::\d+)?(?:[/?#][^\s]*)?$/i.test(href);
}

/** An address without the punctuation after it: a full stop, a comma, a quote, or a ")" it did not open itself. */
function trimLinkEnd(input: string): string {
  let raw = input;
  for (;;) {
    const last = raw.charAt(raw.length - 1);
    if (/[.,;:!?'"\]}>]/.test(last)) raw = raw.slice(0, -1);
    else if (last === ')' && (raw.match(/\)/g) ?? []).length > (raw.match(/\(/g) ?? []).length) raw = raw.slice(0, -1);
    else return raw;
  }
}

/**
 * "Online", or when the team was last seen ("Last seen 5 min ago", "… today at 14:05", "… yesterday at 09:10", "… on Mon",
 * "… on 3 Nov"); null when never.
 */
export function lastSeen(online: boolean | undefined, iso: string | null | undefined, now: Date = new Date()): string | null {
  if (online) return 'Online';
  if (!iso) return null;
  const d = new Date(iso);
  const mins = Math.max(0, Math.floor((now.getTime() - d.getTime()) / 60_000));
  if (mins < 1) return 'Last seen just now';
  if (mins < 60) return `Last seen ${mins} min ago`;
  const hm = `${String(d.getHours()).padStart(2, '0')}:${String(d.getMinutes()).padStart(2, '0')}`;
  const day = new Date(now.getFullYear(), now.getMonth(), now.getDate());
  const then = new Date(d.getFullYear(), d.getMonth(), d.getDate());
  const days = Math.round((day.getTime() - then.getTime()) / 86_400_000);
  if (days === 0) return `Last seen today at ${hm}`;
  if (days === 1) return `Last seen yesterday at ${hm}`;
  if (days < 7) return `Last seen on ${d.toLocaleDateString(undefined, { weekday: 'short' })}`;
  return `Last seen on ${d.toLocaleDateString(undefined, { day: 'numeric', month: 'short' })}`;
}
