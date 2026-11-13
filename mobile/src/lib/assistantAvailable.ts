/**
 * Whether Notes is open to this account, for its ways in (Profile's row, Result › More's "Ask Notes about this sheet",
 * Record › Sheet music's "Read and check it with Notes"): `GET /api/assistant` answered 200, asked once a session per
 * account and kept in memory, as the web app asks it once (app.js `checkAssistant`). A 404 (`ASSISTANT_OFF`) hides
 * them for the session; an answer that never came (offline) is asked again when a way in next shows. The Notes screen
 * says when Notes went off while it was open (`assistantWentOff`), and the ways in hide at once.
 */
import { useEffect, useReducer } from "react";
import { toApiError } from "../api/client";
import { assistantApi } from "../api/endpoints";
import type { IconName } from "../design/iconGlyphs";

/** Notes' icon wherever a way in shows: sparkles (never "chat", which is the support chat's). */
export const NOTES_ICON: IconName = "reward";

let known: { userId: string; on: boolean; comingSoon: boolean } | null = null;
let asking: { userId: string; done: Promise<void> } | null = null;
const listeners = new Set<() => void>();

function tell() {
  for (const fn of listeners) fn();
}

function ask(userId: string): void {
  if (known?.userId === userId || asking?.userId === userId) return;
  const done = assistantApi
    .home()
    .then(
      (home) => { known = { userId, on: true, comingSoon: !!home?.comingSoon }; },
      (e) => {
        // Only the API's own "no" is kept; a read that never came is asked again next time.
        if (toApiError(e).code === "ASSISTANT_OFF") known = { userId, on: false, comingSoon: false };
      },
    )
    .finally(() => {
      if (asking?.done === done) asking = null;
      tell();
    });
  asking = { userId, done };
}

/** Notes went off for `userId` while its screen was open (a read answered `ASSISTANT_OFF`): the ways in hide. */
export function assistantWentOff(userId: string | null | undefined): void {
  if (!userId) return;
  known = { userId, on: false, comingSoon: false };
  tell();
}

/**
 * `available`: the API has said Notes is open to `userId` (null: signed out, or a guest's preview); false until then.
 * `comingSoon`: open but Claude is not set up, so Notes is on its way with no chat: Profile's row stays, the "Ask Notes"
 * entries (Result, Record) hide.
 */
export function useAssistantAvailable(userId: string | null | undefined): { available: boolean; comingSoon: boolean } {
  const [, rerender] = useReducer((n: number) => n + 1, 0);
  useEffect(() => {
    listeners.add(rerender);
    if (userId) ask(userId);
    return () => {
      listeners.delete(rerender);
    };
  }, [userId]);
  const here = !!userId && known?.userId === userId && known.on;
  return { available: here, comingSoon: here && !!known?.comingSoon };
}
