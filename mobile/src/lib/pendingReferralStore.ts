import AsyncStorage from "@react-native-async-storage/async-storage";
import { normaliseReferralCode } from "./referralCode";

const KEY = "nf.pendingReferral";
/** A referral code outlives the session it arrived in for a month, like the website's remembered link. */
const TTL_MS = 30 * 24 * 60 * 60 * 1000;

export interface PendingReferral {
  code: string;
  savedAt: number;
}

/** The code still good now; an expired one is forgotten on the way. */
export function readPendingReferral(raw: string | null, now: number): PendingReferral | null {
  if (!raw) return null;
  try {
    const parsed = JSON.parse(raw) as Partial<PendingReferral>;
    const code = normaliseReferralCode(typeof parsed.code === "string" ? parsed.code : null);
    if (!code || typeof parsed.savedAt !== "number" || now - parsed.savedAt > TTL_MS) return null;
    return { code, savedAt: parsed.savedAt };
  } catch {
    return null;
  }
}

/**
 * The referral code a link brought while its singer had no account yet, kept until they sign
 * up (by email or by Google) or the month runs out. Best-effort, like the onboarding flag:
 * losing it costs the referrer a free week, nothing worse, and the code is public by design.
 */
export const pendingReferralStore = {
  async read(): Promise<PendingReferral | null> {
    try {
      const raw = await AsyncStorage.getItem(KEY);
      const pending = readPendingReferral(raw, Date.now());
      if (raw && !pending) AsyncStorage.removeItem(KEY).catch(() => undefined);
      return pending;
    } catch {
      return null;
    }
  },
  save(code: string): void {
    const pending: PendingReferral = { code, savedAt: Date.now() };
    AsyncStorage.setItem(KEY, JSON.stringify(pending)).catch(() => undefined);
  },
  clear(): void {
    AsyncStorage.removeItem(KEY).catch(() => undefined);
  },
};
