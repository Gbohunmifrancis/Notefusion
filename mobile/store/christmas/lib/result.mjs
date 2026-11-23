/**
 * screens/ResultScreen.tsx in Night: Silent Night opened from Hymns (lib/openSheet `resultFromHymn`), a Pro account,
 * its parts written ("Write alto, tenor and bass": the harmoniser's parts, carol-parts.json) and the sheet kept in the
 * Library, so no Save to Library pill floats over the dock. What is drawn is the screen's own JSX top to bottom —
 * top bar, title, subtitle, the hymnbook line (`hymnCreditLine`), the three figures, the accuracy line, the six
 * actions, one panel, Solfa | Staff, the notation — and the PlayerDock over it, at the numbers in `makeStyles`.
 *
 * `scrollTo` scrolls the ScrollView so that element's top sits `scrollPad` dp under the safe area, as a thumb would.
 */

import { C, audioSeconds, confidence, formatTime, partsView, readingLayouts, solfa } from "./app.mjs";
import { INSET_BOTTOM, INSET_TOP, button, gestureBar, icon, page, statusBar } from "./ui.mjs";

const DOCK_CLEARANCE = 112;

const CSS = `
.scroller { position: absolute; left: 0; right: 0; top: ${INSET_TOP}px; bottom: 0; overflow: hidden; }
.content { padding: 0 16px ${DOCK_CLEARANCE + INSET_BOTTOM}px; }
.topBar { flex-direction: row; align-items: center; justify-content: space-between; margin-top: 6px; }
.topActions { flex-direction: row; gap: 8px; }
.iconBtn { width: 40px; height: 40px; border-radius: 20px; background: ${C.surfaceAlt}; border: 1px solid ${C.border}; align-items: center; justify-content: center; }
.titleRow { flex-direction: row; align-items: flex-end; margin-top: 16px; }
.title { font-family: Geist_600SemiBold; font-size: 32px; line-height: 36px; letter-spacing: -1.2px; color: ${C.text}; }
.subtitle { font-family: Geist_400Regular; font-size: 15px; line-height: 22px; color: ${C.textMuted}; margin-top: 6px; }
.notice { font-family: Geist_400Regular; font-size: 15px; line-height: 22px; color: ${C.noticeText}; background: ${C.accentSoft};
  border-radius: 14px; padding: 8px 12px; margin-top: 16px; white-space: normal; }
.stats { flex-direction: row; justify-content: space-between; margin-top: 16px; padding: 16px 0; border-top: 1px solid ${C.border}; border-bottom: 1px solid ${C.border}; }
.stat { min-width: 56px; }
.statValue { font-family: Geist_500Medium; font-size: 30px; line-height: 34px; letter-spacing: -1.2px; color: ${C.text};
  align-self: flex-start; border-bottom: 2px solid ${C.controlEdge}; }
.statCaptionRow { flex-direction: row; align-items: center; gap: 3px; margin-top: 6px; }
.statCaption { font-family: Geist_500Medium; font-size: 12px; letter-spacing: 1.5px; text-transform: uppercase; color: ${C.textMuted}; }
.accuracy { flex-direction: row; align-items: center; align-self: flex-start; margin-top: 12px; padding: 6px 0; }
.accuracyDot { width: 8px; height: 8px; border-radius: 4px; margin-right: 8px; }
.accuracyText { font-family: Geist_400Regular; font-size: 14px; line-height: 20px; color: ${C.textMuted}; }
.actions { flex-direction: row; justify-content: space-between; margin-top: 16px; }
.action { align-items: center; gap: 6px; flex: 1; }
.actionCircle { width: 48px; height: 48px; border-radius: 24px; background: ${C.surfaceAlt}; border: 1px solid ${C.border}; align-items: center; justify-content: center; }
.actionCircleOn { background: ${C.selectedWash}; border-color: ${C.accent}; }
.actionLabel { font-family: Geist_400Regular; font-size: 12px; color: ${C.textMuted}; }
.panel { margin-top: 16px; padding: 16px; gap: 8px; background: ${C.surface}; border-radius: 20px; border: 1px solid ${C.border}; }
.panelHeader { flex-direction: row; align-items: center; gap: 8px; }
.panelTitle { font-family: Geist_600SemiBold; font-size: 16px; letter-spacing: -0.2px; color: ${C.text}; flex: 1; }
.voice { padding-top: 8px; border-top: 1px solid ${C.border}; }
.voiceName { font-family: Geist_500Medium; font-size: 12px; line-height: 17px; letter-spacing: 0.2px; color: ${C.textMuted}; margin-bottom: 4px; }
.hscroll { overflow: hidden; }
.voiceLines { font-family: JetBrainsMono_600SemiBold; font-size: 14px; color: ${C.text}; line-height: 22px; }
.readingRow { flex-direction: row; align-items: center; justify-content: space-between; gap: 8px; margin-top: 16px; }
.seg { flex-direction: row; height: 44px; padding: 3px; border-radius: 999px; background: ${C.surfaceAlt}; border: 1px solid ${C.border}; align-self: flex-start; }
.segment { min-width: 84px; flex-direction: row; align-items: center; justify-content: center; gap: 6px; padding: 0 14px; border-radius: 999px; border: 1px solid transparent; }
.segmentOn { background: ${C.selectedWash}; border-color: ${C.accent}; }
.segLabel { font-family: Geist_500Medium; font-size: 15px; color: ${C.textMuted}; }
.segLabelOn { font-family: Geist_600SemiBold; color: ${C.link}; }
.layoutPill { height: 44px; flex-direction: row; align-items: center; gap: 6px; padding: 0 14px; border-radius: 999px; background: ${C.surfaceAlt}; }
.layoutPillText { font-family: Geist_600SemiBold; font-size: 15px; color: ${C.text}; }
.notation { margin-top: 10px; min-height: 120px; }
.scoreWrap { background: ${C.surface}; border-radius: 14px; border: 1px solid ${C.border}; padding: 12px 0; overflow: hidden; }
.scoreWrap svg { display: block; }
.dock { position: absolute; left: 16px; right: 16px; bottom: ${INSET_BOTTOM + 10}px; background: ${C.glass}; border-radius: 28px; border: 1px solid ${C.border};
  padding: 12px 14px; box-shadow: 0 14px 24px rgba(0,0,0,0.35); z-index: 10; }
.dockRow { flex-direction: row; align-items: center; gap: 12px; }
.play { width: 44px; height: 44px; border-radius: 22px; background: ${C.text}; align-items: center; justify-content: center; }
.progress { flex: 1; }
.track { height: 22px; justify-content: center; }
.rail { height: 3px; border-radius: 2px; background: ${C.border}; }
.thumb { position: absolute; top: 50%; left: 0; width: 12px; height: 12px; border-radius: 6px; margin-top: -6px; margin-left: -6px; background: ${C.text}; }
.times { flex-direction: row; justify-content: space-between; margin-top: 2px; }
.time { font-family: JetBrainsMono_600SemiBold; font-size: 12px; color: ${C.textMuted}; }
.practise { height: 44px; flex-direction: row; align-items: center; gap: 7px; padding: 0 16px 0 13px; border-radius: 22px; background: ${C.surfaceAlt}; border: 1px solid ${C.border}; }
.practiseLabel { font-family: Geist_600SemiBold; font-size: 15px; color: ${C.text}; }
`;

