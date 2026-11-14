/**
 * The singer's practice hearts on the phone, held in module scope (lib/heartsState) so the Practice tab, the modes and
 * the season's path read the same count: written from every progress read and every marked take's answer (`hearts`
 * rides on both), read again from `GET /api/practice/progress` when a take is refused at zero, the next heart is due or
 * Pro is bought. The server decides; this only keeps the microphone shut at zero (`marksMayStart`) and draws the count.
 * Never stored on the device; `clearHearts` at sign-out.
 */

import { useEffect, useState } from "react";
import { practiceApi } from "../api/endpoints";
import type { Hearts, PracticeProgress } from "../api/types";
import { canTakeMarked } from "./practiceProgress";
import { currentHearts, heartsAllowTake, practiceAdShowing, setHearts, subscribeHearts } from "./heartsState";

export {
  clearHearts,
  currentHearts,
  heartsBefore,
  recordTake,
  setHearts,
  setPracticeAdShowing,
} from "./heartsState";

let inFlight: Promise<PracticeProgress | null> | null = null;

/** Reads the progress again for its hearts; answers with the progress (null when the read failed). */
export function refreshHearts(): Promise<PracticeProgress | null> {
  if (inFlight) return inFlight;
  inFlight = practiceApi
    .progress()
    .then((p) => {
      setHearts(p.hearts);
      return p;
    })
    .catch(() => null)
    .finally(() => {
      inFlight = null;
    });
  return inFlight;
}

/**
 * Whether a marked take may open the microphone now (lib/heartsState `heartsAllowTake`). At zero hearts the hearts are
 * read again, so the out-of-hearts card is current.
 */
export function marksMayStart(): boolean {
  if (heartsAllowTake(canTakeMarked)) return true;
  if (!practiceAdShowing()) void refreshHearts();
  return false;
}

/** The hearts as React state; follows a change read anywhere in the app. */
export function useHearts(): Hearts | null {
  const [value, setValue] = useState(currentHearts);
  useEffect(() => {
    setValue(currentHearts());
    return subscribeHearts(setValue);
  }, []);
  return value;
}

/** True while the singer is out of hearts (a marked take would be refused): the out-of-hearts card stands. */
export function useHeartsOut(): { hearts: Hearts | null; out: boolean } {
  const hearts = useHearts();
  return { hearts, out: !canTakeMarked(hearts, new Date()) };
}
