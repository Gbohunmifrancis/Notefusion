/**
 * The console's colour icons: Icons8's Fluency set (https://icons8.com, free with a link back, which the sidebar's foot
 * carries), kept as 48 px PNGs in public/icons8/ so they are served from the console itself (its content policy allows
 * images from itself) and look the same in Day and Night. Lucide's line icons stay for the small controls (chevrons,
 * close, play): a colour icon there would shout.
 *
 * To add one: find it with the Icons8 search, download https://img.icons8.com/fluency/48/<name>.png into
 * public/icons8/ (a "--v2" suffix dropped from the file name), and name it here.
 */

export type Icon8Name =
  | "activity"
  | "bank-card-back-side"
  | "cash-register"
  | "chat"
  | "choir"
  | "combo-chart"
  | "conference-call"
  | "control-panel"
  | "dashboard-layout"
  | "discount"
  | "export"
  | "flag"
  | "heart-with-pulse"
  | "hourglass"
  | "human-footprints"
  | "light"
  | "mail"
  | "megaphone"
  | "microphone"
  | "music-library"
  | "musical-notes"
  | "news"
  | "notepad"
  | "online"
  | "popular-topic"
  | "positive-dynamic"
  | "radio"
  | "scales"
  | "scroll"
  | "search"
  | "search-in-browser"
  | "security-shield-green"
  | "settings"
  | "sheet-music"
  | "shopping-cart"
  | "sparkling"
  | "statistics"
  | "video-playlist"
  | "webhook"
  | "whatsapp";

export function Icon8({
  name,
  size = 20,
  className,
}: {
  name: Icon8Name | string;
  size?: number;
  className?: string;
}) {
  return (
    // A plain <img>: a 1-6 KB local PNG at a fixed size gains nothing from next/image (and the export has no optimiser).
    <img
      src={`/icons8/${name}.png`}
      alt=""
      aria-hidden="true"
      width={size}
      height={size}
      draggable={false}
      className={className}
      style={{ width: size, height: size }}
    />
  );
}

/** Which icon each console page wears: its nav row, its page header and the command menu. */
export const PAGE_ICONS: Record<string, Icon8Name> = {
  "/": "dashboard-layout",
  "/support": "chat",
  "/users": "conference-call",
  "/transcriptions": "musical-notes",
  "/activity": "activity",
  "/sessions": "video-playlist",
  "/feedback": "popular-topic",
  "/waitlist": "hourglass",
  "/advisor": "light",
  "/insights": "combo-chart",
  "/growth": "positive-dynamic",
  "/traffic": "human-footprints",
  "/seo": "search-in-browser",
  "/export": "export",
  "/practice": "microphone",
  "/listen": "radio",
  "/whatsapp": "whatsapp",
  "/notes": "notepad",
  "/music": "musical-notes",
  "/engine": "control-panel",
  "/hymns": "music-library",
  "/payments": "bank-card-back-side",
  "/checkouts": "shopping-cart",
  "/offers": "discount",
  "/choir-leads": "choir",
  "/ledger": "scales",
  "/webhooks": "webhook",
  "/blog": "news",
  "/blog-analytics": "statistics",
  "/inbox": "mail",
  "/social": "megaphone",
  "/studio": "sheet-music",
  "/status": "online",
  "/health": "heart-with-pulse",
  "/security": "security-shield-green",
  "/flags": "flag",
  "/audit-log": "scroll",
  "/settings": "settings",
};

/** The icon of the page at `pathname` (a sub-page wears its section's), or null. */
export function iconForPath(pathname: string): Icon8Name | null {
  if (PAGE_ICONS[pathname]) return PAGE_ICONS[pathname]!;
  const section = Object.keys(PAGE_ICONS)
    .filter((to) => to !== "/" && pathname.startsWith(`${to}/`))
    .sort((a, b) => b.length - a.length)[0];
  return section ? PAGE_ICONS[section]! : null;
}
