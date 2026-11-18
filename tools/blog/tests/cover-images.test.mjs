// Blog covers sized for phones: WebP copies made at deploy time and offered by srcset.
import { test } from "node:test";
import assert from "node:assert/strict";
import { COVER_WIDTHS, coverPath, coverImg, prepareCovers, encodeWebp } from "../lib/cover-images.mjs";

const SRC = "https://pub-x.r2.dev/blog/covers/how-to-count-in-christmas-carols-e0c0c2ef.jpg";

test("a cover's copies are named after its file, beside the blog pages", () => {
  assert.equal(coverPath(SRC, 480), "/blog/covers/how-to-count-in-christmas-carols-e0c0c2ef-480.webp");
});

test("every post's cover is fetched once and offered at each width; one that cannot be had keeps its own address", async () => {
  const fetched = [];
  const fetchImpl = async (url) => {
    fetched.push(url);
    return url.includes("gone") ? { ok: false, status: 404 } : { ok: true, arrayBuffer: async () => new Uint8Array([1, 2, 3]).buffer };
  };
  const encode = async (bytes, width) => Buffer.from(`webp-${width}-${bytes.length}`);
  const posts = [
    { slug: "a", cover: { src: SRC, width: 1200, height: 630 } },
    { slug: "b", cover: { src: SRC, width: 1200, height: 630 } },
    { slug: "c", cover: { src: "https://pub-x.r2.dev/blog/covers/gone.jpg", width: 1200, height: 630 } },
    { slug: "d", cover: { src: "/assets/blog/own.jpg", width: 1200, height: 630 } },
    { slug: "e" },
  ];
  const told = [];
  const files = await prepareCovers(posts, { fetchImpl, encode, log: (m) => told.push(m) });

  assert.deepEqual(fetched, [SRC, "https://pub-x.r2.dev/blog/covers/gone.jpg"]);
  assert.deepEqual([...files.keys()], COVER_WIDTHS.map((w) => coverPath(SRC, w).slice(1)));
  assert.equal(files.get(coverPath(SRC, 800).slice(1)).toString(), "webp-800-3");
  assert.deepEqual(posts[0].cover.sources, COVER_WIDTHS.map((w) => ({ src: coverPath(SRC, w), width: w })));
  assert.deepEqual(posts[1].cover.sources, posts[0].cover.sources);
  assert.equal(posts[2].cover.sources, undefined);
  assert.equal(posts[3].cover.sources, undefined);
  assert.match(told[0], /\/blog\/c kept at its own address: answered 404/);
});

test("the <img> offers the copies by srcset with its drawn width, and the cover's own address without them", () => {
  const cover = { src: SRC, width: 1200, height: 630, sources: COVER_WIDTHS.map((w) => ({ src: coverPath(SRC, w), width: w })) };
  const html = coverImg(cover, { alt: "A \"cover\"", sizes: "100vw", attrs: ' fetchpriority="high"' });
  assert.match(html, /^<img src="\/blog\/covers\/[^"]+-800\.webp" srcset="[^"]+-480\.webp 480w, [^"]+-800\.webp 800w, [^"]+-1200\.webp 1200w" sizes="100vw" alt="A &quot;cover&quot;" width="1200" height="630" fetchpriority="high">$/);
  assert.equal(coverImg({ src: SRC, width: 1200, height: 630 }, { alt: "", sizes: "100vw" }), `<img src="${SRC}" alt="" width="1200" height="630">`);
});

test("a copy is a WebP at the width asked, and a narrow cover is never enlarged", async () => {
  const { default: sharp } = await import("sharp");
  const jpeg = await sharp({ create: { width: 1200, height: 630, channels: 3, background: "#1d4ed8" } }).jpeg().toBuffer();
  const small = await sharp(await encodeWebp(jpeg, 480)).metadata();
  assert.deepEqual([small.format, small.width, small.height], ["webp", 480, 252]);
  const narrow = await sharp({ create: { width: 600, height: 315, channels: 3, background: "#000" } }).jpeg().toBuffer();
  assert.equal((await sharp(await encodeWebp(narrow, 1200)).metadata()).width, 600);
});
