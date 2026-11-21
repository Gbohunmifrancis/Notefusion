/**
 * The fast lane for a job already waiting in line (lib/adRules `laneOfferDue`): once a free account's job has waited
 * `LANE_OFFER_AFTER_MS` behind another, the rewarded interstitial's intro (`components/ads/AdIntro`: "Jump the queue",
 * how many are ahead, a five-second countdown, Skip) is shown, once per job. Watched to its end, AdMob tells the server
 * (signed, `customData` `lane:<jobId>`), which has the worker move the job into the fast lane; the phone re-reads the
 * subscription until its `fastLaneAdsLeft` falls (the two fast lanes share one count), then says so and shows the pill.
 */

import React, { useCallback, useEffect, useState } from "react";
import { useIsFocused } from "@react-navigation/native";
import { billingApi } from "../api/endpoints";
import { AdIntro } from "../components/ads/AdIntro";
import { logAppEvent } from "./appEvents";
import {
  LANE_MOVED,
  LANE_NOT_YET,
  LANE_OFFER_AFTER_MS,
  fastLaneConfirmed,
  interstitialUnit,
  introWords,
  laneOfferDue,
  laneTarget,
  pollUntil,
} from "./adRules";
import { adsInstalled, watchRewardedAd } from "./ads";
import { useAuth } from "./auth";
import { useSubscription } from "./subscription";
import { showToast } from "./toast";

/** Jobs the offer was made for in this app session: never asked twice about one job. */
const offered = new Set<string>();

export function useLaneAd(job: {
  jobId: string | null | undefined;
  stage: string | null | undefined;
  queuePosition: number | null | undefined;
  inFastLane: boolean;
  guest: boolean;
  /** The job went in the fast lane (the card's pill). */
  onMoved: () => void;
}): { intro: React.ReactElement | null } {
  const { user } = useAuth();
  const { subscription, refresh } = useSubscription();
  const focused = useIsFocused();
  const [asking, setAsking] = useState<{ jobId: string; place: number } | null>(null);
  const unit = adsInstalled() ? interstitialUnit(subscription) : null;
  const { jobId, stage, queuePosition, inFastLane, guest, onMoved } = job;
  const due =
    !!unit &&
    !!jobId &&
    !!user &&
    focused &&
    laneOfferDue({
      stage,
      queuePosition,
      inFastLane,
      guest,
      offered: !!jobId && offered.has(jobId),
      adsLeft: subscription?.fastLaneAdsLeft,
    });

  // Not the moment it is sent: once it has waited a few seconds in line, still behind another.
  useEffect(() => {
    if (!due || !jobId) return;
    const timer = setTimeout(() => {
      offered.add(jobId);
      logAppEvent("lane_ad_offered", { place: queuePosition ?? 0 });
      setAsking({ jobId, place: queuePosition ?? 0 });
    }, LANE_OFFER_AFTER_MS);
    return () => clearTimeout(timer);
  }, [due, jobId, queuePosition]);

  const watch = useCallback(async () => {
    const ask = asking;
    setAsking(null);
    if (!ask || !unit || !user) return;
    const before = await billingApi.mySubscription().then((s) => s.fastLaneAdsLeft ?? null).catch(() => subscription?.fastLaneAdsLeft ?? null);
    const outcome = await watchRewardedAd(unit, user.id, laneTarget(ask.jobId), "rewarded_interstitial");
    logAppEvent("lane_ad_result", { outcome });
    if (outcome !== "earned") return;
    const counted = await pollUntil(async () =>
      fastLaneConfirmed(before, (await billingApi.mySubscription()).fastLaneAdsLeft ?? null),
    );
    void refresh(false);
    if (counted) {
      onMoved();
      showToast(LANE_MOVED);
    } else {
      showToast(LANE_NOT_YET);
    }
  }, [asking, unit, user, subscription, refresh, onMoved]);

  const skip = useCallback(() => {
    if (asking) logAppEvent("lane_ad_result", { outcome: "skipped" });
    setAsking(null);
  }, [asking]);

  // The job started (or the screen left) while the intro was up: there is nothing left to move, so the offer goes.
  const stillWaiting = asking && asking.jobId === jobId && stage === "queued" && focused;
  useEffect(() => {
    if (asking && !stillWaiting) setAsking(null);
  }, [asking, stillWaiting]);

  const words = asking ? introWords("lane", { place: asking.place }) : null;
  const intro = words && stillWaiting ? (
    <AdIntro visible title={words.title} body={words.body} onWatch={() => void watch()} onSkip={skip} />
  ) : null;
  return { intro };
}
