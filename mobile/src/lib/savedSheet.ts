/**
 * Option A (board 12): every finished transcription is filed in the Library by the server the moment its job
 * finishes. The words the phone puts around such a sheet. Pure.
 */

/** What kind of take a result was, for the line under its title: "Hummed", "Song", "Choir", "Chords". */
export function takeKind(result: {
  separated?: boolean | null;
  partsSource?: string | null;
  chordsSource?: string | null;
}): string {
  if (result.partsSource === "heard") return "Choir";
  if (result.separated) return "Song";
  if (result.chordsSource === "heard") return "Chords";
  return "Hummed";
}

/** Over Home's or the Library's rows when reading the list again failed: they are what was read before. */
export const REFRESH_FAILED = "Couldn't refresh your sheets just now. Pull down to try again.";

/**
 * A sheet the server filed as its job finished that its owner has not saved yet (Save to Library on the Result screen
 * marks it opened, as a rename does). The Library lists it first, under "Not saved yet" (`libraryMonths`
 * `withUnsavedFirst`), until it is saved or deleted; Home lists it among recent results for `UNSAVED_KEPT_HOURS`.
 */
export function isUnopened(sheet: { savedAutomatically?: boolean; openedAtUtc?: string | null }): boolean {
  return !!sheet.savedAutomatically && !sheet.openedAtUtc;
}

/** How long an unsaved result stays among Home's recent ones. */
export const UNSAVED_KEPT_HOURS = 24;

/** An unsaved result still young enough for Home's recent rows. */
export function unsavedStillShown(sheet: { createdAtUtc: string }, now: number = Date.now()): boolean {
  const at = Date.parse(/(Z|[+-]\d\d:?\d\d)$/i.test(sheet.createdAtUtc) ? sheet.createdAtUtc : `${sheet.createdAtUtc}Z`);
  return Number.isFinite(at) && now - at < UNSAVED_KEPT_HOURS * 3_600_000;
}

/**
 * "6:42pm", "6pm": the 12-hour clock `freeWeek`'s reset line uses ("Friday 6pm"), so the app never writes a time
 * two ways. Repeated here so this file keeps no imports.
 */
function clock(d: Date): string {
  const h = d.getHours();
  const m = d.getMinutes();
  return `${h % 12 || 12}${m ? `:${String(m).padStart(2, "0")}` : ""}${h < 12 ? "am" : "pm"}`;
}

const SHORT_MONTHS = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];

/**
 * "Not saved · 6:42pm", on the phone's clock. A date with no zone is the API's UTC (`sheetMeta.parseUtc`'s
 * rule, repeated here so this file keeps no imports), never the phone's local time. Past the day Home shows it for
 * (the Library's "Not saved yet" keeps it longer) the time alone says nothing, so the day is given: "Not saved · 4 Nov".
 */
export function autoSavedLine(createdAtUtc: string, now: number = Date.now()): string {
  const d = new Date(/(Z|[+-]\d\d:?\d\d)$/i.test(createdAtUtc) ? createdAtUtc : `${createdAtUtc}Z`);
  const recent = unsavedStillShown({ createdAtUtc }, now);
  const year = d.getFullYear() === new Date(now).getFullYear() ? "" : ` ${d.getFullYear()}`;
  return `Not saved · ${recent ? clock(d) : `${d.getDate()} ${SHORT_MONTHS[d.getMonth()]}${year}`}`;
}

/**
 * An unsaved result's line in a recent row, under its opening (board n-ux-low Q4g): "Not saved · 5:10pm", and on
 * "All" its folder too ("… · Choir"), as the day line names it on every other row.
 */
export function autoSavedRowLine(
  sheet: { createdAtUtc: string; folder?: string | null },
  withFolder: boolean,
  now: number = Date.now(),
): string {
  return [autoSavedLine(sheet.createdAtUtc, now), withFolder ? sheet.folder : null].filter(Boolean).join(" · ");
}

/**
 * The folder a typed name files into: an existing folder spelt any other case ("sunday choir" for "Sunday choir")
 * is that folder, in its own spelling, so one folder never splits in two. Otherwise the name as typed, trimmed.
 */
export function folderNamed(typed: string, folders: readonly string[]): string {
  const name = typed.trim();
  const key = name.toLowerCase();
  return folders.find((f) => f.trim().toLowerCase() === key) ?? name;
}

/**
 * What a move to a folder says once it is done: "Moved to Sunday choir", "3 sheets moved to Sunday choir", "Taken out
 * of its folder". A haptic alone left no word on screen that it worked.
 */
export function filedToast(count: number, folder: string | null): string {
  if (folder) return count === 1 ? `Moved to ${folder}` : `${count} sheets moved to ${folder}`;
  return count === 1 ? "Taken out of its folder" : `${count} sheets taken out of their folders`;
}

/** What sharing with the choir (or taking a sheet back out) says once it is done. */
export function choirToast(count: number, share: boolean): string {
  if (share) return count === 1 ? "Shared with your choir" : `${count} sheets shared with your choir`;
  return count === 1 ? "Taken out of the choir library" : `${count} sheets taken out of the choir library`;
}

/** What "Keep offline" (or undoing it) says once it is done: a haptic alone left no word that it worked. */
export function offlineToast(keep: boolean): string {
  return keep ? "Kept on this phone for offline use" : "No longer kept on this phone";
}

/** What Stop sharing says once the link is off. */
export const SHARING_STOPPED = "Sharing stopped: the link no longer opens this sheet";
