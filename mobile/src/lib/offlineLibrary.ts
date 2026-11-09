import { useEffect, useState } from "react";
import AsyncStorage from "@react-native-async-storage/async-storage";
import { libraryApi } from "../api/endpoints";
import { toApiError } from "../api/client";
import type { SavedTranscription } from "../api/types";
import { dirAt, fileExists, readText, removeDir, removeFile, uriIn, writeBytes, writeText } from "./blobStore";
import { dataSaverOn } from "./dataSaver";
import { LIBRARY_FRESH_MS, freshness } from "./freshness";
import { onJobEnded } from "./jobStream";
import { onTakeChange } from "./outbox";
import { isNetworkCode, onReachability } from "./reachability";
import { onSheetEvent } from "./sheetEvents";
import {
  backingEvictionPlan,
  canOpenFromCache,
  emptyIndex,
  evictionPlan,
  indexOwner,
  mergeEdit,
  parseIndex,
  syncPlan,
  usage,
  wantsBackingCopy,
  withBacking,
  withOpened,
  withPin,
  withSheet,
  withStale,
  withoutBackings,
  withoutSheets,
  type CacheIndex,
  type Usage,
} from "./sheetCache";
import { logAnalyticsEvent } from "./analytics";

/**
 * The offline library: saved sheets kept on the phone so the Library and a sheet open with no
 * connection (playback, practice, solfa and staff are all local). The rules are in `sheetCache.ts`;
 * this module reads and writes:
 *
 *   documents/offline/sheets/<userId>/<id>.json   each sheet as the API returned it
 *   documents/offline/sheets/<userId>/<id>.backing.mp3   its song's backing, for a sheet from the owner's own upload
 *   documents/offline/sheets/<userId>/_list.json  the library list, for the Library and Home
 *   AsyncStorage "nf.offline.index"               the index: sizes, pins, keep-all, the account
 *
 * A copy is written whenever a sheet is opened or saved, or an edit comes back (via
 * `sheetEvents`), and refreshed quietly by `syncOfflineLibrary` when the API answers again. A failed
 * refresh changes nothing on the phone. Signing out deletes it all; a different account signing in
 * finds the index is not theirs and the old copies are deleted before anything is shown.
 */

const INDEX_KEY = "nf.offline.index";
const LIST_FILE = "_list.json";

function backingFile(id: string): string {
  return `${id}.backing.mp3`;
}

/** A sheet's copy and its backing leave together. */
function removeCopies(ids: readonly string[]): void {
  for (const id of ids) {
    removeFile(sheetsDir(), `${id}.json`);
    removeFile(sheetsDir(), backingFile(id));
  }
}

/** The automatic copies' backings past their own room go; their sheets stay. */
function trimBackings(): void {
  const drop = backingEvictionPlan(index!);
  for (const id of drop) removeFile(sheetsDir(), backingFile(id));
  index = withoutBackings(index!, drop);
}

let userId: string | null = null;
let index: CacheIndex | null = null;
let chain: Promise<unknown> = Promise.resolve();
/**
 * The list as the API last gave it, good for 45 s (`lib/freshness`): Home and the Library both read it on every
 * visit, and a tab tapped twice in a minute asked the server for the same list twice. In memory only.
 */
const listFresh = freshness(LIBRARY_FRESH_MS);
let lastList: SavedTranscription[] | null = null;
let listAsk: { asked: number; load: Promise<LibraryLoad> } | null = null;

/** Another account, or none: nothing read for the last one is shown or reused. */
function forgetList(): void {
  lastList = null;
  listAsk = null;
  listFresh.stale();
}
const listeners = new Set<() => void>();

function sheetsDir(id = userId!) {
  return dirAt("sheets", id);
}

function notify(): void {
  for (const fn of listeners) fn();
}

/** Runs index changes one at a time, so two writes never race each other's read. */
function serial<T>(fn: () => Promise<T>): Promise<T> {
  const next = chain.then(fn, fn);
  chain = next.catch(() => undefined);
  return next;
}

async function persist(): Promise<void> {
  if (!index) return;
  await AsyncStorage.setItem(INDEX_KEY, JSON.stringify(index)).catch(() => undefined);
  notify();
}

/**
 * Binds the cache to the signed-in account (AuthProvider calls this). A stored index that belongs to
 * another account is deleted with its files, so nobody sees the last person's songs.
 */
export function bindOfflineLibrary(id: string | null): Promise<void> {
  return serial(async () => {
    if (id === userId && index) return;
    userId = id;
    index = null;
    forgetList();
    if (!id) {
      notify();
      return;
    }
    const raw = await AsyncStorage.getItem(INDEX_KEY).catch(() => null);
    const owner = indexOwner(raw);
    if (owner && owner !== id) removeDir(dirAt("sheets", owner));
    index = parseIndex(raw, id);
    await persist();
  });
}

