import { useCallback, useEffect, useRef, useState } from "react";
import { billingApi } from "../api/endpoints";
import { logAppEvent } from "./appEvents";
import {
  FAST_LANE_NOT_YET,
  FAST_LANE_WINDOW_MS,
  FAST_TARGET,
  REWARD_CHECKS,
  REWARD_CHECK_EVERY_MS,
  REWARD_NO_AD,
  fastLaneArmed,
  fastLaneConfirmed,
  fastLaneUnit,
} from "./adRules";
import { watchRewardedAd } from "./ads";
import { useAuth } from "./auth";
import { useSubscription } from "./subscription";
import { showToast } from "./toast";

/**
 * What came of "Watch an ad · fast lane": `confirmed` once the server counts the grant (the next send within ten minutes
 * goes in the fast lane), `unconfirmed` when the ad was watched but the server had not said so after the checks, `none`
 * when it was closed early, none could be shown, a microphone was recording, or none is offered.
 */
export type FastLaneOutcome = "confirmed" | "unconfirmed" | "none";

export interface FastLaneAd {
  /** The rewarded unit while the offer stands (lib/adRules `fastLaneUnit`), else null. */
  unit: string | null;
  /**
   * From the tap until the ad has closed (the count read first, the ad loading, then on screen): the screen holds
   * recording and picking meanwhile, so no take starts under it. Not the checks after it, during which recording is free.
   */
  showing: boolean;
  /** `showing`, read at the moment it is asked (for handlers made before the last render). */
  isShowing: () => boolean;
  /** From the tap until the server's word, or the last check. */
  watching: boolean;
  /** Earned, counted, and waiting for the next send (ten minutes from the ad's end). */
  armed: boolean;
  /** One quiet line after an ad the server had not counted yet; null otherwise. */
  note: string | null;
  watch: () => Promise<FastLaneOutcome>;
  /** For a send: whether it goes with the fast lane earned, which it then spends on this phone's side. */
  takeArmed: () => boolean;
}

/**
 * The fast-lane ad (lib/adRules `fastLaneUnit`): offered to a free account the server shows ads to, never forced. Watched
 * to its end, AdMob tells the server (signed, `customData` `fast`), and the phone re-reads the subscription until its
 * `fastLaneAdsLeft` falls below what it was just before the ad, as the sheet unlock re-reads the sheet.
 */
export function useFastLaneAd(): FastLaneAd {
  const { user } = useAuth();
  const { subscription, refresh } = useSubscription();
  const unit = fastLaneUnit(subscription);
  const [showing, setShowing] = useState(false);
  const showingRef = useRef(false);
  const [watching, setWatching] = useState(false);
  const [earnedAt, setEarnedAt] = useState<number | null>(null);
  const earnedAtRef = useRef<number | null>(null);
  earnedAtRef.current = earnedAt;
  const [note, setNote] = useState<string | null>(null);
  const cached = subscription?.fastLaneAdsLeft ?? null;

  useEffect(() => {
    if (earnedAt === null) return;
    const t = setTimeout(() => setEarnedAt(null), Math.max(0, earnedAt + FAST_LANE_WINDOW_MS - Date.now()));
    return () => clearTimeout(t);
  }, [earnedAt]);

  const show = (on: boolean) => {
    showingRef.current = on;
    setShowing(on);
  };

  const watch = useCallback(async (): Promise<FastLaneOutcome> => {
    if (!unit || !user || showingRef.current) return "none";
    show(true);
    setWatching(true);
    setNote(null);
    logAppEvent("rewarded_ad_tap", { target: FAST_TARGET });
    try {
      // The count as the server has it now, not as last read: another ad, on this screen or another, may have moved it.
      const before = await billingApi.mySubscription().then((s) => s.fastLaneAdsLeft ?? null).catch(() => cached);
      const outcome = await watchRewardedAd(unit, user.id, FAST_TARGET);
      show(false);
      logAppEvent("rewarded_ad_result", { outcome, target: FAST_TARGET });
      if (outcome === "failed") {
        showToast(REWARD_NO_AD);
        return "none";
      }
      if (outcome !== "earned") return "none";
      const at = Date.now();
      for (let i = 0; i < REWARD_CHECKS; i++) {
        await new Promise((r) => setTimeout(r, REWARD_CHECK_EVERY_MS));
        const after = await billingApi.mySubscription().then((s) => s.fastLaneAdsLeft ?? null).catch(() => null);
        if (fastLaneConfirmed(before, after)) {
          setEarnedAt(at);
          void refresh(false);
          return "confirmed";
        }
      }
      setNote(FAST_LANE_NOT_YET);
      return "unconfirmed";
    } finally {
      show(false);
      setWatching(false);
    }
  }, [unit, user, cached, refresh]);

  const takeArmed = useCallback((): boolean => {
    const fast = fastLaneArmed(earnedAtRef.current, Date.now());
    if (fast) {
      earnedAtRef.current = null;
      setEarnedAt(null);
      setNote(null);
    }
    return fast;
  }, []);

  const isShowing = useCallback(() => showingRef.current, []);

  return { unit, showing, isShowing, watching, armed: fastLaneArmed(earnedAt, Date.now()), note, watch, takeArmed };
}
