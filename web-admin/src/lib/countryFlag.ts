/**
 * A country's flag as the emoji its two-letter ISO code spells in regional indicator letters ("NG" → 🇳🇬). Anything that
 * is not two letters ("Other", null) has none. The phone and Mac draw the flag; Windows draws the two letters instead.
 */
export function countryFlag(code: string | null | undefined): string {
  if (!code || !/^[A-Za-z]{2}$/.test(code)) return "";
  return String.fromCodePoint(...[...code.toUpperCase()].map((c) => 0x1f1e6 + c.charCodeAt(0) - 65));
}

/** The code with its flag before it, "🇳🇬 NG"; the code alone when it has no flag. */
export function withFlag(code: string): string {
  const flag = countryFlag(code);
  return flag ? `${flag} ${code.toUpperCase()}` : code;
}