/** Sign-out: every copy, the list and the index go. (The send queue and hymn pack clear their own.) */
export function clearOfflineLibrary(): Promise<void> {
  return serial(async () => {
    removeDir(dirAt("sheets"));
    await AsyncStorage.removeItem(INDEX_KEY).catch(() => undefined);
    userId = null;
    index = null;
    forgetList();
    notify();
  });
}

function ready(): CacheIndex | null {
  return userId && index ? index : null;
}

/** The library list as last fetched, or null when there is none for this account. */
export async function cachedLibraryList(): Promise<SavedTranscription[] | null> {
  await chain.catch(() => undefined);
  if (!ready()) return null;
  const text = await readText(sheetsDir(), LIST_FILE);
  if (!text) return null;
  try {
    const list = JSON.parse(text) as SavedTranscription[];
    return Array.isArray(list) ? list : null;
  } catch {
    return null;
  }
}

export async function cachedSheet(id: string): Promise<SavedTranscription | null> {
  await chain.catch(() => undefined);
  if (!ready() || !index!.entries[id]) return null;
  const text = await readText(sheetsDir(), `${id}.json`);
  if (!text) return null;
  try {
    return JSON.parse(text) as SavedTranscription;
  } catch {
    return null;
  }
}

/** Writes one sheet's copy and records it; then trims the automatic copies to their room. */
function storeSheet(sheet: SavedTranscription, opts: { opened?: boolean; stale?: boolean } = {}): void {
  if (!ready() || !sheet.notes) return;
  const bytes = writeText(sheetsDir(), `${sheet.id}.json`, JSON.stringify(sheet));
  if (bytes === 0) return;
  const hadBacking = (index!.entries[sheet.id]?.backingBytes ?? 0) > 0;
  let next = withSheet(index!, sheet, bytes, Date.now(), { opened: opts.opened });
  // The sheet no longer has a backing (the server says so): the file beside it goes.
  if (hadBacking && !next.entries[sheet.id]?.backingBytes) removeFile(sheetsDir(), backingFile(sheet.id));
  if (opts.stale) next = withStale(next, sheet.id);
  const drop = evictionPlan(next);
  removeCopies(drop);
  index = withoutSheets(next, drop);
  trimBackings();
}

export function rememberSheet(sheet: SavedTranscription, opts: { opened?: boolean } = {}): Promise<void> {
  return serial(async () => {
    storeSheet(sheet, opts);
    await persist();
  });
}

function rememberList(list: readonly SavedTranscription[]): Promise<void> {
  return serial(async () => {
    if (!ready()) return;
    writeText(sheetsDir(), LIST_FILE, JSON.stringify(list));
  });
}

export interface LibraryLoad {
  items: SavedTranscription[];
  /** True when the API could not be reached and these are the phone's copies. */
  offline: boolean;
}

/**
 * The library list: from the API when it answers (and kept for next time, with a quiet refresh of
 * the copies behind it), else the list as last seen. Throws only when there is neither.
 *
 * A list read in the last 45 s is handed back without asking, unless something changed since (a save, a rename, a
 * delete, a finished take or job: the listeners at the foot of this file) or `force` says to ask anyway (a pull
 * to refresh, Try again). Two screens asking at once share one request.
 */
export function loadLibraryList(opts: { force?: boolean } = {}): Promise<LibraryLoad> {
  if (opts.force) listFresh.stale();
  if (lastList && listFresh.fresh()) return Promise.resolve({ items: lastList, offline: false });
  const asked = listFresh.asking();
  if (listAsk?.asked === asked) return listAsk.load;
  const load = readLibraryList(asked).finally(() => {
    if (listAsk?.load === load) listAsk = null;
  });
  listAsk = { asked, load };
  return load;
}

async function readLibraryList(asked: number): Promise<LibraryLoad> {
  try {
    const items = await libraryApi.list();
    // Kept only if nothing changed while it was read (a save, a delete, another account): it may be the old list.
    if (asked === listFresh.asking()) {
      lastList = items;
      listFresh.answered(asked);
    }
    void rememberList(items).then(() => scheduleSync(items));
    return { items, offline: false };
  } catch (e) {
    if (!isNetworkCode(toApiError(e).code)) throw e;
    const cached = await cachedLibraryList();
    if (!cached) throw e;
    return { items: cached, offline: true };
  }
}

export interface SheetLoad {
  sheet: SavedTranscription;
  /** True when the API could not be reached and the copy was used. */
  offline: boolean;
}

/**
 * One saved sheet with its notes. An unchanged copy opens at once with no download (on a slow
 * connection that is most of the wait); a changed one is fetched and kept; a failed fetch falls back
 * to the copy. Throws only when there is no copy and the API cannot give one.
 */
