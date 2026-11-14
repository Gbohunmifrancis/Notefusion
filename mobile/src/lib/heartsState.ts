/**
 * The practice hearts' state on the phone, apart from the network and React (lib/practiceHearts adds both), so it is
 * unit-tested (heartsState.test.ts): the server's latest word, the hearts held before each marked take (for the result's
 * "−1 ♥︎" beat) and whether a practice ad is on its way. In memory only; forgotten at sign-out.
 */

import type { Hearts } from "../api/types";

let current: Hearts | null = null;
const listeners = new Set<(h: Hearts | null) => void>();
/** The hearts held before each recent take, by its session id (a few, newest last). */
const before = new Map<string, Hearts | null>();
const KEEP_BEFORE = 20;
let adShowing = false;

function tell(): void {
  for (const fn of listeners) fn(current);
}

/** The hearts as last read; null before the first read, or from an older server that sends none. */
export function currentHearts(): Hearts | null {
  return current;
}

/** Keeps the server's latest word; none (an older server, a failed read) leaves the last one standing. */
export function setHearts(h: Hearts | null | undefined): void {
  if (!h) return;
  current = h;
  tell();
}

/** A marked take's answer: the hearts it left, and what was held before it (for `heartsBefore`). */
export function recordTake(sessionId: string | null | undefined, after: Hearts | null | undefined): void {
  if (sessionId) {
    before.set(sessionId, current);
    while (before.size > KEEP_BEFORE) before.delete(before.keys().next().value!);
  }
  setHearts(after);
}

/** The hearts held just before the take recorded as `sessionId`; null when not known. */
export function heartsBefore(sessionId: string | null | undefined): Hearts | null {
  return sessionId ? before.get(sessionId) ?? null : null;
}

/** Sign-out: nothing of this account's hearts is left for the next. */
export function clearHearts(): void {
  current = null;
  before.clear();
  adShowing = false;
  tell();
}

export function subscribeHearts(fn: (h: Hearts | null) => void): () => void {
  listeners.add(fn);
  return () => {
    listeners.delete(fn);
  };
}

/** From the tap on a practice ad until it has closed: no take starts under it. */
export function setPracticeAdShowing(on: boolean): void {
  adShowing = on;
}

export function practiceAdShowing(): boolean {
  return adShowing;
}

/**
 * Whether a marked take (one that can cost a heart) may open the microphone now: never while a practice ad is on its
 * way or on screen, else as `canTake` (lib/practiceProgress `canTakeMarked`, handed in so this module stands alone)
 * reads the hearts held.
 */
export function heartsAllowTake(canTake: (h: Hearts | null, now: Date) => boolean, now: Date = new Date()): boolean {
  return !adShowing && canTake(current, now);
}
