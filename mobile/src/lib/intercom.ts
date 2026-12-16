/**
 * Intercom's Messenger, the phone's support chat (Android; @intercom/intercom-react-native, the SDK started natively by
 * its Expo plugin in MainApplication). The rules are `lib/intercomRules` (tested); this carries them out:
 *
 * - `followIntercomSession(person)` from the auth provider whenever the session changes: signed out, an unidentified
 *   visitor; signed in, `setUserJwt` with the token the server signed for this account and then
 *   `loginUserWithUserAttributes({ userId, email })`, with a JWT provider so Intercom asks the server for a fresh token
 *   itself before the hour runs out; signed out again, `logout` and a visitor once more. With no token from the server
 *   the person stays a visitor. The token is never logged or kept anywhere but in Intercom.
 * - `followIntercomRoute(route)` from the navigator: the launcher is VISIBLE where `launcherShownOn` says, GONE elsewhere.
 * - `openMessenger()`: every "Chat with us", and a pushed support answer from an older server.
 *
 * Loaded lazily and inside a try, as AdMob is: a build without the native module (an older store build, Expo Go, iOS,
 * which has no Intercom key) opens the website's chat instead and does nothing else.
 */
import { AppState, Linking, PixelRatio, Platform } from "react-native";
import { intercomApi } from "../api/endpoints";
import { launcherShownOn, intercomPlan, usableJwt, type IntercomPerson } from "./intercomRules";

type Sdk = typeof import("@intercom/intercom-react-native").default;

/** Where a build without the Messenger sends "Chat with us": the website's own Intercom chat. */
const WEB_CHAT = "https://notefusion.studio/app?support=1";

let sdk: Sdk | null | undefined;

function intercom(): Sdk | null {
  if (sdk !== undefined) return sdk;
  sdk = null;
  if (Platform.OS !== "android") return sdk;
  try {
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    const { NativeModules, TurboModuleRegistry } = require("react-native") as typeof import("react-native");
    let native = false;
    try {
      native = TurboModuleRegistry.get("IntercomModule") != null;
    } catch {
      native = false;
    }
    if (!native && !NativeModules.IntercomModule) return sdk;
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    sdk = (require("@intercom/intercom-react-native") as typeof import("@intercom/intercom-react-native")).default;
  } catch {
    sdk = null;
  }
  return sdk;
}

/** Whether this build carries the Messenger. */
export function intercomInstalled(): boolean {
  return intercom() !== null;
}

// ── The session ────────────────────────────────────────────────────────────────────────────────────────────────────

/** Steps run one at a time, in order: a sign-out never overtakes the sign-in before it. */
let queue: Promise<void> = Promise.resolve();
/** The session last asked for (undefined until the auth provider has said). */
let wanted: IntercomPerson | null | undefined;
/** The account Intercom was last told, when identified (null: a visitor, or not yet). */
let identifiedAs: string | null = null;
let foregroundWatch = false;
/** The last ask for a token went unanswered (offline, a server error): asked again when the app comes to the front. */
let askFailed = false;

/** The server's token for the signed-in account, or null (none, unanswered, or signed out meanwhile). */
async function fetchJwt(): Promise<string | null> {
  if (!wanted) return null;
  try {
    const jwt = usableJwt(await intercomApi.identity(), Date.now());
    askFailed = false;
    return jwt;
  } catch {
    askFailed = true;
    return null;
  }
}

async function readNow(ic: Sdk): Promise<{ loggedIn: boolean; userId: string | null }> {
  const loggedIn = await ic.isUserLoggedIn().catch(() => false);
  if (!loggedIn) return { loggedIn, userId: null };
  const attrs = await ic.fetchLoggedInUserAttributes().catch(() => null);
  const userId = typeof attrs?.userId === "string" && attrs.userId ? attrs.userId : null;
  return { loggedIn, userId };
}

async function logout(ic: Sdk): Promise<void> {
  await ic.removeUserJwtProvider().catch(() => undefined);
  await ic.logout().catch(() => undefined);
  identifiedAs = null;
}

