import { useCallback, useRef, useState } from "react";
import { billingApi } from "../api/endpoints";
import { logAppEvent } from "./appEvents";
import {
  FAST_TARGET,
  REWARD_CHECKS,
  REWARD_CHECK_EVERY_MS,
  REWARD_NO_AD,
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
 * when it was closed early, none could be shown, or none is offered.
 */
export type FastLaneOutcome = "confirmed" | "unconfirmed" | "none";

/** The outcome, and when the ad was watched to its end (the server's ten minutes count from about then). */
export interface FastLaneWatch {
  outcome: FastLaneOutcome;
  earnedAt: number | null;
}

const NONE: FastLaneWatch = { outcome: "none", earnedAt: null };

/**
 * The fast-lane ad (lib/adRules `fastLaneUnit`): offered to a free account the server shows ads to, never forced. Watched
 * to its end, AdMob tells the server (signed, `customData` `fast`), and the phone re-reads the subscription until its
 * `fastLaneAdsLeft` falls, as the sheet unlock re-reads the sheet.
 */
export function useFastLaneAd(): { unit: string | null; watching: boolean; watch: () => Promise<FastLaneWatch> } {
  const { user } = useAuth();
  const { subscription, refresh } = useSubscription();
  const unit = fastLaneUnit(subscription);
  const [watching, setWatching] = useState(false);
  const busy = useRef(false);
  const left = subscription?.fastLaneAdsLeft ?? null;

  const watch = useCallback(async (): Promise<FastLaneWatch> => {
    if (!unit || !user || busy.current) return NONE;
    busy.current = true;
    setWatching(true);
    logAppEvent("rewarded_ad_tap", { target: FAST_TARGET });
    try {
      const outcome = await watchRewardedAd(unit, user.id, FAST_TARGET);
      logAppEvent("rewarded_ad_result", { outcome, target: FAST_TARGET });
      if (outcome === "failed") {
        showToast(REWARD_NO_AD);
        return NONE;
      }
      if (outcome !== "earned") return NONE;
      const earnedAt = Date.now();
      for (let i = 0; i < REWARD_CHECKS; i++) {
        await new Promise((r) => setTimeout(r, REWARD_CHECK_EVERY_MS));
        const after = await billingApi.mySubscription().then((s) => s.fastLaneAdsLeft ?? null).catch(() => null);
        if (fastLaneConfirmed(left, after)) {
          void refresh(false);
          return { outcome: "confirmed", earnedAt };
        }
      }
      return { outcome: "unconfirmed", earnedAt };
    } finally {
      busy.current = false;
      setWatching(false);
    }
  }, [unit, user, left, refresh]);

  return { unit, watching, watch };
}
