/**
 * A practice prize collected on a take with no lesson summary to unwrap it (a mode, a game, a season's path, Sing it
 * back): said in a toast (lib/practiceLesson `prizeToast`), a moment after the take's own reward line so neither
 * replaces the other.
 */

import type { PracticePrize } from "../api/types";
import { prizeToast } from "./practiceLesson";
import { showToast } from "./toast";

/** After the take's own reward toast (2.5 s) has had its moment. */
const AFTER_MS = 2800;

export function toastPrizes(prizes: PracticePrize[] | null | undefined, pro: boolean): void {
  const line = prizeToast(prizes, pro);
  if (line) setTimeout(() => showToast(line, { icon: "reward" }), AFTER_MS);
}
