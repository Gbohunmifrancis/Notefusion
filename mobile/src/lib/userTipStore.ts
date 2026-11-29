/**
 * "Tips for you" on the phone: the API's answer, read at most every `TIP_FRESH_MS` (Home is opened far more often than
 * a tip changes; a finished take or a saved sheet makes it stale at once), and the keys put away on this phone, per
 * account. The choosing is `lib/userTip`, pure.
 */
import AsyncStorage from "@react-native-async-storage/async-storage";
import { meApi } from "../api/endpoints";
import type { UserTipState } from "../api/types";
import { freshness } from "./freshness";
import { putTipAway, readTipsAway, tipPath, writeTipsAway } from "./userTip";
import { onSheetEvent } from "./sheetEvents";

const AWAY_KEY = "nf.tips.away";
export const TIP_FRESH_MS = 10 * 60_000;

/** Stale when something the tip is chosen from changed: a take finished or failed, a sheet opened or saved, the switch. */
export const userTipFresh = freshness(TIP_FRESH_MS);

let held: { userId: string; state: UserTipState } | null = null;

// A sheet saved, opened, shared or removed, or a job a push said has finished: what the tip was about may be done.
onSheetEvent(() => userTipFresh.stale());

/** The API's tip for `userId`: the last answer while it is fresh, else asked again. Null when it could not be read. */
export async function loadUserTip(userId: string): Promise<UserTipState | null> {
  if (held?.userId === userId && userTipFresh.fresh()) return held.state;
  const asked = userTipFresh.asking();
  try {
    const state = await meApi.tip(tipPath(await tipsAwayFor(userId)));
    held = { userId, state };
    userTipFresh.answered(asked);
    return state;
  } catch {
    // Offline, or an API that has no tips yet: no card, and the next visit asks again.
    return held?.userId === userId ? held.state : null;
  }
}

/** What the switch was last known to be, for Settings' first frame; null when not read for this account. */
export function knownTipsEnabled(userId: string): boolean | null {
  return held?.userId === userId ? held.state.enabled : null;
}

/** The switch as the server now has it (Settings wrote it): Home's next read starts from this. */
export function rememberTips(userId: string, state: UserTipState): void {
  held = { userId, state };
  userTipFresh.answered(userTipFresh.asking());
}

export async function tipsAwayFor(userId: string): Promise<string[]> {
  try {
    return readTipsAway(await AsyncStorage.getItem(AWAY_KEY), userId);
  } catch {
    return [];
  }
}

/** Puts `key` away on this phone for `userId`, and answers the list as it now stands. */
export async function putUserTipAway(userId: string, key: string): Promise<string[]> {
  const away = putTipAway(await tipsAwayFor(userId), key);
  try {
    await AsyncStorage.setItem(AWAY_KEY, writeTipsAway(away, userId));
  } catch {
    // Not written: it is hidden for this visit all the same.
  }
  return away;
}
