// src/NoteFusion.Application/Assistant/Catalogue/hymn-catalogue.json: every published hymn page (words pages set by
// metre included) and every piece, as Notes' find_hymns / hymn_story tools read it. The API image holds only src/,
// so the site build writes this file, it is committed and embedded in the Application assembly, and check.mjs
// fails when it is stale (as for server/app/data/hymn_index.json).
import path from "node:path";
import { ORIGIN, REPO_ROOT } from "./site.mjs";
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

const published = (h) => h.textPublished == null ? null : h.textPublishedBy ? `in print by ${h.textPublished}` : String(h.textPublished);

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
    credits: creditLine(h).text,
    published: published(h),
    about: cutAbout(Array.isArray(h.about) ? h.about.join(" ") : h.about || h.description),
    url: `${ORIGIN}/hymns/${h.slug}`,
  }));
  for (const p of pieces) {
    out.push({
      slug: p.slug, kind: "piece", title: p.title, firstLine: "", tune: "", metre: "", occasions: [],
      credits: p.credit, published: null,
      about: cutAbout(`${p.title} is a ${p.category} piece (${p.origin}). ${p.licence}`),
      url: p.url || "",
    });
  }
  return out.sort((a, b) => (a.slug < b.slug ? -1 : a.slug > b.slug ? 1 : 0));
}

/** One entry a line, so a changed hymn is one changed line. */
export function assistantCatalogueJson(hymns, pieces) {
  const e = catalogueEntries(hymns, pieces);
  return "[\n" + e.map((x) => JSON.stringify(x)).join(",\n") + "\n]\n";
}
