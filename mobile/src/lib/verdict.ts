/**
 * "How did this transcription come out?" under a result, as the web asks it (web-site/app/index.html `#r-verdict`): Spot on
 * sends at once; Close or Off asks what was off (one issue) and an optional note. The API keeps one verdict per account and
 * job (`UserFeedback.JudgeTranscription`), and the engine tunes itself from them (`EngineTuner`). Pure: the screen asks
 * and sends; the jobs answered are remembered on the phone so it is never asked twice.
 */

export type Verdict = 5 | 3 | 1;

export type VerdictIssue = "notes" | "key" | "rhythm" | "missing" | "other";

export const VERDICTS: { value: Verdict; label: string }[] = [
  { value: 5, label: "Spot on" },
  { value: 3, label: "Close" },
  { value: 1, label: "Off" },
];

export const VERDICT_ISSUES: { value: VerdictIssue; label: string }[] = [
  { value: "notes", label: "Wrong notes" },
  { value: "key", label: "Wrong doh" },
  { value: "rhythm", label: "Rhythm or timing" },
  { value: "missing", label: "Notes missing" },
  { value: "other", label: "Something else" },
];

/** Jobs remembered as answered (the newest kept). */
export const ANSWERED_KEEP = 200;

/** The API's body for a verdict: Spot on carries no issue or note. */
export function verdictBody(jobId: string, verdict: Verdict, issue: VerdictIssue | null, note: string, appVersion?: string) {
  const spotOn = verdict === 5;
  const message = note.trim();
  return {
    kind: "transcription" as const,
    rating: verdict,
    category: spotOn ? undefined : issue ?? undefined,
    message: spotOn || !message ? undefined : message.slice(0, 2000),
    jobId,
    client: "app" as const,
    appVersion,
    screen: "Result",
  };
}

/** The answered list with this job added (newest last, at most ANSWERED_KEEP). */
export function rememberAnswered(answered: readonly string[], jobId: string): string[] {
  return [...answered.filter((id) => id !== jobId), jobId].slice(-ANSWERED_KEEP);
}

/** A stored list read back, whatever was stored. */
export function parseAnswered(raw: string | null): string[] {
  try {
    const value = raw ? JSON.parse(raw) : [];
    return Array.isArray(value) ? value.filter((v): v is string => typeof v === "string") : [];
  } catch {
    return [];
  }
}
