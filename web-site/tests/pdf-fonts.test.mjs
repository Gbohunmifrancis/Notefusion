// node --test web-site/tests/*.test.mjs
// pdf-fonts.js: the PDFs' Noto fonts. `prepare` readies a string for them (NFC, and each marked letter Unicode has
// no single character for as the fonts' own glyph); every such glyph must be in all three fonts.
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";

const window = {};
vm.runInNewContext(readFileSync(new URL("../assets/pdf-fonts.js", import.meta.url), "utf8"), { window, btoa });
const F = window.NfPdfFonts;
const font = (file) => readFileSync(new URL("../assets/fonts/" + file, import.meta.url));

/** The font's Unicode code points, from its cmap's format 4 subtable (the BMP). */
function cmapCodes(buf) {
  const v = new DataView(buf.buffer, buf.byteOffset, buf.byteLength);
  const tables = v.getUint16(4);
  let cmap = -1;
  for (let i = 0; i < tables; i++) {
    const rec = 12 + i * 16;
    if (buf.toString("latin1", rec, rec + 4) === "cmap") cmap = v.getUint32(rec + 8);
  }
  assert.ok(cmap > 0, "no cmap");
  const codes = new Set();
  for (let i = 0; i < v.getUint16(cmap + 2); i++) {
    const at = cmap + v.getUint32(cmap + 4 + i * 8 + 4);
    if (v.getUint16(at) !== 4) continue;
    const segs = v.getUint16(at + 6) / 2, ends = at + 14, starts = ends + segs * 2 + 2;
    for (let s = 0; s < segs; s++) {
      for (let c = v.getUint16(starts + s * 2); c <= v.getUint16(ends + s * 2) && c !== 0xffff; c++) codes.add(c);
    }
  }
  return codes;
}

const pua = (base, mark) => String.fromCharCode(F.PUA + F.BASES.indexOf(base) * F.MARKS.length + F.MARKS.indexOf(mark));

test("a dotted vowel with a tone mark becomes the fonts' one glyph, whatever order the marks were typed in", () => {
  assert.equal(F.prepare("ẹ̀"), pua("ẹ", "̀"));
  assert.equal(F.prepare("ẹ̀"), pua("ẹ", "̀"));
  assert.equal(F.prepare("ọ́"), pua("ọ", "́"));
  assert.equal(F.prepare("Ẹ̀ṣọ́"), pua("Ẹ", "̀") + "ṣ" + pua("ọ", "́"));
  assert.equal(F.prepare("m̀ n̄ N̄"), pua("m", "̀") + " " + pua("n", "̄") + " " + pua("N", "̄"));
});

test("what has a character of its own stays that character (NFC), and plain text is untouched", () => {
  assert.equal(F.prepare("ń ǹ ḿ é ō"), "ń ǹ ḿ é ō");
  assert.equal(F.prepare("| d :r :m | s :- :l |"), "| d :r :m | s :- :l |");
  assert.equal(F.prepare("₦5,000 · Doh is Bb"), "₦5,000 · Doh is Bb");
  assert.equal(F.prepare(null), "");
  assert.equal(F.prepare(42), "42");
});

test("readying twice changes nothing, and a marked letter is one column", () => {
  const s = "Ẹ̀ṣọ́ ọmọ mi, ẹ ṣé o, Ọlọ́run ń bọ̀";
  const once = F.prepare(s);
  assert.equal(F.prepare(once), once);
  assert.equal(once.length, "Ẹṣọ ọmọ mi, ẹ ṣé o, Ọlọrun ń bọ".length);
  assert.doesNotMatch(once, /[̀-ͯ]/);
});

test("base64 matches Node's for a font's bytes (sliced at 32 KB)", () => {
  const bytes = font(F.FILES[2].file);
  assert.equal(F.base64(new Uint8Array(bytes)), bytes.toString("base64"));
});

test("every font holds Yoruba, the naira sign and each marked letter's glyph", () => {
  const needed = [..."ẹọṣẸỌṢńǹéè₦̀́̄…–·"].map((c) => c.codePointAt(0));
  for (let b = 0; b < F.BASES.length; b++) for (let m = 0; m < F.MARKS.length; m++) needed.push(F.PUA + b * F.MARKS.length + m);
  for (const f of F.FILES) {
    const codes = cmapCodes(font(f.file));
    for (const c of needed) assert.ok(codes.has(c), f.file + " lacks U+" + c.toString(16).toUpperCase());
  }
});

test("the three files, small enough for a phone", () => {
  assert.deepEqual(JSON.parse(JSON.stringify(F.FILES.map((f) => [f.family, f.style]))), [["NotoSans", "normal"], ["NotoSans", "bold"], ["NotoMono", "normal"]]);
  for (const f of F.FILES) assert.ok(font(f.file).length < 125 * 1024, f.file);
});
