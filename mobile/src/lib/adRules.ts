/**
 * When the phone shows an ad, and what a rewarded one is watched for. Pure (no React Native), so it is tested on its
 * own; `lib/ads` loads AdMob and `components/ads` draw it. The server decides who sees ads at all
 * (`subscription.showAds`, Ads/AppAds); the phone never shows one it was not told to.
 */

export interface AdAccount {
  /** The server's word (`SubscriptionDto.showAds`); undefined until billing has answered. */
  showAds?: boolean;
  bannerUnitId?: string | null;
  rewardedUnitId?: string | null;
}

/**
 * The banner under a running transcription: only while the server has the job (not during the upload, not a guest's
 * preview, not a job that wants Try again) and never with Data saver on.
 */
export function bannerUnit(
  account: AdAccount | null | undefined,
  at: { guest?: boolean; uploading?: boolean; failed?: boolean; dataSaver?: boolean },
): string | null {
  if (!account?.showAds || at.guest || at.uploading || at.failed || at.dataSaver) return null;
  const unit = account.bannerUnitId?.trim();
  return unit ? unit : null;
}

/** The tabs that carry the banner strip above the tab bar: never Record (a take) or Practice (marked takes). */
export const STRIP_BANNER_TABS: readonly string[] = ["Home", "Library", "Hymns"];

/**
 * The banner strip just above the tab bar on Home, Library and Hymns, for the free accounts the server shows ads to;
 * never with Data saver on. It sits in its own strip, so it covers nothing (AdMob's rule as much as ours).
 */
export function stripBannerUnit(account: AdAccount | null | undefined, at: { tab?: string | null; dataSaver?: boolean }): string | null {
  if (!account?.showAds || at.dataSaver || !at.tab || !STRIP_BANNER_TABS.includes(at.tab)) return null;
  const unit = account.bannerUnitId?.trim();
  return unit ? unit : null;
}

/**
 * The banner under the player on a hymn opened from the Hymns tab (the published hymn, never the person's own
 * transcription), for the free accounts the server shows ads to; never with Data saver on.
 */
export function hymnBannerUnit(account: AdAccount | null | undefined, at: { openedFrom?: string | null; dataSaver?: boolean }): string | null {
  if (!account?.showAds || at.dataSaver || at.openedFrom !== "hymn") return null;
  const unit = account.bannerUnitId?.trim();
  return unit ? unit : null;
}

/** "Watch an ad to play it" on a locked sheet: the rewarded unit, beside banner ads only. */
export function rewardedUnit(account: AdAccount | null | undefined, sheet: { locked: boolean }): string | null {
  if (!account?.showAds || !sheet.locked) return null;
  const unit = account.rewardedUnitId?.trim();
  return unit ? unit : null;
}

/**
 * What the ad is watched for, as AdMob hands it to the server (`customData`): the saved sheet when there is one, else
 * the job. The server unlocks both either way (Ads/RewardedAds).
 */
export function rewardTarget(ids: { savedId?: string | null; jobId?: string | null }): string | null {
  if (ids.savedId) return `sheet:${ids.savedId}`;
  if (ids.jobId) return `job:${ids.jobId}`;
  return null;
}

/** What the PDF's ad is watched for (`customData`). The server grants nothing for it: the phone makes the PDF itself. */
export const PDF_TARGET = "pdf";

/**
 * The ad before a PDF download, a hymn's or a transcription's: the rewarded unit, for the free accounts the server
 * shows ads to (so never Pro, a trial still running, or a guest). Null downloads the PDF as before.
 */
export function pdfAdUnit(account: AdAccount | null | undefined): string | null {
  if (!account?.showAds) return null;
  const unit = account.rewardedUnitId?.trim();
  return unit ? unit : null;
}

export const PDF_AD_BUTTON = "Download PDF · watch an ad";
export const PDF_AD_UNFINISHED = "Watch the ad to the end to download the PDF.";

/**
 * What the PDF's ad came to. Watched to its end, the PDF downloads; closed early, it does not, and the line says why.
 * When no ad could be shown (none ready, offline, a microphone recording) the PDF downloads all the same: that is
 * not the person's doing, and a sheet they cannot take away is worse than an ad not shown.
 */
