/**
 * screens/HymnsScreen.tsx in Night with the Christmas season on: the pack installed, nothing typed, scrolled to the
 * top. Every number is from its `makeStyles` (and LetterRail's, TabHeader's, the tab bar's); every row and card is the
 * pack's own (`searchHymns` with nothing typed, `letterSections` by `titleKey`, the shelf `seasonShelf(…,
 * "christmas")`), and each card's opening solfa is what the screen computes:
 * `openingLine(deriveSolfa(hymnSheet(h).notes, h.key, h.time).notes)`.
 */

import { C, CAROLS, PACK, hymnPack, letterIndex, opening, season } from "./app.mjs";
import { INSET_BOTTOM, button, gestureBar, icon, page, statusBar, tabBar, tabHeader } from "./ui.mjs";

const RAIL_WIDTH = 28;
const RAIL_INSET = 10;
const RAIL_ROOM = RAIL_INSET + RAIL_WIDTH + 3;
const RAIL_BOTTOM = 64 + 4 + 8 - 24;
const MAX_SLOT = 18;

const CSS = `
.content { flex: 1; padding: 0 16px 24px; }
.listArea { flex: 1; margin-right: -16px; overflow: hidden; }
.list { padding-right: 16px; }
.besideRail { margin-right: ${RAIL_ROOM - 16}px; }
.searchPill { height: 44px; border-radius: 22px; background: ${C.surfaceAlt}; border: 1px solid ${C.border};
  flex-direction: row; align-items: center; gap: 8px; padding: 0 14px; margin-bottom: 12px; }
.searchPh { font-family: Geist_400Regular; font-size: 16px; color: ${C.textFaint}; }
.shelf { margin-bottom: 4px; }
.shelfHead { flex-direction: row; align-items: center; gap: 8px; min-height: 44px; margin-bottom: 8px; }
.shelfIcon { width: 32px; height: 32px; border-radius: 10px; align-items: center; justify-content: center; }
.shelfTitle { flex: 1; font-family: Geist_600SemiBold; font-size: 16px; line-height: 20px; color: ${C.text}; }
.shelfScroll { overflow: hidden; }
.shelfRow { flex-direction: row; gap: 8px; padding-right: 16px; }
.carol { width: 220px; padding: 12px; gap: 3px; border-radius: 14px; background: ${C.surface}; border: 1px solid ${C.border}; }
.carolTitle { font-family: Geist_500Medium; font-size: 15.5px; color: ${C.text}; }
.carolLine { font-family: Geist_400Regular; font-size: 13px; color: ${C.textMuted}; }
.carolSolfa { font-family: JetBrainsMono_600SemiBold; font-size: 15px; color: ${C.text}; letter-spacing: 1.5px; margin-top: 8px; }
.carolFoot { flex-direction: row; align-items: center; gap: 6px; margin-top: 2px; }
.carolKey { font-family: JetBrainsMono_600SemiBold; font-size: 12px; color: ${C.textFaint}; }
.allLabel { font-family: Geist_500Medium; font-size: 13px; color: ${C.textMuted}; margin-top: 16px; }
.letterHeader { background: ${C.bg}; padding-top: 12px; padding-bottom: 4px; }
.letterText { font-family: Geist_600SemiBold; font-size: 13px; line-height: 18px; color: ${C.textMuted}; }
.hrow { flex-direction: row; align-items: center; padding: 12px 0; gap: 12px; border-bottom: 0.5px solid ${C.border}; }
.rowText { flex: 1; min-width: 0; }
.rowTitle { font-family: Geist_500Medium; font-size: 15px; line-height: 20px; color: ${C.text}; }
.rowSub { font-family: Geist_400Regular; font-size: 12.5px; line-height: 17px; color: ${C.textMuted}; margin-top: 2px; }
.rowKey { font-family: JetBrainsMono_600SemiBold; font-size: 12px; line-height: 16px; color: ${C.textFaint}; }
.rail { position: absolute; right: ${RAIL_INSET}px; width: ${RAIL_WIDTH}px; z-index: 5; }
.slot { align-items: center; justify-content: center; overflow: hidden; }
.letter { font-family: Geist_600SemiBold; font-size: 12px; line-height: 14px; color: ${C.link}; }
`;

const esc = (s) => String(s).replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;");

