/**
 * How long a toast with an action (an Undo) stays, and so how long its change is held (lib/heldChangeRuntime): 6 s,
 * or 10 s while a screen reader is on (audit L19), where reaching the toast's Undo takes longer than a glance.
 * Read on every toast, so turning TalkBack or VoiceOver on or off applies to the next one.
 */
import { AccessibilityInfo } from "react-native";
import { HOLD_MS } from "./heldChange";

/** The time with a screen reader on. */
export const SCREEN_READER_HOLD_MS = 10_000;

let screenReader = false;
void AccessibilityInfo.isScreenReaderEnabled()
  .then((on) => {
    screenReader = on;
  })
  .catch(() => undefined);
AccessibilityInfo.addEventListener("screenReaderChanged", (on) => {
  screenReader = on;
});

export function actionHoldMs(): number {
  return screenReader ? SCREEN_READER_HOLD_MS : HOLD_MS;
}
