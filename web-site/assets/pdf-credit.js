/* A song's PDF header, as a published arrangement prints it: the title centred, "Arranged by / NoteFusion Editions"
 * top left and "By / <artist>" top right. Pure: app.js renderPdf draws what `header` returns, and asks "Who is this
 * song by?" (pre-filled by `artistGuess`) when a song's artist is not known. A hummed or recorded tune is no song:
 * its PDF keeps the plain title and no credit blocks.
 *
 * `result` is the job's result (or a saved sheet's, rebuilt by app.js); `sheet` is what app.js knows of the sheet
 * itself: { artist, fromLink, hasBacking }.
 */
(function () {
  "use strict";

  var ARRANGER = ["Arranged by", "NoteFusion Editions"];

  function text(v) { return typeof v === "string" ? v.trim() : ""; }
  /** An artist worth printing: a name, never blank or a tagger's "Unknown Artist". */
  function named(v) {
    var s = text(v);
    return s && s.toLowerCase() !== "unknown artist" ? s : null;
  }
  function tags(result) { return (result && result.fileTags) || {}; }

  /** Who the song is by: the sheet's own (typed or kept), else the link's, else the uploaded file's tags. */
  function artistFor(o) {
    o = o || {};
    var sheet = o.sheet || {}, result = o.result || {};
    return named(sheet.artist) || named(result.source && result.source.artist) || named(tags(result).artist);
  }

  /** A song (a link, an upload whose band was separated, a sung line read off a song) and not a hummed tune. */
  function isSong(o) {
    o = o || {};
    var sheet = o.sheet || {}, result = o.result || {};
    return !!(result.source || named(tags(result).artist) || result.singing || sheet.fromLink || sheet.hasBacking || artistFor(o));
  }

  function escape(s) { return s.replace(/[.*+?^${}()|[\]\\]/g, "\\$&"); }

  /** The title to print: the saved one, else the link's or the file's; the server's " — Artist" is left to "By". */
  function titleFor(o) {
    o = o || {};
    var result = o.result || {};
    var title = text(o.title) || text(result.source && result.source.title) || text(tags(result).title);
    var artist = named(o.artist);
    if (title && artist) {
      var stripped = title.replace(new RegExp("\\s+[\u2014\u2013-]\\s+" + escape(artist) + "\\s*$", "i"), "").trim();
      if (stripped) title = stripped;
    }
    return title || "Untitled";
  }

  /** What the question starts with: the file's own artist tag, else what follows " — " in the title, else nothing. */
  function artistGuess(o) {
    o = o || {};
    var fromTags = named(tags(o.result).artist);
    if (fromTags) return fromTags;
    var m = /\s[\u2014\u2013]\s(.+)$/.exec(text(o.title));
    return m ? named(m[1]) || "" : "";
  }

  /** The header's three parts: `left` for every song, `right` only with an artist. */
  function header(o) {
    o = o || {};
    var artist = named(o.artist);
    return {
      title: text(o.title) || "Untitled",
      left: o.song ? ARRANGER.slice() : null,
      right: artist ? ["By", artist] : null
    };
  }

  window.NfPdfCredit = { isSong: isSong, artistFor: artistFor, titleFor: titleFor, artistGuess: artistGuess, header: header, ARRANGER: ARRANGER };
})();
