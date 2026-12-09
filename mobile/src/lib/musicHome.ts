/**
 * Write a song and practice grooves: `GET /api/music` (whether it is on, the presets and the account's allowance), asked
 * once a session per account and kept in memory, for the ways in (Home's chip, Profile's row, Result › More's "Practice
 * groove"), which show only while it says `enabled`. An answer that never came (offline) is asked again when a way in
 * next shows; `refreshMusicHome` reads it afresh after a song or groove is asked for, so the counts follow.
 */
import { useEffect, useReducer } from "react";
import { musicApi } from "../api/endpoints";
import type { MusicHome } from "../api/types";

let known: { userId: string; home: MusicHome } | null = null;
let asking: { userId: string; done: Promise<void> } | null = null;
const listeners = new Set<() => void>();

function tell() {
  for (const fn of listeners) fn();
}

function ask(userId: string, fresh = false): Promise<void> {
  if (!fresh && known?.userId === userId) return Promise.resolve();
  if (asking?.userId === userId) return asking.done;
  const done = musicApi
    .home()
    .then(
      (home) => {
        known = { userId, home };
      },
      () => undefined,
    )
    .finally(() => {
      if (asking?.done === done) asking = null;
      tell();
    });
  asking = { userId, done };
  return done;
}

/** Read the account's music allowance again (after a song or groove was asked for, or failed). */
export function refreshMusicHome(userId: string | null | undefined): Promise<void> {
  return userId ? ask(userId, true) : Promise.resolve();
}

/** `GET /api/music` as last read for `userId`; null until it has answered (or signed out). */
export function useMusicHome(userId: string | null | undefined): MusicHome | null {
  const [, rerender] = useReducer((n: number) => n + 1, 0);
  useEffect(() => {
    listeners.add(rerender);
    if (userId) void ask(userId);
    return () => {
      listeners.delete(rerender);
    };
  }, [userId]);
  return userId && known?.userId === userId ? known.home : null;
}