export function pdfAfterAd(outcome: "earned" | "dismissed" | "failed" | "blocked"): { download: boolean; line: string | null } {
  return outcome === "dismissed" ? { download: false, line: PDF_AD_UNFINISHED } : { download: true, line: null };
}

/**
 * Whether a rewarded ad may show now: never while a microphone records anywhere in the app (any of the app's recorders,
 * `lib/micLive`, or Find the key listening), so its sound never goes into a take and it never covers one. A recorder
 * that throws when read has been released, and records nothing.
 */
export function adMayShow(recorders: Iterable<{ readonly isRecording: boolean }>, keyListening: boolean): boolean {
  if (keyListening) return false;
  for (const r of recorders) {
    try {
      if (r.isRecording) return false;
    } catch {
      // released
    }
  }
  return true;
}

/** AdMob tells the server a moment after the ad closes: the phone asks this often, this many times. */
export const REWARD_CHECK_EVERY_MS = 1500;
export const REWARD_CHECKS = 8;

export const REWARD_BUTTON = "Watch an ad to play it";
export const REWARD_OPENED = "Playback is open on this sheet.";
export const REWARD_NOT_YET = "We couldn't confirm the ad yet. Try again in a minute.";
export const REWARD_NO_AD = "No ad is ready right now. Try again later.";

/** What a fast-lane ad is watched for, as AdMob hands it to the server (`customData`). */
export const FAST_TARGET = "fast";

/** The account as the fast-lane offer reads it: the server's `Subscription`, or any part of it. */
export interface FastLaneAccount {
  isActive?: boolean;
  showAds?: boolean;
  adPracticeUnitId?: string | null;
  adFastLaneUnitId?: string | null;
  fastLaneAdsLeft?: number | null;
}

/**
 * "Watch an ad · fast lane" before a transcription is sent: its own unit, else the practice one, for a free account the server
 * shows ads to, while one of the day's three is left. Never for Pro, whose sends are in the fast lane already.
 */
export function fastLaneUnit(account: FastLaneAccount | null | undefined): string | null {
  if (!account?.showAds || account.isActive) return null;
  if (typeof account.fastLaneAdsLeft !== "number" || account.fastLaneAdsLeft <= 0) return null;
  const unit = account.adFastLaneUnitId?.trim() || account.adPracticeUnitId?.trim();
  return unit ? unit : null;
}

export function canWatchForFastLane(account: FastLaneAccount | null | undefined): boolean {
  return fastLaneUnit(account) !== null;
}

/** The server has the ad (its grant is counted) once the day's count falls below what it was before the ad. */
export function fastLaneConfirmed(before: number | null | undefined, after: number | null | undefined): boolean {
  return typeof before === "number" && typeof after === "number" && after < before;
}

/** How long a fast lane earned waits for a send (the server's `FastLaneAds.UsableFor`). */
export const FAST_LANE_WINDOW_MS = 10 * 60_000;

/** Whether a fast lane earned at `earnedAt` still waits for the next send. */
export function fastLaneArmed(earnedAt: number | null, now: number): boolean {
  return earnedAt !== null && now - earnedAt < FAST_LANE_WINDOW_MS;
}

export const FAST_LANE_BUTTON = "Watch an ad · fast lane";
export const FAST_LANE_READY = "Fast lane for your next send · 10 min";
export const FAST_LANE_NOT_YET = "We couldn't confirm the ad yet, so it may go in the usual lane.";

// ── Practice (hearts and doubled XP) ──────────────────────────────────────────

/** What a heart ad is watched for, as AdMob hands it to the server (`customData`). */
export const HEART_TARGET = "hearts";

/** What a double-XP ad is watched for: the practice session the take was recorded as. */
export function xpTarget(sessionId: string): string {
  return `xp:${sessionId}`;
}

/** The account as Practice's ads read it: the server's `Subscription`, or any part of it. */
export interface PracticeAdAccount {
  isActive?: boolean;
  showAds?: boolean;
  adPracticeUnitId?: string | null;
}

