/**
 * What becomes of a guest's take kept on the phone once a session starts (`lib/previewClaim`), as the web app's
 * `claimPreview` does it (web-site/assets/app.js). Pure (`previewKeep.test.ts`): the API and the phone are handed in.
 *
 * - The claim names the account's job the take became (pay per song): that job opens.
 * - The claim answers 204: before pay per song, or a hidden take still being read when the account was made. The take
 *   is read once it is over; still hidden, it is claimed again (the claim is safe to repeat and names the job once the
 *   take has settled) and opened; otherwise its sheet is saved to the Library as before.
 * - `PREVIEW_NO_LONGER_AVAILABLE`: the take is gone, said plainly, and the phone lets it go.
 * - Any other refusal (no connection, 5xx, `RATE_LIMITED`): kept on the phone for the next start.
 */

/** What the keep did: opened the account's job, saved the sheet, let it go, said it is gone, or kept it for later. */
export type KeepOutcome = "opened" | "saved" | "dropped" | "gone" | "kept";

export interface PreviewKeepDeps<R> {
  /** `POST /api/preview/jobs/{id}/claim`: the job named, or null (204). Throws on a refusal. */
  claim(jobId: string): Promise<{ jobId: string } | null>;
  /** The API's code and sentence of a refusal. */
  errorOf(e: unknown): { code: string; message: string };
  /** The preview once it is over (`result` null while hidden or failed), or null when the API no longer has it. */
  finishedPreview(jobId: string): Promise<{ result?: R | null; hidden?: boolean } | null>;
  /** Opens the account's job in Result; lets the phone's copy go once it is open. */
  openClaimed(jobId: string): Promise<void>;
  /** Saves the preview's sheet to the Library (before pay per song). */
  save(result: R): Promise<void>;
  /** Lets the phone's copy of the take go. */
  clear(): Promise<void>;
  /** Says the take has gone, in the API's words. */
  sayGone(message: string): void;
  /** False once the session that started the keep has ended. */
  live(): boolean;
}

export const PREVIEW_GONE = "PREVIEW_NO_LONGER_AVAILABLE";

export async function keepPendingPreview<R>(
  pending: { jobId: string; result: R | null },
  deps: PreviewKeepDeps<R>,
): Promise<KeepOutcome> {
  const claimed = await claimOnce(pending.jobId, deps);
  if (claimed === "gone" || claimed === "kept") return claimed;
  if (!deps.live()) return "kept";
  if (claimed) {
    await deps.openClaimed(claimed.jobId);
    return "opened";
  }

  let result = pending.result;
  if (result === null) {
    // Closed before it finished: its sheet is read once the job is over.
    const job = await deps.finishedPreview(pending.jobId);
    if (!deps.live()) return "kept";
    if (job?.hidden) {
      // Claimed while it was still being read: once settled, the claim names the account's job.
      const again = await claimOnce(pending.jobId, deps);
      if (again === "gone" || again === "kept") return again;
      if (!deps.live()) return "kept";
      if (again) {
        await deps.openClaimed(again.jobId);
        return "opened";
      }
      await deps.clear(); // failed, or nothing to make of it
      return "dropped";
    }
    result = job?.result ?? null;
  }
  if (result === null) {
    await deps.clear();
    return "dropped";
  }
  await deps.save(result);
  await deps.clear();
  return "saved";
}

async function claimOnce<R>(
  jobId: string,
  deps: PreviewKeepDeps<R>,
): Promise<{ jobId: string } | null | "gone" | "kept"> {
  try {
    return await deps.claim(jobId);
  } catch (e) {
    const err = deps.errorOf(e);
    if (err.code !== PREVIEW_GONE) return "kept";
    await deps.clear();
    deps.sayGone(err.message);
    return "gone";
  }
}
