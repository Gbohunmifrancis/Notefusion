import AsyncStorage from "@react-native-async-storage/async-storage";
import { readLinkJob, type LinkJob } from "./linkJob";

const KEY = "nf.linkJob";

/**
 * The part of the song that was sent, with the song's length, so the job card says "0:30–1:30 of 3:40" again when the
 * screen takes the job up. Kept beside the job here (`readLinkJob` reads the job itself and nothing more).
 */
export interface KeptSection {
  start: number;
  end: number;
  duration: number;
}

function sectionIn(raw: string): KeptSection | undefined {
  try {
    const s = (JSON.parse(raw) as { section?: Record<string, unknown> }).section;
    if (!s) return undefined;
    const { start, end, duration } = s;
    const ok = (v: unknown): v is number => typeof v === "number" && Number.isFinite(v) && v >= 0;
    return ok(start) && ok(end) && ok(duration) && end > start && duration > 0 ? { start, end, duration } : undefined;
  } catch {
    return undefined;
  }
}

/**
 * The song link the Song link screen sent (`lib/linkJob`), from the API's answer until the job ends. Not a
 * credential — the job id is read with the account's own token — so AsyncStorage, and best-effort: losing it only
 * means the screen opens empty while the push still comes.
 */
export const linkJobStore = {
  /** This account's job while it is recent; anything else is forgotten on the way. */
  async read(userId: string): Promise<(LinkJob & { section?: KeptSection }) | null> {
    try {
      const raw = await AsyncStorage.getItem(KEY);
      const job = readLinkJob(raw, Date.now(), userId);
      if (raw && !job) AsyncStorage.removeItem(KEY).catch(() => undefined);
      if (!raw || !job) return job;
      const section = sectionIn(raw);
      return section ? { ...job, section } : job;
    } catch {
      return null;
    }
  },
  save(job: LinkJob, section?: KeptSection | null): void {
    AsyncStorage.setItem(KEY, JSON.stringify(section ? { ...job, section } : job)).catch(() => undefined);
  },
  clear(): void {
    AsyncStorage.removeItem(KEY).catch(() => undefined);
  },
  /** Forgets the kept job if it is this one: its sheet was opened, so "On its way" lets it go. */
  async forget(jobId: string): Promise<void> {
    try {
      const raw = await AsyncStorage.getItem(KEY);
      if (raw && (JSON.parse(raw) as { jobId?: unknown }).jobId === jobId) await AsyncStorage.removeItem(KEY);
    } catch {
      // unreadable: it is dropped on its next read
    }
  },
};
