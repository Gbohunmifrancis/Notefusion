/**
 * The singer's practice hearts on the phone, held in module scope so the Practice tab, the modes and the season's path
 * read the same count: written from every progress read and every marked take's answer (`hearts` rides on both), read
 * again from `GET /api/practice/progress` when a take is refused at zero or the next heart is due. The server decides;
 * this only keeps the microphone shut at zero (`marksMayStart`) and draws the count. Never stored on the device.
 */

import { useEffect, useState } from "react";
import { practiceApi } from "../api/endpoints";
import type { Hearts, PracticeProgress } from "../api/types";
import { canTakeMarked } from "./practiceProgress";

let current: Hearts | null = null;
const listeners = new Set<(h: Hearts | null) => void>();

/** The hearts as last read; null before the first read, or from an older server that sends none. */
export function currentHearts(): Hearts | null {
  return current;
}

/** Keeps the server's latest word; none (an older server, a failed read) leaves the last one standing. */
export function setHearts(h: Hearts | null | undefined): void {
  if (!h) return;
  current = h;
  for (const fn of listeners) fn(current);
}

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

let adShowing = false;

/** From the tap on a practice ad until it has closed: no take starts under it. */
export function setPracticeAdShowing(on: boolean): void {
  adShowing = on;
}

/**
 * Whether a marked take (one that can cost a heart) may open the microphone now: never while a practice ad is on its
 * way or on screen, nor at zero hearts, when the hearts are read again so the out-of-hearts card is current.
 */
export function marksMayStart(): boolean {
  if (adShowing) return false;
  if (canTakeMarked(current, new Date())) return true;
  void refreshHearts();
  return false;
}

/** The hearts as React state; follows a change read anywhere in the app. */
export function useHearts(): Hearts | null {
  const [value, setValue] = useState(current);
  useEffect(() => {
    setValue(current);
    listeners.add(setValue);
    return () => {
      listeners.delete(setValue);
    };
  }, []);
  return value;
}

/** True while the singer is out of hearts (a marked take would be refused): the out-of-hearts card stands. */
export function useHeartsOut(): { hearts: Hearts | null; out: boolean } {
  const hearts = useHearts();
  return { hearts, out: !canTakeMarked(hearts, new Date()) };
}