export async function loadSheet(row: SavedTranscription): Promise<SheetLoad> {
  await chain.catch(() => undefined);
  const entry = ready()?.entries[row.id];
  if (canOpenFromCache(entry, row)) {
    const copy = await cachedSheet(row.id);
    if (copy) {
      void serial(async () => {
        if (!ready()) return;
        index = withOpened(index!, row.id, Date.now());
        await persist();
      });
      return { sheet: copy, offline: false };
    }
  }
  try {
    const sheet = await libraryApi.get(row.id);
    void rememberSheet(sheet, { opened: true });
    return { sheet, offline: false };
  } catch (e) {
    if (!isNetworkCode(toApiError(e).code)) throw e;
    const copy = await cachedSheet(row.id);
    if (!copy) throw e;
    void logAnalyticsEvent("offline_sheet_opened");
    return { sheet: copy, offline: true };
  }
}

/** "Keep offline" on one sheet. A sheet not copied yet is fetched first, so this needs a connection then. */
export async function setSheetPinned(id: string, pinned: boolean): Promise<void> {
  if (pinned && !ready()?.entries[id]) {
    const sheet = await libraryApi.get(id);
    await rememberSheet(sheet);
  }
  await serial(async () => {
    if (!ready()) return;
    index = withPin(index!, id, pinned);
    if (!pinned) {
      const drop = evictionPlan(index);
      removeCopies(drop);
      index = withoutSheets(index, drop);
      trimBackings();
    }
    await persist();
  });
  void logAnalyticsEvent(pinned ? "sheet_kept_offline" : "sheet_unkept_offline");
  // Kept offline: the song's backing comes down beside it, so the band plays with no signal too (board O3, 5).
  if (pinned) void fetchKeptBacking(id);
}

/** Settings → "Keep all saved sheets offline". Turning it on fetches what is missing in the background. */
export async function setKeepAllOffline(on: boolean): Promise<void> {
  await serial(async () => {
    if (!ready()) return;
    index = { ...index!, keepAll: on };
    if (!on) {
      const drop = evictionPlan(index);
      removeCopies(drop);
      index = withoutSheets(index, drop);
      trimBackings();
    }
    await persist();
  });
  void logAnalyticsEvent("keep_all_offline", { on });
  if (on) void syncOfflineLibrary();
}

/** Settings → "Clear offline copies": everything but the pinned sheets; keep-all goes off. */
export async function clearAutomaticCopies(): Promise<void> {
  await serial(async () => {
    if (!ready()) return;
    const drop = Object.values(index!.entries).filter((e) => !e.pinned).map((e) => e.id);
    removeCopies(drop);
    index = { ...withoutSheets(index!, drop), keepAll: false };
    await persist();
  });
  void logAnalyticsEvent("offline_cache_cleared");
}

/**
 * The song's backing kept beside a sheet's copy, as a file uri, or null when there is none on the phone. Plays with
 * no connection (board O3, 5).
 */
export async function keptBacking(id: string): Promise<string | null> {
  await chain.catch(() => undefined);
  const entry = ready()?.entries[id];
  if (!entry || !((entry.backingBytes ?? 0) > 0)) return null;
  const uri = uriIn(sheetsDir(), backingFile(id));
  return fileExists(uri) ? uri : null;
}

/**
 * Keeps a song's backing beside its sheet's copy, after the Result fetched it to play: for a kept sheet always, for
 * an automatic copy within the backings' own room (the oldest-opened go first). Resolves to the kept file's uri, or
 * null when it was not kept (no copy of the sheet, no room, the disk full); the caller then plays it from the cache.
 */
export function rememberBacking(id: string, bytes: Uint8Array): Promise<string | null> {
  return serial(async () => {
    if (!ready() || !index!.entries[id] || bytes.byteLength === 0) return null;
    const written = writeBytes(sheetsDir(), backingFile(id), bytes);
    if (!written) return null;
    index = withBacking(index!, id, written.bytes);
    trimBackings();
    await persist();
    return (index!.entries[id]?.backingBytes ?? 0) > 0 ? written.uri : null;
  });
}

/**
 * Fetches a kept sheet's backing when it should be on the phone and is not (sheetCache `wantsBackingCopy`): after
 * "Keep offline", and on each sync for kept sheets. A failure leaves it for the next time; `quiet: false` lets a
 * network failure stop the sync that called it.
 */
async function fetchKeptBacking(id: string, opts: { quiet?: boolean } = {}): Promise<void> {
  try {
    const ix = ready();
    if (!ix || !wantsBackingCopy(ix.entries[id], ix, dataSaverOn())) return;
    const bytes = await libraryApi.backing(id);
    await rememberBacking(id, bytes);
  } catch (e) {
    if (opts.quiet === false && isNetworkCode(toApiError(e).code)) throw e;
    // Gone on the server, or out of reach: the sheet still opens, and the Result fetches it at its first Play.
  }
}

