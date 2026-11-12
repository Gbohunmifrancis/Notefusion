import type { ConfirmRequest } from "@/components/ConfirmDialog";

/*
 * The confirmations for Notes misuse (`/api/admin/assistant`), shared by the Notes page's "Needs a look" and an account's
 * page. Each wants a fresh unlock, and each is written to the audit log: the server refuses them otherwise.
 */

/** Characters a block's reason may run to (`AssistantRestriction.ReasonMaxLength`). */
export const NOTES_REASON_MAX = 300;

const Who = ({ who }: { who: string }) => <span className="font-semibold text-foreground">{who}</span>;

/** Switch Notes off on an account: a reason is required (1 to 300 characters). */
export function blockNotesRequest(who: string, onConfirm: (reason: string) => Promise<void>): ConfirmRequest {
  return {
    title: "Switch Notes off for this account",
    body: (
      <>
        <p>
          <Who who={who} /> can no longer send Notes a message. They can still read and delete their conversations, and
          Notes tells them it is switched off on their account, with a button to chat with us.
        </p>
        <p>Nothing else about the account changes.</p>
      </>
    ),
    confirmLabel: "Switch Notes off",
    tone: "danger",
    confirmIdentity: true,
    noteLabel: "Why",
    noteRequired: true,
    noteMaxLength: NOTES_REASON_MAX,
    onConfirm: (note) => onConfirm(note ?? ""),
  };
}

/** Switch Notes back on. A pause Notes put on the account by itself stays until it is cleared or runs out. */
export function unblockNotesRequest(who: string, paused: boolean, onConfirm: () => Promise<void>): ConfirmRequest {
  return {
    title: "Switch Notes back on",
    body: (
      <>
        <p>
          <Who who={who} /> can send Notes messages again.
        </p>
        {paused && <p>Notes has paused them as well: clear the pause too if they should start at once.</p>}
      </>
    ),
    confirmLabel: "Switch Notes on",
    confirmIdentity: true,
    onConfirm: () => onConfirm(),
  };
}

/** Clear the automatic pause: the requests declined until now stop counting toward one. */
export function clearNotesPauseRequest(who: string, onConfirm: () => Promise<void>): ConfirmRequest {
  return {
    title: "Clear the pause",
    body: (
      <p>
        Notes paused <Who who={who} /> by itself, as Claude declined too many of their requests in 24 hours. Clearing it
        lets them send again now. The requests declined until now stop counting; new ones count afresh.
      </p>
    ),
    confirmLabel: "Clear the pause",
    confirmIdentity: true,
    onConfirm: () => onConfirm(),
  };
}

/** Read the words of only the requests Claude declined: the read itself is in the audit log. */
export function readDeclinedRequest(who: string, onConfirm: () => Promise<void>): ConfirmRequest {
  return {
    title: "Read the requests Claude declined",
    body: (
      <>
        <p>
          You see only the words of the requests Claude declined from <Who who={who} /> in the last 30 days, at most 50:
          never an answer or anything else of a conversation. A request whose conversation they deleted shows as removed.
        </p>
        <p>Each read is written to the audit trail against your account.</p>
      </>
    ),
    confirmLabel: "Show them",
    confirmIdentity: true,
    onConfirm: () => onConfirm(),
  };
}
