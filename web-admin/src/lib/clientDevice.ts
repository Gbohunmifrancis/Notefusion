/** The exact device for the API's sign-in alerts: Chrome's client hints as X-Client-Device (sent on /api/auth/ and /api/admin/ only).
 *  Mirrors web-site/assets/client-device.js. */
export interface DeviceHints {
  fullVersionList?: { brand: string; version: string }[];
  platform?: string;
  platformVersion?: string;
  model?: string;
}

const MAX = 300;
const clean = (v: string | undefined) => (v ?? "").replace(/[;=]/g, " ").replace(/\s+/g, " ").replace(/[^\x20-\x7E]/g, "").trim();

export function hintsHeader(h: DeviceHints): string | null {
  const found = (h.fullVersionList ?? []).find((b) => b.brand && b.brand !== "Chromium" && !(b.brand.includes("Not") && b.brand.includes("Brand")));
  const parts: string[] = [];
  const add = (k: string, v: string | undefined) => {
    const c = clean(v);
    if (c) parts.push(`${k}=${c}`);
  };
  if (found) {
    add("browser", found.brand);
    add("browserVersion", found.version);
  }
  add("platform", h.platform);
  add("platformVersion", h.platformVersion);
  add("model", h.model);
  const out = parts.join("; ");
  return out ? out.slice(0, MAX) : null;
}

interface UserAgentData extends DeviceHints {
  getHighEntropyValues?: (hints: string[]) => Promise<DeviceHints>;
}

let held: string | null = null;
let started = false;

/** Reads the browser's hints once; clientDeviceHeader() is null until they arrive and where there are none. */
export function startClientDevice(): void {
  if (started || typeof navigator === "undefined") return;
  started = true;
  const uad = (navigator as Navigator & { userAgentData?: UserAgentData }).userAgentData;
  if (!uad?.getHighEntropyValues) return;
  uad
    .getHighEntropyValues(["model", "platformVersion", "fullVersionList"])
    .then((v) => {
      held = hintsHeader({ ...v, ...(uad.platform !== undefined ? { platform: uad.platform } : {}) });
    })
    .catch(() => {});
}

export function clientDeviceHeader(): string | null {
  startClientDevice();
  return held;
}