function shelfCard(h) {
  return `<div class="carol">
    <span class="carolTitle clip1">${esc(h.title)}</span>
    <span class="carolLine clip1">${esc(h.firstLine || `Tune · ${h.tune}`)}</span>
    <span class="carolSolfa clip1">${esc(opening(h))}</span>
    <div class="carolFoot"><span class="carolKey">${esc(hymnPack.keyAndTime(h))}</span></div>
  </div>`;
}

function row(h) {
  return `<div class="besideRail"><div class="hrow">
    <div class="rowText">
      <span class="rowTitle clip1">${esc(h.title)}</span>
      <span class="rowSub clip1">${esc(h.kind === "tune" ? `Tune · ${h.tune}` : h.firstLine)}</span>
    </div>
    <span class="rowKey">${esc(hymnPack.keyAndTime(h))}</span>
  </div></div>`;
}

/**
 * The Hymns tab, Christmas on (`withSeason`, the default) or with no season on, as it is the rest of the year: no shelf,
 * the book straight under the search (HymnsScreen `showShelf`). The letter rail's top is measured in the page: where the
 * header and search end.
 */
export function hymnsScreen({ withSeason = true } = {}) {
  const words = season.seasonWords("christmas");
  const tint = season.seasonTint(C, "christmas");
  const book = hymnPack.searchHymns(PACK.hymns, "");
  const sections = letterIndex.letterSections(book, (h) => hymnPack.titleKey(h.title));
  // Enough rows to run under the tab bar; the rest of the book is below the fold.
  let shown = 0;
  const list = [];
  for (const s of sections) {
    if (shown > 14) break;
    list.push(`<div class="besideRail letterHeader"><span class="letterText">${s.letter}</span></div>`);
    for (const h of s.data) {
      if (shown > 14) break;
      list.push(row(h));
      shown++;
    }
  }

  // LetterRail: from the header and search's foot to RAIL_BOTTOM + the bottom inset over the list's foot (the list
  // ends at the screen's 24 dp padding). The top is fixed after layout by `layoutRail` in the page.
  const letters = sections.map((s) => s.letter);
  const header = tabHeader("Hymns", `${PACK.count} hymns and tunes · offline`);

  const body = `<div class="safe">
  ${statusBar()}
  <div class="content">
    <div class="listArea" id="listArea">
      <div class="list">
        <div id="listHead">
          ${header}
          <div class="searchPill">${icon("search", 18, C.textMuted)}<span class="searchPh">Title, words or tune</span></div>
        </div>
        ${withSeason ? `<div class="shelf besideRail">
          <div class="shelfHead">
            <div class="shelfIcon" style="background:${tint.soft}">${icon(words.icon, 18, tint.label)}</div>
            <span class="shelfTitle">${words.shelf}</span>
            ${button(`${CAROLS.length} · See all`, { variant: "text", size: "sm", style: "margin-right:-12px" })}
          </div>
          <div class="shelfScroll"><div class="shelfRow">${CAROLS.slice(0, 3).map(shelfCard).join("")}</div></div>
          <span class="allLabel">All hymns</span>
        </div>` : ""}
        ${list.join("")}
      </div>
      <div class="rail" id="rail" data-letters="${letters.join("")}" style="bottom:${Math.max(INSET_BOTTOM, 8) + RAIL_BOTTOM}px"></div>
    </div>
  </div>
  ${tabBar("Hymns")}
  ${gestureBar()}
</div>
<script>
  // LetterRail: railTop is where the header and search end (its onLayout), the slots railGeometry(height, n, 18).
  const area = document.getElementById("listArea");
  const head = document.getElementById("listHead");
  const rail = document.getElementById("rail");
  const railTop = head.getBoundingClientRect().bottom - area.getBoundingClientRect().top;
  rail.style.top = railTop + "px";
  const letters = rail.dataset.letters.split("");
  const height = rail.getBoundingClientRect().height;
  const slot = Math.min(${MAX_SLOT}, height / letters.length);
  const first = (height - slot * letters.length) / 2;
  rail.innerHTML = '<div style="padding-top:' + first + 'px">' +
    letters.map((l) => '<div class="slot" style="height:' + slot + 'px"><span class="letter">' + l + '</span></div>').join("") + '</div>';
</script>`;
  return page(CSS, body);
}

