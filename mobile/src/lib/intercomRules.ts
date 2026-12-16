/**
 * The rules for Intercom's Messenger on the phone (tests: intercomRules.test.ts); `lib/intercom` carries them out.
 *
 * Who Intercom thinks is chatting follows the app's session: signed out, an unidentified visitor; signed in, the
 * account, but only with a token the server signed for it (`GET /api/support/intercom?platform=android`, HS256 with
 * the server's secret, an hour). Without one the person stays a visitor: the Messenger's security would refuse an
 * identified login with no token, and an id typed in by an app must never be enough to read someone's conversations.
 */

/** The account the app is signed in as, as Intercom is told it. */
export type IntercomPerson = { id: string; email: string };

/** What Intercom holds now: logged in at all (a visitor counts), and the account id when it is an identified user. */
export type IntercomNow = { loggedIn: boolean; userId: string | null };

/**
 * One step towards the wanted session: `logout` (and forget the token provider), `unidentified` (a visitor), `jwt`
 * (hand over the signed token, always before `identify`), `identify` (`loginUserWithUserAttributes({ userId, email })`).
 */
export type IntercomAction = "logout" | "unidentified" | "jwt" | "identify";

/**
 * The steps that take Intercom from `now` to `want` (null: signed out), given the token the server answered (null: none).
 * A visitor who signs in is identified straight away (Intercom keeps the visitor's conversation); someone else's
 * identified session is logged out first; nothing at all is done when Intercom already is what is wanted, except handing
 * over a fresh token.
 */
export function intercomPlan(now: IntercomNow, want: IntercomPerson | null, jwt: string | null): IntercomAction[] {
  if (want && jwt) {
    if (now.userId === want.id) return ["jwt"];
    if (now.userId) return ["logout", "jwt", "identify"];
    return ["jwt", "identify"];
  }
  // Signed out, or signed in with no token to prove it.
  if (now.userId && now.userId !== want?.id) return ["logout", "unidentified"];
  if (now.userId) return []; // already this account; the server simply has no secret right now
  return now.loggedIn ? [] : ["unidentified"];
}

/** The server's answer as a token to hand Intercom, or null: no token, not a JWT's shape, or already run out. */
export function usableJwt(answer: { jwt?: unknown; expiresAtUtc?: unknown } | null | undefined, nowMs: number): string | null {
  const jwt = answer?.jwt;
  if (typeof jwt !== "string" || jwt.split(".").length !== 3 || jwt.trim() !== jwt) return null;
  if (typeof answer?.expiresAtUtc === "string") {
    const at = Date.parse(answer.expiresAtUtc.endsWith("Z") ? answer.expiresAtUtc : `${answer.expiresAtUtc}Z`);
    if (Number.isFinite(at) && at <= nowMs) return null;
  }
  return jwt;
}

/**
 * Where Intercom's launcher (its round button, bottom right) shows. It is made VISIBLE at start, then kept off every
 * screen where it would sit over the app's own controls: the tab bar's Record cell and the Library's selection bar and
 * Hymns' letter rail, a recording, the Result's player dock, a practice game, Notes' message box, a checkout, sign-in
 * and Admin. So it stands on Home, in the place the old support bubble had above the tab bar (Home lifts it there,
 * `setLauncherRoom`), and on Profile and Help, which end in plain rows. Everywhere else "Chat with us" opens the
 * Messenger itself.
 */
export const LAUNCHER_ROUTES = ["Home", "Profile", "Help"] as const;

export function launcherShownOn(route: string | null | undefined): boolean {
  return typeof route === "string" && (LAUNCHER_ROUTES as readonly string[]).includes(route);
}
