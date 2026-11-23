/* The PDFs' fonts: Noto Sans (regular, bold) and Noto Sans Mono, so a title, an artist or words in Yoruba (ẹ ọ ṣ, tone
 * marks, ń, ₦) print as written. jsPDF's own helvetica and courier cover Latin-1 only. Loaded by app.js only when a PDF
 * is made; the three files (assets/fonts/*-pdf-*.ttf, subsets of Latin, its extensions, the combining marks and
 * punctuation, SIL OFL 1.1) are fetched once a page.
 *
 * jsPDF lays glyphs one after another without the font's mark positioning, so a tone mark on a letter Unicode has no
 * single character for (a dotted vowel, m or n with a mark: "Ẹ̀", "ọ́", "m̀") would sit beside it. The subsets carry one
 * glyph for each, the mark placed by the font's own anchors, at U+E000 + base × 3 + mark: `prepare` swaps each pair for
 * it (after NFC, which composes every pair that has a character of its own, é, ń, ḿ), and a column of the solfa page
 * stays one character wide. The fonts were built with pyftsubset and a fontTools script that adds these glyphs.
 */
(function () {
  "use strict";

  var DIR = "/assets/fonts/";
  var FILES = [
    { file: "noto-sans-pdf-regular.ttf", family: "NotoSans", style: "normal" },
    { file: "noto-sans-pdf-bold.ttf", family: "NotoSans", style: "bold" },
    { file: "noto-sans-mono-pdf-regular.ttf", family: "NotoMono", style: "normal" }
  ];
  var FAMILIES = { sans: "NotoSans", mono: "NotoMono" };
  // Must match the order the fonts' extra glyphs were made in.
  var BASES = "ẹọẸỌmMnN";
  var MARKS = "̀́̄";
  var PUA = 0xE000;
  var PAIR = new RegExp("([" + BASES + "])([" + MARKS + "])", "g");
  var WAIT_MS = 15000;

  /** The text as the fonts draw it: NFC, then each base + mark pair without a character of its own as its one glyph. */
  function prepare(s) {
    s = String(s == null ? "" : s);
    if (s.normalize) s = s.normalize("NFC");
    return s.replace(PAIR, function (_, base, mark) {
      return String.fromCharCode(PUA + BASES.indexOf(base) * MARKS.length + MARKS.indexOf(mark));
    });
  }

  /** Bytes as base64, in slices so a big font never overflows the argument list. */
  function base64(bytes) {
    var bin = "", step = 0x8000;
    for (var i = 0; i < bytes.length; i += step) bin += String.fromCharCode.apply(null, bytes.subarray(i, i + step));
    return btoa(bin);
  }

  var loaded = null;  // [base64, base64, base64] once fetched
  var loading = null;
  function load() {
    if (!loading) {
      loading = Promise.all(FILES.map(function (f) {
        return fetch(DIR + f.file).then(function (r) {
          if (!r.ok) throw new Error("font " + r.status);
          return r.arrayBuffer();
        }).then(function (buf) { return base64(new Uint8Array(buf)); });
      })).then(function (all) { loaded = all; return FAMILIES; })
        .catch(function () { loading = null; return null; }); // the next PDF tries again
    }
    return loading;
  }

  /** { sans, mono } once the fonts are in hand; null when they could not be had (or took over 15 s): never rejects. */
  function ready() {
    if (loaded) return Promise.resolve(FAMILIES);
    return Promise.race([load(), new Promise(function (r) { setTimeout(function () { r(null); }, WAIT_MS); })]);
  }

  /** Registers the fonts in a new jsPDF document; false (the built-in fonts then) when they are not loaded or it fails. */
  function apply(doc) {
    if (!loaded) return false;
    try {
      FILES.forEach(function (f, i) {
        doc.addFileToVFS(f.file, loaded[i]);
        doc.addFont(f.file, f.family, f.style, "Identity-H");
      });
      return true;
    } catch (e) {
      return false;
    }
  }

  window.NfPdfFonts = { ready: ready, apply: apply, prepare: prepare, base64: base64, FILES: FILES, BASES: BASES, MARKS: MARKS, PUA: PUA };
})();
