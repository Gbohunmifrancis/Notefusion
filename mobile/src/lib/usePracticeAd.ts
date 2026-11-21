/**
 * Practice's two rewarded ads (lib/adRules): "Watch an ad · +1 ♥" on the out-of-hearts card, and "Watch an ad · double
 * +N XP" under a take marked 80 or more. Offered, never forced, and never from within a take. Watched to its end, AdMob
 * tells the server (signed, `customData` `hearts` or `xp:<sessionId>`), and the phone re-reads the progress (as the fast
 * lane re-reads the subscription and the sheet unlock the sheet) until the hearts or the XP rise, then says so in a
 * toast; an ad that gave nothing, or one the server has not counted yet, leaves one quiet line.
 */

import { useCallback, useState } from "react";
import { practiceApi } from "../api/endpoints";
import type { Hearts, PracticeProgress } from "../api/types";
import { logAppEvent } from "./appEvents";
import { HEART_BACK, HEART_TARGET, REWARD_NOT_YET, XP_NOT_YET, canDoubleXp, heartAdUnit, heartsRose, practiceAdLine, practiceRewardUnit, rewardWait, xpDoubledLine, xpRose, xpTarget } from "./adRules";
import { adsInstalled, watchRewardedAd } from "./ads";
import { useAuth } from "./auth";
import { setHearts, setPracticeAdShowing } from "./practiceHearts";
import { useSubscription } from "./subscription";
import { noteDoubled } from "./useBreakAd";
import { showToast } from "./toast";

export interface PracticeAd {
  /** The offer stands (a unit, one of the day's left). */
  offered: boolean;
  /** From the tap until the server's word, or the last check. */
  watching: boolean;
  /** One quiet line after an ad that gave nothing yet; null otherwise. */
  note: string | null;
  watch: () => Promise<void>;
}

/**
 * Shows the ad for `target` and waits for the server's word: `before` reads the number the ad should raise (fresh, just
 * before it), `counted` reads the progress after and says whether it rose. `onProgress` gets the progress that showed it.
 */
function useRewardedPractice(
  unit: string | null,
  target: string | null,
  confirm: {
    before: () => Promise<number | null>;
    counted: (before: number | null, p: PracticeProgress) => boolean;
    done: string;
    notYet: string;
    onEarned?: () => void;
    onProgress?: (p: PracticeProgress) => void;
  },
): PracticeAd {
  const { user } = useAuth();
  const [watching, setWatching] = useState(false);
  const [note, setNote] = useState<string | null>(null);
  const { before: readBefore, counted, done, notYet, onEarned, onProgress } = confirm;

  const watch = useCallback(async () => {
    if (!unit || !target || !user || watching) return;
    setWatching(true);
    setNote(null);
    setPracticeAdShowing(true);
    const kind = target.startsWith("xp:") ? "xp" : target;
    logAppEvent("rewarded_ad_tap", { target: kind });
    try {
      const before = await readBefore();
      const outcome = await watchRewardedAd(unit, user.id, target);
      setPracticeAdShowing(false);
      logAppEvent("rewarded_ad_result", { outcome, target: kind });
      if (outcome !== "earned") {
        setNote(practiceAdLine(outcome));
        return;
      }
      onEarned?.();
      let fresh: PracticeProgress | null = null;
      const ok = await rewardWait(async () => {
        const p = await practiceApi.progress();
        if (!counted(before, p)) return false;
        fresh = p;
        return true;
      });
      if (ok && fresh) {
        const p: PracticeProgress = fresh;
        setHearts(p.hearts);
        onProgress?.(p);
        showToast(done);
      } else {
        setNote(notYet);
      }
    } finally {
      setPracticeAdShowing(false);
      setWatching(false);
    }
  }, [unit, target, user, watching, readBefore, counted, done, notYet, onEarned, onProgress]);

  return { offered: !!unit && !!target && !!user, watching, note, watch };
}

const heartsCounted = (before: number | null, p: PracticeProgress) => heartsRose(before, p.hearts);
const xpCounted = (before: number | null, p: PracticeProgress) => xpRose(before, p.xp);

/** "Watch an ad · +1 ♥": a heart back, on the out-of-hearts card. */
export function useHeartAd(hearts: Hearts | null, onProgress?: (p: PracticeProgress) => void): PracticeAd {
  const { subscription } = useSubscription();
  const unit = adsInstalled() ? heartAdUnit(hearts, subscription) : null;
  const cached = hearts?.hearts ?? null;
  const before = useCallback(
    () => practiceApi.progress().then((p) => p.hearts?.hearts ?? cached).catch(() => cached),
    [cached],
  );
  return useRewardedPractice(unit, HEART_TARGET, {
    before,
    counted: heartsCounted,
    done: HEART_BACK,
    notYet: REWARD_NOT_YET,
    onProgress,
  });
}

/**
 * What the double-XP offer reads of a marked take: its mark, its session, the hearts after it, what the ad would add
 * (the grade's `doubleXp`) and the singer's XP after the take (`reward.xp`, what the XP must rise past when the read
 * just before the ad fails).
 */
export interface DoublableTake {
  score: number;
  sessionId?: string | null;
  hearts?: Hearts | null;
  doubleXp?: number | null;
  totalXp?: number | null;
}

/**
 * "Watch an ad · double +N XP" under a take marked 80 or more: once per take (`sessionId`), gone once the ad is earned
 * (the server grants one per take; a dismissed or failed ad leaves the offer).
 */
export function useDoubleXpAd(take: DoublableTake | null, onProgress?: (p: PracticeProgress) => void): PracticeAd {
  const { subscription } = useSubscription();
  const [used, setUsed] = useState<string | null>(null);
  const sessionId = take?.sessionId ?? null;
  const offered = !!take && adsInstalled() && canDoubleXp(take, subscription) && used !== sessionId;
  const totalXp = take?.totalXp ?? null;
  const before = useCallback(
    () => practiceApi.progress().then((p) => p.xp).catch(() => totalXp),
    [totalXp],
  );
  const onEarned = useCallback(() => {
    setUsed(sessionId);
    noteDoubled(sessionId);
  }, [sessionId]);
  const ad = useRewardedPractice(
    offered ? practiceRewardUnit(subscription) : null,
    sessionId ? xpTarget(sessionId) : null,
    { before, counted: xpCounted, done: xpDoubledLine(take?.doubleXp), notYet: XP_NOT_YET, onEarned, onProgress },
  );
  return ad;
}
