// Site-wide constants for the generated blog and hymn pages. No dependencies: the deploy
// workflow's IndexNow step imports this file without installing anything.
import { fileURLToPath } from "node:url";
import path from "node:path";

export const ORIGIN = "https://notefusion.studio";
export const SITE_NAME = "NoteFusion";

const here = path.dirname(fileURLToPath(import.meta.url));
export const REPO_ROOT = path.resolve(here, "../../..");
export const CONTENT_DIR = path.join(REPO_ROOT, "content");
export const SITE_DIR = path.join(REPO_ROOT, "web-site");

/** Posts per page on /blog and /blog/page/N. */
export const PAGE_SIZE = 10;

/** Default social card; a post's own `cover` replaces it. 1200x630, built by tools/build-assets.py. */
export const DEFAULT_OG = { src: "/assets/og-card.jpg", width: 1200, height: 630, alt: "NoteFusion: audio to Tonic Solfa and staff notation" };

/**
 * IndexNow key. The same value is served at /<key>.txt (web-site/<key>.txt) so search engines can
 * check that a ping really comes from this site. It is not a secret: anyone can read it.
 */
export const INDEXNOW_KEY = "5a9e36b09808e88154439d37c4b945f1";

/**
 * Google AdSense is no longer on the site (Adsterra took its place on the hymn and blog pages: assets/site-ads.js,
 * layout.mjs `page({ ads })`). Kept for web-site/ads.txt's account line; nothing loads AdSense's script.
 */
export const ADSENSE_CLIENT = "ca-pub-7991425843545167";

/** Pinned engraver for the staff on hymn pages: the same file and SRI hash /app and /app/sheet load. */
export const OSMD = {
  url: "https://cdn.jsdelivr.net/npm/opensheetmusicdisplay@2.1.2/build/opensheetmusicdisplay.min.js",
  sri: "sha384-12lItsNRZQLTAONzjzkiAB2oOKC7L9JPNqWBHro/ug0hLJZTmGxbr0V2JRt8KwC2",
};

/** Cache-busting versions for the hand-written assets the generated pages load (/assets is cached a week). */
export const ASSET_VERSION = { siteAds: 2, blogCss: 16, sitePagesCss: 7, hymnJs: 3, hymnsIndexJs: 6, choirJs: 8, track: 10, consentJs: 2, supportJs: 9, themeBoot: 2, siteTheme: 3, keysCss: 1, blogJs: 1, blogTrack: 2, recorderJs: 9, backJs: 1, recorderCss: 5, hymnIdentifyJs: 6, hymnIdentifyCss: 4, seasonJs: 5,
  // The home page's try box on the tool pages (lib/render-tools.mjs): the same files at the same versions as web-site/index.html loads.
  homeCss: 7, previewJs: 20, songlinkJs: 10, rangepickerJs: 1, rangepickerCss: 4, meterJs: 1, toolsCss: 2 };

/** The call to action every post and hymn page ends with. */
export const APP_URL = "/app";
