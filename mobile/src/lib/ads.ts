/**
 * AdMob on the phone (board ads; `lib/adRules` decides when). Loaded only here, inside a try: a store build without the
 * native module never crashes for it, it just shows no ad. Before the first ad the phone asks Google's consent message
 * where the law wants one (the EEA, the UK, Switzerland; AdMob's Privacy & messaging), then starts the SDK, once a
 * launch; until both have happened, and wherever consent says no, no ad is requested.
 */
import { logAppEvent } from "./appEvents";
import { micRecording } from "./micLive";

type Sdk = typeof import("react-native-google-mobile-ads");

let sdk: Sdk | null | undefined;

/** The AdMob module, or null in a build without it. */
export function adsSdk(): Sdk | null {
  if (sdk !== undefined) return sdk;
  try {
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    sdk = require("react-native-google-mobile-ads") as Sdk;
  } catch {
    sdk = null;
  }
  return sdk;
}

/** Whether this build carries AdMob at all: a build without it never offers a rewarded ad it cannot play. */
export function adsInstalled(): boolean {
  return adsSdk() !== null;
}

let ready: Promise<boolean> | null = null;

/** Consent asked (where needed) and the SDK started: true when an ad may be requested now. */
export function adsReady(): Promise<boolean> {
  if (!ready) {
    ready = start().then((ok) => {
      if (!ok) ready = null; // a refusal or a failure is asked again on the next screen that wants an ad
      return ok;
    });
  }
  return ready;
}

async function start(): Promise<boolean> {
  const s = adsSdk();
  if (!s) return false;
  try {
    const consent = await s.AdsConsent.gatherConsent();
    if (!consent.canRequestAds) return false;
  } catch {
    // The message could not be shown (offline, none set up): ads only if an earlier answer allows them.
    try {
      if (!(await s.AdsConsent.getConsentInfo()).canRequestAds) return false;
    } catch {
      return false;
    }
  }
  try {
    await s.default().initialize();
    return true;
  } catch {
    return false;
  }
}

/** `blocked`: a microphone was recording (`lib/micLive`), so no ad was loaded or shown; nothing to say about it. */
export type RewardOutcome = "earned" | "dismissed" | "failed" | "blocked";

/** How long the ad may take to load before the phone says none is ready. Never once it is showing. */
const LOAD_TIMEOUT_MS = 20_000;

/**
 * Shows a rewarded ad: `earned` when it was watched to its end (AdMob then tells the server, signed, with this account
 * and `customData`, and the server grants what it names), `dismissed` when closed before, `failed` when none could be
 * loaded or shown, `blocked` when a microphone in the app was recording.
 */
export async function watchRewardedAd(
  unitId: string,
  userId: string,
  customData: string,
  format: "rewarded" | "rewarded_interstitial" = "rewarded",
): Promise<RewardOutcome> {
  // Never over a take, nor into one: asked before the ad loads and again the moment it would show.
  if (micRecording()) return "blocked";
  const s = adsSdk();
  if (!s || !(await adsReady())) return "failed";
  return new Promise<RewardOutcome>((resolve) => {
    // A rewarded interstitial (shown at a break after its intro, `components/ads/AdIntro`) is loaded, earned and
    // verified as a rewarded ad is; only its format differs.
    let ad: ReturnType<Sdk["RewardedAd"]["createForAdRequest"]> | ReturnType<Sdk["RewardedInterstitialAd"]["createForAdRequest"]>;
    try {
      const options = { serverSideVerificationOptions: { userId, customData } };
      ad = format === "rewarded_interstitial"
        ? s.RewardedInterstitialAd.createForAdRequest(unitId, options)
        : s.RewardedAd.createForAdRequest(unitId, options);
    } catch {
      resolve("failed");
      return;
    }
    let earned = false;
    let settled = false;
    const unsubscribe: (() => void)[] = [];
    const done = (outcome: RewardOutcome) => {
      if (settled) return;
      settled = true;
      clearTimeout(timer);
      unsubscribe.forEach((u) => u());
      resolve(outcome);
    };
    const timer = setTimeout(() => done("failed"), LOAD_TIMEOUT_MS);
    unsubscribe.push(
      ad.addAdEventListener(s.RewardedAdEventType.LOADED, () => {
        clearTimeout(timer);
        if (micRecording()) {
          done("blocked");
          return;
        }
        ad.show().catch(() => done("failed"));
      }),
      ad.addAdEventListener(s.RewardedAdEventType.EARNED_REWARD, () => {
        earned = true;
      }),
      ad.addAdEventListener(s.AdEventType.OPENED, () => logAppEvent("ad_impression", { format })),
      ad.addAdEventListener(s.AdEventType.CLOSED, () => done(earned ? "earned" : "dismissed")),
      ad.addAdEventListener(s.AdEventType.ERROR, () => done("failed")),
    );
    try {
      ad.load();
    } catch {
      done("failed");
    }
  });
}