let syncing: Promise<void> | null = null;
let lastSyncAt = 0;
const SYNC_MIN_GAP_MS = 60_000;

function scheduleSync(list: readonly SavedTranscription[]): void {
  if (Date.now() - lastSyncAt < SYNC_MIN_GAP_MS) return;
  void syncOfflineLibrary(list);
}

/**
 * Brings the copies level with the server: re-reads changed, stale and week-old kept sheets, fills in
 * keep-all, drops sheets deleted elsewhere. One sheet at a time, and it stops at the first network
 * failure — a refresh that fails leaves the copy exactly as it was.
 */
export function syncOfflineLibrary(list?: readonly SavedTranscription[]): Promise<void> {
  if (syncing) return syncing;
  // Cleared by `.finally`, which always runs after this assignment — a body that returns before its
  // first await would otherwise clear the flag first and leave it set for good.
  syncing = (async () => {
    lastSyncAt = Date.now();
    try {
      if (!ready()) return;
      const fresh = list ?? (await libraryApi.list());
      if (!list) await rememberList(fresh);
      const plan = syncPlan(index!, fresh, Date.now());
      if (plan.drop.length) {
        await serial(async () => {
          removeCopies(plan.drop);
          index = withoutSheets(index!, plan.drop);
          await persist();
        });
      }
      for (const id of plan.fetch) {
        if (!ready()) return;
        const sheet = await libraryApi.get(id);
        await serial(async () => {
          storeSheet(sheet);
          await persist();
        });
      }
      // Kept sheets' backings, one at a time after the sheets themselves (never on Data saver).
      const ix = ready();
      const wanting = ix ? Object.values(ix.entries).filter((e) => wantsBackingCopy(e, ix, dataSaverOn())) : [];
      for (const e of wanting) {
        if (!ready()) return;
        await fetchKeptBacking(e.id, { quiet: false });
      }
    } catch {
      // Offline again, or the server said no: the copies stand as they were.
    }
  })().finally(() => {
    syncing = null;
  });
  return syncing;
}

// Library writes confirmed by the API keep the copies level, including while offline-capable screens
// are not mounted. A whole sheet replaces the copy; an edit without its notes updates the row and
// marks the copy stale so the rest is re-read later.
onSheetEvent((e) => {
  listFresh.stale();
  if (e.type === "changed") return;
  if (e.type === "removed") {
    void (async () => {
      // The kept list too, so an offline Library never offers a sheet that was deleted.
      const list = await cachedLibraryList();
      await serial(async () => {
        if (!ready()) return;
        removeCopies([e.id]);
        if (list) writeText(sheetsDir(), LIST_FILE, JSON.stringify(list.filter((s) => s.id !== e.id)));
        index = withoutSheets(index!, [e.id]);
        await persist();
      });
    })();
    return;
  }
  void (async () => {
    const cached = await cachedSheet(e.sheet.id);
    await serial(async () => {
      if (!ready()) return;
      if (!cached) {
        // A new save is "saved", so it is kept like an opened sheet.
        if (e.sheet.notes) storeSheet(e.sheet, { opened: true });
      } else {
        const { sheet, complete } = mergeEdit(cached, e.sheet);
        storeSheet(sheet, { stale: !complete });
      }
      await persist();
    });
  })();
});

// A finished take or job is a new sheet in the list (the server files it as the job settles): read it afresh.
onTakeChange((_before, after) => {
  if (after.status === "done") listFresh.stale();
});
onJobEnded(() => listFresh.stale());

// Back online: refresh quietly.
onReachability((s) => {
  if (s === "online" && Date.now() - lastSyncAt >= SYNC_MIN_GAP_MS) void syncOfflineLibrary();
});

export interface OfflineState {
  usage: Usage;
  keepAll: boolean;
  pinned: ReadonlySet<string>;
  cached: ReadonlySet<string>;
}

function snapshot(): OfflineState {
  const ix = ready() ?? emptyIndex("");
  return {
    usage: usage(ix),
    keepAll: ix.keepAll,
    pinned: new Set(Object.values(ix.entries).filter((e) => e.pinned).map((e) => e.id)),
    cached: new Set(Object.keys(ix.entries)),
  };
}

/** Pins, keep-all and the space used, as React state. */
export function useOfflineLibrary(): OfflineState {
  const [state, setState] = useState<OfflineState>(snapshot);
  useEffect(() => {
    const fn = () => setState(snapshot());
    listeners.add(fn);
    fn();
    return () => {
      listeners.delete(fn);
    };
  }, []);
  return state;
}