const esc = (s) => String(s).replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;");

function stat(value, caption) {
  return `<div class="stat">
    <span class="statValue">${esc(value)}</span>
    <div class="statCaptionRow"><span class="statCaption">${caption}</span>${icon("chevron", 12, C.textMuted, { style: "transform:rotate(90deg)" })}</div>
  </div>`;
}

function action(glyph, label, on = false) {
  return `<div class="action">
    <div class="actionCircle${on ? " actionCircleOn" : ""}">${icon(glyph, 22, on ? C.link : C.text)}</div>
    <span class="actionLabel"${on ? ` style="color:${C.link}"` : ""}>${label}</span>
  </div>`;
}

function segmented(value) {
  const seg = (id, label) => {
    const on = id === value;
    return `<div class="segment${on ? " segmentOn" : ""}">${icon(id, 16, on ? C.link : C.textMuted)}<span class="segLabel${on ? " segLabelOn" : ""}">${label}</span></div>`;
  };
  return `<div class="seg">${seg("solfa", "Solfa")}${seg("staff", "Staff")}</div>`;
}

/**
 * The Result. `sheet` is `resultFromHymn(h)`; `parts` the written parts (or null); `panel` "parts" or null;
 * `view` "solfa" | "staff"; `staffSvg` the engraver's <svg> for the staff view.
 */
