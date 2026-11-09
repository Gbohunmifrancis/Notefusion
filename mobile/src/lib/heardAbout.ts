/**
 * When "How did you hear about us?" may be asked (lib/feedback shows it). It used to rise four seconds after
 * sign-in, over whatever was on screen, and again every session once skipped. Now: once the first result of a
 * session has been closed (the person has seen what the app does, and is between things), never over another
 * sheet, and a Skip is remembered on the phone for good. Pure (`heardAbout.test.ts`).
 */

/** Set on the phone when the question is skipped: it is not asked there again. */
export const HEARD_SKIPPED_KEY = "nf.heardAbout.skipped";

/** How long after the result closes the question waits, so it never lands on the screen arriving. */
export const HEARD_ASK_DELAY_MS = 600;

type Route = { name: string; params?: unknown };

/** A transcription's Result in the stack; the bundled example ("See an example") is not one. */
function hasResult(routes: readonly Route[]): boolean {
  return routes.some((r) => r.name === "Result" && !(r.params as { example?: boolean } | undefined)?.example);
}

/** A result was on the stack and no longer is: it has been closed (not merely covered by another screen). */
export function resultClosed(before: readonly Route[], after: readonly Route[]): boolean {
  return hasResult(before) && !hasResult(after);
}

/**
 * Whether the question may rise now. `asked`: it has been settled this session (shown, answered before, or skipped
 * before); `sheetShowing`: a dialog or sheet is on screen, and it waits for the next result to close instead.
 */
export function mayAskHeardAbout(x: { asked: boolean; skipped: boolean; due: boolean; sheetShowing: boolean }): boolean {
  return !x.asked && !x.skipped && x.due && !x.sheetShowing;
}