/** The hearts as Practice's ads read them (C# `HeartsDto`). */
export interface PracticeAdHearts {
  unlimited: boolean;
  heartAdsLeft: number;
  doubleXpAdsLeft: number;
}

/** Practice's rewarded unit (a heart back, a take's XP doubled): beside `showAds` only, never for Pro. */
export function practiceRewardUnit(account: PracticeAdAccount | null | undefined): string | null {
  if (!account?.showAds || account.isActive) return null;
  const unit = account.adPracticeUnitId?.trim();
  return unit ? unit : null;
}

/** "Watch an ad · +1 ♥" on the out-of-hearts card: the unit, while one of the day's heart ads is left. */
export function heartAdUnit(hearts: PracticeAdHearts | null | undefined, account: PracticeAdAccount | null | undefined): string | null {
  if (!hearts || hearts.unlimited || !(hearts.heartAdsLeft > 0)) return null;
  return practiceRewardUnit(account);
}

/** The mark a take needs before its XP may be doubled (the server's `PracticeRules.PassScore`). */
export const DOUBLE_XP_FROM = 80;

/**
 * "Watch an ad · double +N XP" under a take marked 80 or more (the server's `PassScore`): a free singer, the take's
 * session named, a unit given and one of the day's double-XP ads left.
 */
export function canDoubleXp(
  grade: { score: number; sessionId?: string | null; hearts?: PracticeAdHearts | null } | null | undefined,
  account: PracticeAdAccount | null | undefined,
): boolean {
  if (!grade || grade.score < DOUBLE_XP_FROM || !grade.sessionId) return false;
  const h = grade.hearts;
  if (!h || h.unlimited || !(h.doubleXpAdsLeft > 0)) return false;
  return practiceRewardUnit(account) !== null;
}


/**
 * The double-XP button: what the ad adds, the grade's `doubleXp` (the take's own XP, the server's `BaseXp`; never its
 * `xpGained`, which the day's cap holds and the quest chest adds to); with none (an older server), no number.
 */
export function doubleXpButton(doubleXp: number | null | undefined): string {
  return typeof doubleXp === "number" && doubleXp > 0 ? `Watch an ad · double +${doubleXp} XP` : "Watch an ad · double this take's XP";
}

/** The heart as text (U+FE0E: never Android's red emoji heart). */
export const HEART_BUTTON = "Watch an ad · +1 \u2665\uFE0E";
export const HEART_BACK = "A heart is back.";
export const XP_NOT_YET = "We couldn't confirm the ad yet. Your XP may take a minute.";

/**
 * Asks `check` every `everyMs`, at most `times` times, until it says yes: the server's word after a rewarded ad (AdMob
 * tells it a moment after the ad closes). A read that fails is a no.
 */
export async function pollUntil(
  check: () => Promise<boolean>,
  everyMs: number = REWARD_CHECK_EVERY_MS,
  times: number = REWARD_CHECKS,
): Promise<boolean> {
  for (let i = 0; i < times; i++) {
    await new Promise((r) => setTimeout(r, everyMs));
    if (await check().catch(() => false)) return true;
  }
  return false;
}

/** After the quick checks, AdMob's callback can still be on its way: asked this often, this many times more. */
export const REWARD_SLOW_EVERY_MS = 5000;
export const REWARD_SLOW_CHECKS = 10;

/**
 * The wait for the server's word after a rewarded ad: the quick checks (8 × 1.5 s), then the slow ones (10 × 5 s), about a
 * minute in all, as AdMob's signed callback is sometimes far behind the ad closing. True the moment `check` says yes.
 */
export async function rewardWait(
  check: () => Promise<boolean>,
  quick: { everyMs: number; times: number } = { everyMs: REWARD_CHECK_EVERY_MS, times: REWARD_CHECKS },
  slow: { everyMs: number; times: number } = { everyMs: REWARD_SLOW_EVERY_MS, times: REWARD_SLOW_CHECKS },
): Promise<boolean> {
  return (await pollUntil(check, quick.everyMs, quick.times)) || pollUntil(check, slow.everyMs, slow.times);
}

