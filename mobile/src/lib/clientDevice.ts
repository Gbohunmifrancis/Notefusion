/** The exact device for the API's sign-in alerts, sent as X-Client-Device on /api/auth/ and /api/admin/ calls only. */
export interface DeviceInfo {
  app?: string | null;
  os?: string | null;
  osVersion?: string | null;
  maker?: string | null;
  model?: string | null;
}

const MAX = 300;
const clean = (v: string | null | undefined) => (v ?? '').replace(/[;=]/g, ' ').replace(/\s+/g, ' ').replace(/[^\x20-\x7E]/g, '').trim();

export function clientDeviceHeader(i: DeviceInfo): string {
  const parts: string[] = [];
  const add = (k: string, v: string | null | undefined) => {
    const c = clean(v);
    if (c) parts.push(`${k}=${c}`);
  };
  add('app', i.app);
  add('os', i.os);
  add('osVersion', i.osVersion);
  add('maker', i.maker);
  add('model', i.model);
  return parts.join('; ').slice(0, MAX);
}

export function sendsClientDevice(path: string | undefined): boolean {
  return !!path && (path.startsWith('/api/auth/') || path.startsWith('/api/admin/'));
}