export function resultScreen({ sheet, title, parts = null, panel = null, view = "solfa", staffSvg = null, scrollTo = null, scrollPad = 12 }) {
  const { key, tempo, timeSignature, notes } = sheet;
  const doh = solfa.dohLetter(key);
  const acc = confidence.accuracyLabel(sheet.overallConfidence);
  const credit = `Hymnbook version of “${sheet.hymn.title}”. ${sheet.hymn.credit}`.trim();

  let panelHtml = "";
  if (panel === "parts" && parts) {
    const voices = partsView(parts, notes, key, timeSignature)
      .map(
        ({ name, lines }) => `<div class="voice">
        <span class="voiceName">${name.charAt(0).toUpperCase() + name.slice(1)}</span>
        <div class="hscroll"><span class="voiceLines t">${esc(lines.slice(1).join("\n"))}</span></div>
      </div>`,
      )
      .join("");
    panelHtml = `<div class="panel" id="partsPanel">
      <div class="panelHeader"><span class="panelTitle">Parts</span></div>
      ${button("Learn my part", { glyph: "learn-part", style: "margin-top:4px" })}
      ${voices}
    </div>`;
  }

  let notation = "";
  if (view === "staff") {
    if (!staffSvg) throw new Error("the staff view needs the engraver's svg");
    notation = `<div class="scoreWrap" id="score">${staffSvg}</div>`;
  } else {
    // SheetGrid ("By bar"), only as far as a frame here can show it: under the dock and the screen's foot, nothing but
    // the first bar row's top (its 20 dp bar-number column, whose "1" starts 12 dp down, and the barline down the
    // bar's left edge). render.mjs fails a frame that shows more than BAR_TOP_SHOWN of it.
    notation = `<div id="solfaSheet" class="row" style="min-height:400px"><div style="width:20px"></div><div style="flex:1;border-left:1px solid ${C.border}"></div></div>`;
  }

  const duration = formatTime(audioSeconds(notes, tempo));

  const body = `<div class="safe" style="padding-top:0">
  ${statusBar()}
  <div class="scroller"><div class="content" id="content">
    <div class="topBar">
      <div class="iconBtn">${icon("back", 20, C.text)}</div>
      <div class="topActions"><div class="iconBtn">${icon("share", 20, C.text)}</div><div class="iconBtn">${icon("rename", 20, C.text)}</div></div>
    </div>
    <div class="titleRow"><span class="title">${esc(title)}</span>${icon("rename", 18, C.textMuted, { style: "margin-left:8px;margin-bottom:9px" })}</div>
    <span class="subtitle">${esc(key)}</span>
    <span class="notice">${esc(credit)}</span>
    ${button("See the hymn", { variant: "text", size: "sm", glyph: "chevron", iconRight: true, style: "align-self:flex-start;margin-left:11px" })}
    <div class="stats">${stat(doh, "Doh")}${stat(String(tempo), "BPM")}${stat(timeSignature, "Time")}</div>
    <div class="accuracy"><div class="accuracyDot" style="background:${C.success}"></div>
      <span class="accuracyText">Accuracy: <span style="font-family:Geist_600SemiBold;color:${C.successText}">${acc.words}</span> · ${acc.percent}%</span></div>
    <div class="actions" id="actions">
      ${action("transpose", "Transpose")}${action("lyrics", "Lyrics")}${action("parts", "Parts", panel === "parts")}
      ${action("sing", "Sing back")}${action("export", "Export")}${action("more", "More")}
    </div>
    ${panelHtml}
    <div class="readingRow" id="readingRow">
      ${segmented(view)}
      ${view === "solfa" ? `<div class="layoutPill"><span class="layoutPillText">${readingLayouts.layoutName("bars")}</span>${icon("down", 14, C.textMuted)}</div>` : ""}
    </div>
    <div class="notation" id="notation">${notation}</div>
  </div></div>
  <div class="dock" id="dock"><div class="dockRow">
    <div class="play">${icon("play", 20, C.bg, { style: "margin-left:2px" })}</div>
    <div class="progress">
      <div class="track"><div class="rail"></div><div class="thumb"></div></div>
      <div class="times"><span class="time">0:00</span><span class="time">${duration}</span></div>
    </div>
    <div class="practise">${icon("rehearse", 18, C.text)}<span class="practiseLabel">Practise</span></div>
  </div></div>
  ${gestureBar()}
</div>
${
  scrollTo
    ? `<script>
  const el = document.querySelector(${JSON.stringify(scrollTo)});
  const content = document.getElementById("content");
  const y = el.getBoundingClientRect().top - content.getBoundingClientRect().top - ${scrollPad};
  content.style.transform = "translateY(" + (-y) + "px)";
  document.body.dataset.scrolled = String(y);
</script>`
    : ""
}`;
  return page(CSS, body);
}

