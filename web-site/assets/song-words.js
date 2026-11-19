/* A song's singing score and its heard words, as the result screen says them.
 *
 * The worker judges how much of a separated song's voice is sung (`result.singing`: a 0-100 score, a label and
 * the sections, rapped ones left out of the notes) and hears its words (`result.words`: the lines, sung and
 * rapped, and the sung stretches where nothing was caught). These are the sentences for both, and nothing else;
 * app.js places them. Mobile keeps its own in src/lib/songWords.ts, with the same tests.
 */
(function () {
  "use strict";

  function clock(sec) {
    var s = Math.max(0, Math.round(Number(sec) || 0));
    return Math.floor(s / 60) + ":" + String(s % 60).padStart(2, "0");
  }

  function seconds(n) {
    var s = Math.round(Number(n) || 0);
    return s >= 60 ? clock(s) : s + " s";
  }

  /** The line under a song's sheet: how melodic it is, and what was left out; null for no score. */
  function singingLine(singing) {
    if (!singing || typeof singing.score !== "number") return null;
    var head = "How melodic: " + singing.score + "/100 · " + singing.label + ".";
    var rapped = (singing.sections || []).filter(function (s) { return s.kind === "rapped"; });
    if (!rapped.length) return head;
    var spans = rapped.map(function (s) { return clock(s.start) + "–" + clock(s.end); }).join(", ");
    if (singing.sungSeconds < 8) return head + " Most of it is rapped, so every part was written as notes; check the rapped parts.";
    return head + " Rapped (" + spans + ", " + seconds(singing.rappedSeconds) + "): left out of the notes; their words are with the lyrics.";
  }

  /** The line for a sheet read from the instruments rather than the singing, as asked, or null. */
  function instrumentsLine(result) {
    return result && result.instruments
      ? "Written from the instruments, not the singing: the lead instrument lifted out of the band. Where someone sings over it, the voice can come through."
      : null;
  }

  /** The heard lines to list: {time, text, rapped}, in order. */
  function wordLines(lyrics) {
    return ((lyrics && lyrics.lines) || []).map(function (l) {
      return { time: clock(l.start), text: String(l.text || ""), rapped: l.kind === "rapped" };
    });
  }

  /** The note for sung stretches where no word was caught, or null. */
  function unheardNote(lyrics) {
    var gaps = (lyrics && lyrics.unheard) || [];
    if (!gaps.length) return null;
    var spans = gaps.slice(0, 3).map(function (g) { return clock(g.start) + "–" + clock(g.end); }).join(", ");
    return "Some sung words weren't caught (" + spans + (gaps.length > 3 ? ", …" : "") +
      "): lines in Yoruba, which NoteFusion can't write yet, or too unclear. Type them into the lyrics if you know them.";
  }

  /** The words to start the lyrics box with: the heard underlay, only when nothing has been typed. */
  function startingLyrics(typed, lyrics) {
    if (String(typed || "").trim()) return typed;
    return (lyrics && lyrics.underlay) || typed || "";
  }

  window.NfSongWords = { singingLine: singingLine, instrumentsLine: instrumentsLine, wordLines: wordLines, unheardNote: unheardNote, startingLyrics: startingLyrics, clock: clock };
})();
