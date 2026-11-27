import { dirAt, fileExists, keepAudio, listDir, readText, removeDir, removeFile, removeUri, writeText } from "./blobStore";
import type { QueuedOptions, QueuedSend } from "./sendQueue";
import { stillKept } from "./trimWindow";

/**
 * Pro's Trim needs the recording, and the server deletes its copy after each job: so a take's audio is kept on the
 * phone for 24 hours after its job is done (`KEEP_MS`), keyed by that job's id, instead of being deleted with the take
 * (`lib/outbox` hands it here). Kept in `offline/trim/<account>/` beside an `index.json`; swept when the account is
 * bound and whenever a take is added, and deleted with the account's other local data at sign-out (`clearTrimTakes`).
 * A trim's own job points at the same file (`aliasTrimTake`), so the new sheet can be trimmed again; a file goes once
 * no entry names it.
 */
export interface TrimTake {
  jobId: string;
  fileUri: string;
  fileName: string;
  opts: QueuedOptions;
  /** When the take's job was done: the 24 hours run from here (an alias keeps its original's). */
  keptAt: number;
}

const INDEX = "index.json";
let userId: string | null = null;
let entries: TrimTake[] = [];

const dir = (id = userId!) => dirAt("trim", id);

/** A photo, a PDF or a score file is read off the page: nothing to trim, so never kept. */
const isPage = (name: string) => /\.(jpe?g|png|webp|pdf|musicxml|xml|mxl|midi?|abc)$/i.test(name);

function save(): void {
  if (!userId) return;
  writeText(dir(), INDEX, JSON.stringify(entries));
}

/** Deletes entries past their 24 hours, and any kept file no entry names any more. */
function sweep(now = Date.now()): void {
  const { keep, drop } = stillKept(entries.filter((e) => fileExists(e.fileUri)), now);
  entries = keep;
  const named = new Set(keep.map((e) => e.fileUri));
  for (const e of drop) if (!named.has(e.fileUri)) removeUri(e.fileUri);
  if (userId) {
    for (const name of listDir(dir()).files) {
      if (name === INDEX) continue;
      if (![...named].some((uri) => uri.endsWith(`/${name}`))) removeFile(dir(), name);
    }
  }
  save();
}

/** This account's kept takes (another account's are deleted: not this person's), swept. Called by `bindOutbox`. */
export async function bindTrimTakes(id: string | null): Promise<void> {
  userId = id;
  entries = [];
  if (!id) return;
  for (const other of listDir(dirAt("trim")).dirs.filter((d) => d !== id)) removeDir(dirAt("trim", other));
  try {
    const raw = await readText(dir(id), INDEX);
    const read = raw ? (JSON.parse(raw) as TrimTake[]) : [];
    if (userId !== id) return;
    entries = Array.isArray(read) ? read.filter((e) => e && e.jobId && e.fileUri) : [];
  } catch {
    entries = [];
  }
  sweep();
}

/** Sign-out: every kept take goes with the account's other local data. */
export function clearTrimTakes(): void {
  removeDir(dirAt("trim"));
  entries = [];
  userId = null;
}

/**
 * A finished take's audio, moved here instead of deleted (the outbox calls it as its job is done or opened). Nothing
 * for a page, a take with no job, or audio already gone. True when it was kept.
 */
export function keepForTrim(take: QueuedSend, now = Date.now()): boolean {
  if (!userId || take.userId !== userId || !take.jobId || isPage(take.fileName) || !fileExists(take.fileUri)) return false;
  if (entries.some((e) => e.jobId === take.jobId)) return true;
  const ext = take.fileName.includes(".") ? take.fileName.slice(take.fileName.lastIndexOf(".")) : ".m4a";
  const kept = keepAudio(take.fileUri, dir(), `${take.jobId.replace(/[^A-Za-z0-9_-]/g, "")}${/^\.[A-Za-z0-9]{1,8}$/.test(ext) ? ext : ".m4a"}`);
  if (!kept) return false;
  entries = [...entries, { jobId: take.jobId, fileUri: kept.uri, fileName: take.fileName, opts: take.opts, keptAt: now }];
  sweep(now);
  return true;
}

/** The kept take behind a job, while its file is here and its 24 hours last; null otherwise. */
export function trimTakeFor(jobId: string | null | undefined, now = Date.now()): TrimTake | null {
  if (!jobId) return null;
  const e = entries.find((x) => x.jobId === jobId);
  return e && stillKept([e], now).keep.length && fileExists(e.fileUri) ? e : null;
}

/** A trim's own job reads the same recording: it can be trimmed again, until the original's 24 hours are up. */
export function aliasTrimTake(jobId: string, from: TrimTake): void {
  if (!userId || entries.some((e) => e.jobId === jobId)) return;
  entries = [...entries, { ...from, jobId }];
  save();
}
