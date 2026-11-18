// Blog covers sized for phones. A post's cover is a 1200×630 JPEG in R2 (the API draws it); on a phone the page showed
// those 66 KB from another domain, the largest paint waiting on a second connection and the whole file. At deploy time
// the build fetches each cover once and writes WebP copies beside the pages (/blog/covers/<name>-<width>.webp), and the
// pages offer them by srcset, so a phone takes a small one from the site's own domain. The JPEG stays the share image
// (og:image), as messengers want one. A cover that cannot be fetched or read keeps its R2 address: never a broken page.
import { escapeHtml } from "./util.mjs";

export const COVER_WIDTHS = [480, 800, 1200];
const QUALITY = 72;

/** "/blog/covers/how-to-x-e0c0c2ef-480.webp" for a cover at https://…/blog/covers/how-to-x-e0c0c2ef.jpg. */
export function coverPath(src, width) {
  const name = new URL(src).pathname.split("/").pop().replace(/\.[a-z0-9]+$/i, "").replace(/[^a-z0-9-]/gi, "-");
  return `/blog/covers/${name}-${width}.webp`;
}

/**
 * Fetches every post's cover and makes its WebP copies. Sets `cover.sources` ([{ src, width }], narrowest first) on
 * each post it could, and returns the files to write (site path without the leading slash → bytes).
 */
export async function prepareCovers(posts, { fetchImpl = fetch, encode = encodeWebp, log = () => {} } = {}) {
  const files = new Map();
  const seen = new Map();
  for (const post of posts) {
    const cover = post.cover;
    if (!cover?.src || !/^https:\/\//.test(cover.src)) continue;
    if (!seen.has(cover.src)) seen.set(cover.src, makeSources(cover.src, { fetchImpl, encode, files }).catch((e) => {
      log(`Cover of /blog/${post.slug} kept at its own address: ${e.message}`);
      return null;
    }));
    const sources = await seen.get(cover.src);
    if (sources) cover.sources = sources;
  }
  return files;
}

async function makeSources(src, { fetchImpl, encode, files }) {
  const res = await fetchImpl(src, { signal: AbortSignal.timeout(20000) });
  if (!res.ok) throw new Error(`answered ${res.status}`);
  const bytes = Buffer.from(await res.arrayBuffer());
  const sources = [];
  for (const width of COVER_WIDTHS) {
    const path = coverPath(src, width);
    files.set(path.slice(1), await encode(bytes, width));
    sources.push({ src: path, width });
  }
  return sources;
}

/** The cover at `width` pixels wide (never wider than it is), as WebP. */
export async function encodeWebp(bytes, width) {
  const { default: sharp } = await import("sharp");
  return sharp(bytes).resize({ width, withoutEnlargement: true }).webp({ quality: QUALITY }).toBuffer();
}

/**
 * The cover's <img>: the WebP copies by srcset when the build made them, else the cover's own address. `sizes` is how
 * wide the image is drawn; `attrs` are its other attributes, already written.
 */
export function coverImg(cover, { alt, sizes, attrs = "" }) {
  const size = `width="${cover.width}" height="${cover.height}"`;
  if (!cover.sources?.length) return `<img src="${escapeHtml(cover.src)}" alt="${escapeHtml(alt)}" ${size}${attrs}>`;
  const middle = cover.sources[Math.floor(cover.sources.length / 2)];
  const srcset = cover.sources.map((s) => `${s.src} ${s.width}w`).join(", ");
  return `<img src="${middle.src}" srcset="${srcset}" sizes="${sizes}" alt="${escapeHtml(alt)}" ${size}${attrs}>`;
}
