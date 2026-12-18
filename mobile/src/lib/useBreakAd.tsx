/**
 * Practice's break (lib/adRules `breakPrize`): on the way from a marked take to the next drill, a free singer may be shown
 * a rewarded interstitial after its intro (`components/ads/AdIntro`: what it wins, a five-second countdown, Skip), at most
 * once in `BREAK_EVERY_TAKES` marked takes. Its prize is a heart back while one is missing, else that take's XP doubled
 * (80 or more, not doubled by its own button). The next drill opens as soon as the ad closes or is skipped; the server's
 * word (AdMob's signed callback) is read meanwhile and said in a toast, as the rewarded buttons' are.
 */

import React, { useCallback, useRef, useState } from "react";
import { practiceApi } from "../api/endpoints";
import type { Hearts, PracticeProgress } from "../api/types";
import { AdIntro } from "../components/ads/AdIntro";
import { logAppEvent } from "./appEvents";
import { HEART_BACK, breakPrize, heartsRose, interstitialUnit, introWords, rewardWait, xpDoubledLine, xpRose } from "./adRules";
import { adsInstalled, watchRewardedAd } from "./ads";
import { useAuth } from "./auth";
import { setHearts, setPracticeAdShowing } from "./practiceHearts";
import { useSubscription } from "./subscription";
import { showToast } from "./toast";

/** Marked takes since the break last offered an ad, in this app session. */
let takesSinceOffer = 0;
/** Takes whose XP their own "Watch an ad · double" button doubled: the break never offers them again. */
const doubled = new Set<string>();

/** The double-XP button's ad was earned for this take (lib/usePracticeAd). */
export function noteDoubled(sessionId: string | null | undefined): void {
  if (sessionId) doubled.add(sessionId);
}

/** A marked take as the break reads it (the grade). */
export interface BreakTake {
  score: number;
  sessionId?: string | null;
  doubleXp?: number | null;
  hearts?: Hearts | null;
  /** The singer's XP after the take (what a doubling must rise past). */
  totalXp?: number | null;
}

export function useBreakAd(onProgress?: (p: PracticeProgress) => void): {
  /**
   * On the way on: `go` runs at once, or after the intro and its ad. `takes`: the marked takes this break follows (a
   * lesson's summary follows its lesson's), counted toward the once-in-`BREAK_EVERY_TAKES` offer.
   */
  before: (take: BreakTake | null, go: () => void, takes?: number) => void;
  intro: React.ReactElement | null;
} {
  const { user } = useAuth();
  const { subscription } = useSubscription();
  const [pending, setPending] = useState<{ take: BreakTake; target: string; kind: "hearts" | "xp"; go: () => void } | null>(null);
  const busy = useRef(false);

  const before = useCallback(
    (take: BreakTake | null, go: () => void, takes = 1) => {
      if (!take) return go();
      takesSinceOffer += Math.max(1, takes);
      const unit = adsInstalled() ? interstitialUnit(subscription) : null;
      const prize = breakPrize(take, takesSinceOffer, doubled);
      if (!unit || !prize || !user || busy.current) return go();
      takesSinceOffer = 0;
      logAppEvent("break_ad_offered", { target: prize.kind });
      setPending({ take, target: prize.target, kind: prize.kind, go });
    },
    [subscription, user],
  );

  const watch = useCallback(async () => {
    const p = pending;
    const unit = interstitialUnit(subscription);
    setPending(null);
    if (!p || !unit || !user) return p?.go();
    busy.current = true;
    setPracticeAdShowing(true);
    let outcome: Awaited<ReturnType<typeof watchRewardedAd>> = "failed";
    try {
      outcome = await watchRewardedAd(unit, user.id, p.target, "rewarded_interstitial");
    } finally {
      setPracticeAdShowing(false);
    }
    logAppEvent("break_ad_result", { outcome, target: p.kind });
    p.go();
    if (outcome !== "earned") {
      busy.current = false;
      return;
    }
    if (p.kind === "xp") noteDoubled(p.take.sessionId);
    const heartsBefore = p.take.hearts?.hearts ?? null;
    const xpBefore = p.take.totalXp ?? null;
    let fresh: PracticeProgress | null = null;
    const ok = await rewardWait(async () => {
      const progress = await practiceApi.progress().catch(() => null);
      if (!progress) return false;
      const rose = p.kind === "hearts" ? heartsRose(heartsBefore, progress.hearts) : xpRose(xpBefore, progress.xp);
      if (rose) fresh = progress;
      return rose;
    });
    busy.current = false;
    if (ok && fresh) {
      const progress: PracticeProgress = fresh;
      setHearts(progress.hearts);
      onProgress?.(progress);
      showToast(p.kind === "hearts" ? HEART_BACK : xpDoubledLine(p.take.doubleXp));
    }
  }, [pending, subscription, user, onProgress]);

  const skip = useCallback(() => {
    const p = pending;
    setPending(null);
    if (p) {
      logAppEvent("break_ad_result", { outcome: "skipped", target: p.kind });
      p.go();
    }
  }, [pending]);

  const words = pending ? introWords(pending.kind, { xp: pending.take.doubleXp }) : null;
  const intro = words ? (
    <AdIntro visible title={words.title} body={words.body} onWatch={() => void watch()} onSkip={skip} />
  ) : null;
  return { before, intro };
}