/** The heart ad is counted once the hearts are more than they were just before it. */
export function heartsRose(before: number | null | undefined, after: { hearts: number } | null | undefined): boolean {
  return typeof before === "number" && !!after && after.hearts > before;
}

/** The double-XP ad is counted once the singer's XP is more than it was just before it. */
export function xpRose(before: number | null | undefined, after: number | null | undefined): boolean {
  return typeof before === "number" && typeof after === "number" && after > before;
}

/** One quiet line for a practice ad that gave nothing (never a dialog); null when there is nothing to say. */
export function practiceAdLine(outcome: "earned" | "dismissed" | "failed" | "blocked"): string | null {
  if (outcome === "failed") return REWARD_NO_AD;
  if (outcome === "blocked") return "An ad can't play while the microphone is on.";
  return null;
}

export function xpDoubledLine(xp: number | null | undefined): string {
  return typeof xp === "number" && xp > 0 ? `XP doubled: +${xp} XP` : "Your XP is doubled.";
}

// ── Admin › Ad check ──────────────────────────────────────────────────────────

/**
 * What an AdMob load error means, in plain words, for Admin's Ad check: the error's `code`
 * (`googleMobileAds/error-code-no-fill`) or its bare reason (`no-fill`).
 */
export function adErrorLine(code: string | null | undefined): string {
  const reason = (code ?? "").replace(/^googleMobileAds\//, "").replace(/^error-code-/, "");
  switch (reason) {
    case "no-fill":
    case "mediation-no-fill":
      return "Google had no ad to give this unit (no fill). Usual for a new app or unit, or while AdMob still reviews the app or limits its ads.";
    case "invalid-request":
      return "Google refused the request: the unit ID is wrong, or it belongs to another app.";
    case "app-id-missing":
      return "This build has no AdMob app ID.";
    case "network-error":
      return "Google could not be reached from this phone.";
    case "internal-error":
      return "Google's side failed; try again in a minute.";
    default:
      return reason ? `It did not load (${reason}).` : "It did not load.";
  }
}

/**
 * The native ad in a list (the Library's sheets, the Hymns tab's A to Z), for the free accounts the server shows ads
 * to: the native unit only (no fallback: a banner unit cannot serve a native ad), never with Data saver on, never while
 * the list is searched or picked from.
 */
export function nativeAdUnit(
  account: { showAds?: boolean; nativeUnitId?: string | null } | null | undefined,
  at: { dataSaver?: boolean; searching?: boolean; selecting?: boolean },
): string | null {
  if (!account?.showAds || at.dataSaver || at.searching || at.selecting) return null;
  const unit = account.nativeUnitId?.trim();
  return unit ? unit : null;
}

/** The Library's native ad sits under its third sheet. */
export const NATIVE_AD_AFTER = 3;

/**
 * The row a list's native ad sits under: the `after`-th (the last when there are fewer), none in an empty list, so an
 * ad is never all a new account's Library holds.
 */
export function nativeAdAfter(ids: readonly string[], after = NATIVE_AD_AFTER): string | null {
  if (ids.length === 0) return null;
  return ids[Math.min(after, ids.length) - 1] ?? null;
}

/** Whether this app session has asked for its one collapsible banner yet (`collapsibleOnce`). */
let collapsibleAsked = false;

/**
 * True the first time it is asked in this app session, then false: the tab strip's banner opens large over the screen
 * once a session, not on every return to Home, Library or Hymns.
 */
export function collapsibleOnce(): boolean {
  if (collapsibleAsked) return false;
  collapsibleAsked = true;
  return true;
}

// ─── The rewarded interstitial ──────────────────────────────────────────────

/** The account as the rewarded interstitial reads it: the server's `Subscription`, or any part of it. */
export interface InterstitialAccount {
  isActive?: boolean;
  showAds?: boolean;
  adRewardedInterstitialUnitId?: string | null;
  fastLaneAdsLeft?: number | null;
}

/**
 * The rewarded interstitial: shown at a break (never mid-task) after its intro's countdown, which names the prize and
 * lets the singer skip it. For a free account the server shows ads to; never for Pro.
 */
export function interstitialUnit(account: InterstitialAccount | null | undefined): string | null {
  if (!account?.showAds || account.isActive) return null;
  const unit = account.adRewardedInterstitialUnitId?.trim();
  return unit ? unit : null;
}

/** Seconds the intro counts down before the ad plays (AdMob's rule: a rewarded interstitial is announced, and skippable). */
export const INTRO_SECONDS = 5;

/** Practice's break offers it at most once in this many marked takes. */
export const BREAK_EVERY_TAKES = 3;

/**
 * What Practice's break would win, after a marked take, on its way to the next drill: a heart back while one is missing
 * (and a heart ad is left), else that take's XP doubled when it was marked 80 or more and its XP was not doubled yet;
 * none otherwise, or within `BREAK_EVERY_TAKES` takes of the last offer.
 */
export function breakPrize(
  take: {
    score: number;
    sessionId?: string | null;
    doubleXp?: number | null;
    hearts?: (PracticeAdHearts & { hearts: number; max: number }) | null;
  } | null | undefined,
  takesSinceOffer: number,
  doubled: ReadonlySet<string>,
): { target: string; kind: "hearts" | "xp" } | null {
  if (!take || takesSinceOffer < BREAK_EVERY_TAKES) return null;
  const h = take.hearts;
  if (!h || h.unlimited) return null;
  if (h.hearts < h.max && h.heartAdsLeft > 0) return { target: HEART_TARGET, kind: "hearts" };
  if (take.score >= DOUBLE_XP_FROM && take.sessionId && !doubled.has(take.sessionId) && h.doubleXpAdsLeft > 0 && (take.doubleXp ?? 0) > 0)
    return { target: xpTarget(take.sessionId), kind: "xp" };
  return null;
}

/** The fast lane for a job already waiting: `lane:<jobId>` (the server's `RewardedAds.LaneKind`). */
export function laneTarget(jobId: string): string {
  return `lane:${jobId}`;
}

/** How long a job has waited in line before its fast lane is offered: never the moment it is sent. */
export const LANE_OFFER_AFTER_MS = 4000;

/**
 * Whether a job waiting in line may be offered the fast lane: queued behind at least one other, not sent in the fast lane
 * already, not a guest's preview, one of the day's fast lanes left, and not offered for this job before.
 */
export function laneOfferDue(job: {
  stage?: string | null;
  queuePosition?: number | null;
  inFastLane: boolean;
  guest: boolean;
  offered: boolean;
  adsLeft?: number | null;
}): boolean {
  return (
    job.stage === "queued" &&
    (job.queuePosition ?? 0) >= 1 &&
    !job.inFastLane &&
    !job.guest &&
    !job.offered &&
    typeof job.adsLeft === "number" &&
    job.adsLeft > 0
  );
}

/** The intro's words: what the ad wins, then the countdown. */
export function introWords(prize: "hearts" | "xp" | "lane", extra?: { xp?: number | null; place?: number | null }): {
  title: string;
  body: string;
} {
  switch (prize) {
    case "hearts":
      return { title: "Get a heart back", body: "Watch a short ad and a heart comes back." };
    case "xp":
      return {
        title: extra?.xp ? `Double your +${extra.xp} XP` : "Double this take's XP",
        body: "Watch a short ad and this take's XP counts twice.",
      };
    case "lane": {
      const ahead = extra?.place ?? 0;
      return {
        title: "Jump the queue",
        body:
          ahead > 0
            ? `${ahead === 1 ? "One take is" : `${ahead} takes are`} ahead of yours. Watch a short ad and yours goes in the fast lane.`
            : "Watch a short ad and your take goes in the fast lane.",
      };
    }
  }
}

/** The countdown line: "Ad starts in 5". */
export function introCountdown(seconds: number): string {
  return `Ad starts in ${Math.max(0, Math.ceil(seconds))}`;
}

export const LANE_MOVED = "Moved to the fast lane.";
export const LANE_NOT_YET = "We couldn't confirm the ad yet, so your take may stay in the usual lane.";
