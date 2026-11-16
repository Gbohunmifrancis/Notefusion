import { isWebAddress, lastSeen, linkParts } from './chatText';

describe('linkParts: web addresses in a support message', () => {
  it('makes links of them, the punctuation after one left outside', () => {
    expect(linkParts('See https://notefusion.studio/app.')).toEqual([
      { text: 'See ' }, { text: 'https://notefusion.studio/app', href: 'https://notefusion.studio/app' }, { text: '.' },
    ]);
    expect(linkParts('(www.youtube.com/watch?v=abc), thanks')).toEqual([
      { text: '(' }, { text: 'www.youtube.com/watch?v=abc', href: 'https://www.youtube.com/watch?v=abc' }, { text: '), thanks' },
    ]);
    expect(linkParts('https://en.wikipedia.org/wiki/Doh_(music)!').map((p) => p.text)).toEqual(['https://en.wikipedia.org/wiki/Doh_(music)', '!']);
  });

  it('leaves anything that is not http or https as words', () => {
    for (const text of ['javascript:alert(1)', 'data:text/html,<script>alert(1)</script>', 'mail hello@notefusion.studio', 'ftp://x.com/a', 'https://']) {
      expect(linkParts(text).every((p) => !p.href)).toBe(true);
      expect(linkParts(text).map((p) => p.text).join('')).toBe(text);
    }
    expect(isWebAddress('https://user@evil.com')).toBe(false);
  });
});

describe('lastSeen: the team in the chat header', () => {
  const now = new Date(2026, 10, 16, 15, 0);
  it('says online, or when they were last seen', () => {
    expect(lastSeen(true, null, now)).toBe('Online');
    expect(lastSeen(false, null, now)).toBeNull();
    expect(lastSeen(false, new Date(2026, 10, 16, 14, 59, 40).toISOString(), now)).toBe('Last seen just now');
    expect(lastSeen(false, new Date(2026, 10, 16, 14, 48).toISOString(), now)).toBe('Last seen 12 min ago');
    expect(lastSeen(false, new Date(2026, 10, 16, 9, 5).toISOString(), now)).toBe('Last seen today at 09:05');
    expect(lastSeen(false, new Date(2026, 10, 15, 22, 30).toISOString(), now)).toBe('Last seen yesterday at 22:30');
  });
});
