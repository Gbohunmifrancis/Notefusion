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

/** AdMob tells the server a moment after the ad closes: the phone asks this often, this many times. */
export const REWARD_CHECK_EVERY_MS = 1500;
export const REWARD_CHECKS = 8;

export const REWARD_BUTTON = "Watch an ad to play it";
export const REWARD_OPENED = "Playback is open on this sheet.";
export const REWARD_NOT_YET = "We couldn't confirm the ad yet. Try again in a minute.";
export const REWARD_NO_AD = "No ad is ready right now. Try again later.";
