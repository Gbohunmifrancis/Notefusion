import { useEffect } from "react";
import type { AxiosError } from "axios";
import { libraryApi, previewApi } from "../api/endpoints";
import { toApiError } from "../api/client";
import type { TranscriptionJob } from "../api/types";
import { showDialog } from "./dialog";
import { previewTitle } from "./guestPreview";
import { guestPreviewStore } from "./guestPreviewStore";
import { watchJob } from "./jobStream";
import { navigationRef } from "./notificationLink";
import { recordedAt } from "./sendQueue";
import { isTerminalStatus } from "./streamPolicy";
import { showToast } from "./toast";

/**
 * A guest's preview kept by the account made or signed in to (board l-ux-high/07, frame 4), as the web app keeps
 * one after a guest signs up (`keepClaimedPreview`, web-site/assets/app.js): the preview is claimed for the account
 * (`POST /api/preview/jobs/{id}/claim`, the funnel's conversion), its sheet is saved to the Library, and the Library
 * opens with the usual toast. Runs whenever a session starts with a preview waiting on the phone. One that cannot be
 * saved now (no connection) waits on the phone for the next start; one the API no longer has, or that failed, is let go.
 *
 * Pay per song: the claim answers the account's own job the take became (`{ jobId }`: the month's free take, or locked),
 * filed by the server; that job's Result opens, as the website opens it. A visitor's take kept too long is gone
 * (`PREVIEW_NO_LONGER_AVAILABLE`), said in the API's words. Before pay per song (204) the old keep runs as it did.
 */
export function usePreviewClaim(signedIn: boolean): void {
  useEffect(() => {
    if (!signedIn) return;
    let live = true;
    void keepPreview(() => live);
    return () => {
      live = false;
    };
  }, [signedIn]);
}

/** One keep at a time: a sign-in that flips twice must not save the sheet twice. */
let keeping = false;

async function keepPreview(live: () => boolean): Promise<void> {
  if (keeping) return;
  keeping = true;
  try {
    const pending = await guestPreviewStore.read();
    if (!pending || !live()) return;
    // The conversion is counted; with pay per song the answer is the account's job the take became.
    let claimed: { jobId: string } | null = null;
    try {
      claimed = await previewApi.claim(pending.jobId);
    } catch (e) {
      const err = toApiError(e);
      if (err.code === "PREVIEW_NO_LONGER_AVAILABLE") {
        await guestPreviewStore.clear();
        showDialog({ title: "That take has gone", message: err.message, icon: "about" });
        return;
      }
      // No connection: kept on the phone for the next start. Anything else: kept as before, best effort.
      if (err.code.startsWith("NETWORK_")) return;
    }
    if (!live()) return;
    if (claimed) {
      await openClaimed(claimed.jobId, live);
      return;
    }
    // Closed before it finished: its sheet is read once the job is over.
    const result = pending.result ?? (await finishedJob(pending.jobId, true))?.result ?? null;
    if (!live()) return;
    if (result === null) {
      await guestPreviewStore.clear();
      return;
    }
    await libraryApi.save({
      title: previewTitle(result.hymnMatch?.title, recordedAt(pending.recordedAt)),
      key: result.key,
      tempoBpm: Math.round(result.tempo),
      timeSignature: result.timeSignature,
      musicXml: result.musicXml,
      notes: result.notes,
      overallConfidence: result.overallConfidence,
      // Ties the sheet to its preview, as the website's save does.
      sourceJobId: pending.jobId,
      lyrics: (result.lyrics ?? "").trim(),
      chords: result.chords ?? null,
    });
    await guestPreviewStore.clear();
    if (navigationRef.isReady()) navigationRef.navigate("Tabs", { screen: "Library" });
    showToast("Saved to your Library");
  } catch {
    // Kept on the phone and saved at the next start: a failed save loses nothing.
  } finally {
    keeping = false;
  }
}

/**
 * The claimed take's own job (pay per song), opened in Result once it is over, as any finished job is; the phone's copy
 * of the preview is let go once it is open. A job that failed or is gone is let go too; one that could not be read now
 * waits on the phone, and the claim (idempotent) answers the same job at the next start.
 */
async function openClaimed(jobId: string, live: () => boolean): Promise<void> {
  const job = await finishedJob(jobId, false);
  if (!live()) return;
  if (!job || !job.result) {
    if (job) await guestPreviewStore.clear();
    return;
  }
  if (!navigationRef.isReady()) return;
  await guestPreviewStore.clear();
  navigationRef.navigate("Result", {
    result: { ...job.result, audioPreviewBase64: undefined },
    sourceJobId: jobId,
    fresh: true,
    savedId: job.savedId ?? undefined,
    title: job.savedTitle ?? undefined,
    proFeatures: job.proFeatures,
    access: job.access,
  });
}

/**
 * A job once it is over, followed on the preview's own routes (`preview`) or the account's: null when the API no longer
 * has it. Waits out a lost connection while the app is in front, as any followed job does.
 */
function finishedJob(jobId: string, preview: boolean): Promise<TranscriptionJob | null> {
  return new Promise((resolve) => {
    let settled = false;
    let stop: (() => void) | null = null;
    const settle = (job: TranscriptionJob | null) => {
      if (settled) return;
      settled = true;
      stop?.();
      resolve(job);
    };
    stop = watchJob(
      jobId,
      {
        onJob: (job) => {
          if (isTerminalStatus(job.status)) settle(job);
        },
        onReadFailed: (e) => {
          if ((e as AxiosError)?.response?.status === 404) settle(null);
        },
      },
      { preview },
    );
    if (settled) stop();
  });
}
