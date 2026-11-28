// A hymn the owner publishes on their own decision ("rights") is never called public domain on its page,
// while a public-domain one still is (lib/content.mjs, lib/render-hymns.mjs).
import { test } from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";

const ROOT = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "../../..");
const hymn = (slug) => JSON.parse(fs.readFileSync(path.join(ROOT, "content/hymns", `${slug}.json`), "utf8"));
const page = (slug) => fs.readFileSync(path.join(ROOT, "web-site/hymns", slug, "index.html"), "utf8");

test("an owner-published hymn's page says what is known of its copyright and never calls it public domain", () => {
  const slug = "come-your-hearts-and-voices-raising";
  const h = hymn(slug), html = page(slug);
  assert.equal(h.draft, false);
  assert.equal(h.rights.decidedBy, "owner");
  assert.ok(html.includes("Concordia Publishing House"));
  assert.ok(!html.includes("in the public domain?"), "no public-domain question in its FAQ");
  assert.ok(!html.includes("publicdomain/mark"), "no public-domain licence in its structured data");
  assert.ok(!html.includes("Open Hymnal Project</a> (public domain)"), "no public-domain credit line");
});

test("a public-domain hymn keeps its public-domain answer and licence", () => {
  const html = page("gabriels-message");
  assert.ok(html.includes("in the public domain?"));
  assert.ok(html.includes("publicdomain/mark"));
});
