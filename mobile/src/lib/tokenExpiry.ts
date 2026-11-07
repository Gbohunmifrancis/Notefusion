/**
 * Seconds until an access token (a JWT) expires, read from its `exp` claim; null when it cannot be read. The token is
 * not checked here (the server does that): this only tells the phone a refresh is due before it uploads a take, so a
 * recording never goes up once with a stale token, gets a 401, and goes up again.
 */
export function secondsLeft(token: string | null | undefined, nowMs: number): number | null {
  const payload = token?.split(".")[1];
  if (!payload) return null;
  try {
    const base64 = payload.replace(/-/g, "+").replace(/_/g, "/").padEnd(Math.ceil(payload.length / 4) * 4, "=");
    const exp = (JSON.parse(atob(base64)) as { exp?: unknown }).exp;
    return typeof exp === "number" ? exp - nowMs / 1000 : null;
  } catch {
    return null;
  }
}
