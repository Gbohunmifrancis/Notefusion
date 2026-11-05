/**
 * The one ask for notifications, after a transcription is submitted (Record's takes and files, and a song link's job:
 * audit M23 — a first job that was a link never asked, though the screen promised "we'll notify you").
 */
import { showDialog } from "./dialog";
import { enablePush, getPushPermission, loadNotificationPrefs, markPushPermissionAsked, pushPermissionAsked } from "./push";

/**
 * Offers notifications the first time a transcription is submitted — the one
 * moment where the ask explains itself.
 *
 * Deliberately not at sign-in: `push.ts` refuses to prompt without `force` so a
 * silent login can never raise a system dialog. But nothing else forced it
 * either, so a user who never opened Settings → Notifications had no token on
 * the server and the API's completion push had nowhere to go — the background
 * worker was doing its job and the phone had no way to hear about it. This is
 * that missing prompt, asked once, with its reason attached.
 *
 * Fire-and-forget: the job is already running and nothing here may delay or fail
 * the submit. A denied or unsupported permission shows nothing at all — the poll
 * still finishes the job while this screen lives, and re-asking someone who said
 * no is the wrong move.
 */
export async function offerBackgroundAlerts(): Promise<void> {
  await loadNotificationPrefs();
  if (pushPermissionAsked()) return;
  if ((await getPushPermission()) !== "undetermined") return;

  // Marked before showing, not after: a dismissal resolves with no action, and
  // "asked" means asked either way.
  await markPushPermissionAsked();
  showDialog({
    title: "Tell you when it's ready?",
    message: "Turn on notifications and you can leave the app. We'll tell you the moment your score is done.",
    icon: "bell",
    tone: "brand",
    actions: [
      { label: "Notify me", onPress: () => void enablePush() },
      { label: "Not now", style: "cancel" },
    ],
  });
}
