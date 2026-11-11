// src/NoteFusion.Application/Assistant/Catalogue/hymn-catalogue.json: every published hymn page (words pages set by
// metre included) and every piece, as Notes' find_hymns / hymn_story tools read it. The API image holds only src/,
// so the site build writes this file, it is committed and embedded in the Application assembly, and check.mjs
// fails when it is stale (as for server/app/data/hymn_index.json).
import fs from "node:fs";
import path from "node:path";
import { ORIGIN, REPO_ROOT, CONTENT_DIR } from "./site.mjs";
import { creditLine } from "./render-hymns.mjs";
import { OCCASIONS, inOccasion } from "./collections.mjs";
import { loadPieces } from "./hymn-index.mjs";

export const ASSISTANT_CATALOGUE_PATH = path.join(REPO_ROOT, "src", "NoteFusion.Application", "Assistant", "Catalogue", "hymn-catalogue.json");
export const ABOUT_MAX = 1200;

/** Plain text: markdown emphasis, code ticks, links and any tags taken out, white space joined. */
function plain(s) {
  return String(s ?? "")
    .replace(/<[^>]*>/g, "")
    .replace(/\[([^\]]*)\]\([^)]*\)/g, "$1")
    .replace(/(^|[\s“"(])[_*]+(?=\S)/g, "$1")
    .replace(/(?<=\S)[_*]+(?=$|[\s”".,;:!?)])/g, "")
    .replace(/`/g, "")
    .replace(/\s+/g, " ")
    .trim();
}

/** At most `max` characters, ending at a sentence end; failing that, at the last space, with "…". */
export function cutAbout(text, max = ABOUT_MAX) {
  const s = plain(text);
  if (s.length <= max) return s;
  const head = s.slice(0, max);
  const ends = [...head.matchAll(/[.!?]["”’)]?(?=\s|$)/g)];
  if (ends.length) { const e = ends[ends.length - 1]; return head.slice(0, e.index + e[0].length); }
  return head.slice(0, head.lastIndexOf(" ") > 0 ? head.lastIndexOf(" ") : max) + "…";
}

/** The hymn pages print "(died undefined)" for a tune writer whose dates are unknown; the catalogue leaves the bracket out. */
const unknownYears = (text) => text.replace(/ \((?:died )?undefined\)/g, "").replace(/\bundefined\b/g, "").replace(/\s+([;,.])/g, "$1");

const published = (h) => h.textPublished == null ? null : h.textPublishedBy ? `in print by ${h.textPublished}` : String(h.textPublished);

/** A sentence from the piece's own record: what it is, who made it, where from, and its licence. */
function pieceAbout(x) {
  const kind = String(x.category || "").trim();
  const origin = String(x.origin || "").trim();
  const composer = String(x.composer || "").trim();
  const trad = /^Traditional/i.test(composer);
  const who = trad ? "" : composer ? ` by ${composer}` : "";
  const what = trad ? `a traditional ${kind ? kind + " " : ""}melody` : `a ${kind ? kind + " " : ""}piece`;
  const from = origin ? ` from ${origin}` : "";
  const lic = String(x.licence || "").trim();
  return `${x.title} is ${what}${who}${from}.${lic ? " " + lic : ""}`;
}

/** `hymns` have been through prepareHymn (the credit line wants their tune); `pieces` are loadPieces's. */
export function catalogueEntries(hymns, pieces = loadPieces()) {
  const out = hymns.filter((h) => !h.draft).map((h) => ({
    slug: h.slug,
    kind: h.setByMetre ? "words" : "hymn",
    title: h.title,
    firstLine: plain(h.verses[0].lines[0]),
    tune: h.tuneData.name,
    metre: h.metre || "",
    occasions: OCCASIONS.filter((o) => inOccasion(h, o)).map((o) => o.name),
    credits: unknownYears(creditLine(h).text),
    published: published(h),
    about: cutAbout(Array.isArray(h.about) ? h.about.join(" ") : h.about || h.description),
    url: `${ORIGIN}/hymns/${h.slug}`,
    sourceUrl: h.sourceUrl || "",
  }));
  for (const p of pieces) {
    const raw = JSON.parse(fs.readFileSync(path.join(CONTENT_DIR, "pieces", `${p.slug.replace(/^piece-/, "")}.json`), "utf8"));
    out.push({
      slug: p.slug, kind: "piece", title: p.title, firstLine: "", tune: "", metre: "", occasions: [],
      credits: p.credit, published: null, about: cutAbout(pieceAbout(raw)), url: "", sourceUrl: p.url || "",
    });
  }
  return out.sort((a, b) => (a.slug < b.slug ? -1 : a.slug > b.slug ? 1 : 0));
}

/** One entry a line, so a changed hymn is one changed line. */
export function assistantCatalogueJson(hymns, pieces) {
  const e = catalogueEntries(hymns, pieces);
  return "[\n" + e.map((x) => JSON.stringify(x)).join(",\n") + "\n]\n";
}