async function apply(person: IntercomPerson | null): Promise<void> {
  const ic = intercom();
  if (!ic) return;
  const jwt = person ? await fetchJwt() : null;
  if (person !== wanted) return; // the session changed while the token was on its way: the next step has it
  const plan = intercomPlan(await readNow(ic), person, jwt);
  for (const step of plan) {
    if (step === "logout") await logout(ic);
    else if (step === "unidentified") await ic.loginUnidentifiedUser().catch(() => undefined);
    else if (step === "jwt" && jwt) await ic.setUserJwt(jwt).catch(() => undefined);
    else if (step === "identify" && person && jwt) await identify(ic, person, jwt);
  }
  if (person && jwt) {
    if (plan.length === 1 && plan[0] === "jwt") identifiedAs = person.id;
    // Intercom asks for a fresh token itself when this one is about to run out, or was refused for it.
    if (identifiedAs === person.id) await ic.setUserJwtProvider(fetchJwt).catch(() => undefined);
  }
}

async function identify(ic: Sdk, person: IntercomPerson, jwt: string): Promise<void> {
  const attributes = { userId: person.id, email: person.email };
  try {
    await ic.loginUserWithUserAttributes(attributes);
    identifiedAs = person.id;
  } catch {
    // A visitor Intercom would not turn into the account: start afresh as the account.
    try {
      await ic.logout();
      await ic.setUserJwt(jwt);
      await ic.loginUserWithUserAttributes(attributes);
      identifiedAs = person.id;
    } catch {
      identifiedAs = null;
      await ic.loginUnidentifiedUser().catch(() => undefined);
    }
  }
}

/**
 * Makes Intercom follow the app's session: `person` is the signed-in account, null when signed out. The first call
 * is the app's start (the launcher made VISIBLE, then kept to `followIntercomRoute`'s rule).
 */
export function followIntercomSession(person: IntercomPerson | null): void {
  const ic = intercom();
  if (!ic) return;
  if (wanted === undefined) void ic.setLauncherVisibility(launcherVisible ? "VISIBLE" : "GONE").catch(() => undefined);
  if (wanted !== undefined && sameAs(wanted, person)) return;
  wanted = person;
  queue = queue.then(() => apply(person)).catch(() => undefined);
  if (!foregroundWatch) {
    foregroundWatch = true;
    // A sign-in whose token could not be had (offline) is identified when the app next comes back to the front.
    AppState.addEventListener("change", (state) => {
      if (state !== "active" || !wanted || !askFailed || identifiedAs === wanted.id) return;
      const again = wanted;
      queue = queue.then(() => apply(again)).catch(() => undefined);
    });
  }
}

function sameAs(a: IntercomPerson | null, b: IntercomPerson | null): boolean {
  return a === b || (a !== null && b !== null && a.id === b.id && a.email === b.email);
}

// ── The launcher ───────────────────────────────────────────────────────────────────────────────────────────────────

/** VISIBLE until the navigator has said where the app is (the owner's start), then `launcherShownOn`. */
let launcherVisible = true;
let currentRoute: string | null = null;
/** How far above the screen's bottom a route keeps the launcher (dp), for Home's tab bar and banner strip. */
const launcherRoom = new Map<string, number>();
let paddingNow = -1;

function applyLauncher(): void {
  const ic = intercom();
  if (!ic) return;
  const visible = launcherShownOn(currentRoute);
  const room = (currentRoute && launcherRoom.get(currentRoute)) || 0;
  // Android's setBottomPadding is in pixels.
  const padding = Platform.OS === "android" ? PixelRatio.getPixelSizeForLayoutSize(room) : room;
  if (visible && padding !== paddingNow) {
    paddingNow = padding;
    void ic.setBottomPadding(padding).catch(() => undefined);
  }
  if (visible !== launcherVisible) {
    launcherVisible = visible;
    void ic.setLauncherVisibility(visible ? "VISIBLE" : "GONE").catch(() => undefined);
  }
}

/** The navigator's focused route changed: the launcher shows or hides for it. */
export function followIntercomRoute(route: string | null | undefined): void {
  currentRoute = route ?? null;
  applyLauncher();
}

/** `route` keeps the launcher `dp` above the bottom of the screen (Home: over the tab bar and the banner strip). */
export function setLauncherRoom(route: string, dp: number): void {
  const rounded = Math.max(0, Math.round(dp));
  if (launcherRoom.get(route) === rounded) return;
  launcherRoom.set(route, rounded);
  if (route === currentRoute) applyLauncher();
}

// ── Opening it ─────────────────────────────────────────────────────────────────────────────────────────────────────

/** Opens the Messenger: every "Chat with us". A build without it opens the website's chat in the browser. */
export function openMessenger(): void {
  const ic = intercom();
  if (ic) {
    void ic.present().catch(() => void Linking.openURL(WEB_CHAT).catch(() => undefined));
    return;
  }
  void Linking.openURL(WEB_CHAT).catch(() => undefined);
}
