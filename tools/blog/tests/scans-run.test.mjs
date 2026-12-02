import test from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { fitBar, melodyOf, nameFromSung, personFromCredit, runImport } from "../import/scans-run.mjs";

test("fitBar leaves a bar that adds up and fits one that does not by its last note", () => {
  assert.deepEqual(fitBar("G4:1 A4:1 B4:1", 3), { text: "G4:1 A4:1 B4:1", changed: false });
  assert.deepEqual(fitBar("G4:1 A4:1 B4:1.25", 3), { text: "G4:1 A4:1 B4:1", changed: true });
  assert.deepEqual(fitBar("G4:1 A4:.5", 3), { text: "G4:1 A4:2", changed: true });
  // A note of no length (a grace note the reader kept) is dropped.
  assert.deepEqual(fitBar("G4:1 Eb5:0 A4:2", 3), { text: "G4:1 A4:2", changed: false });
  // A bar far too long is scaled onto the quarter-beat grid.
  const r = fitBar("G4:2 A4:2 B4:2", 3);
  assert.equal(r.text.split(" ").reduce((a, t) => a + Number(t.split(":")[1]), 0), 3);
});

test("melodyOf keeps the pickup, fits the last bar to the pickup's complement and names the fitted bars", () => {
  const m = melodyOf({ time: "4/4", bars_text: [["G4:1", 1, 4], ["A4:2 B4:2", 4, 4], ["C5:2 D5:2.5", 4.5, 4], ["E5:2", 2, 4]] });
  assert.equal(m.pickup, 1);
  assert.equal(m.melody, "G4:1 | A4:2 B4:2 | C5:2 D5:2 | E5:3");
  assert.match(m.problems[0], /bar 3, 4/);
  assert.match(melodyOf({ time: "5/3", bars_text: [["G4:1", 1, 4]] }).problems[0], /not one the solfa grid bars/);
});

test("nameFromSung joins OCR's syllables and keeps the first phrase", () => {
  assert.equal(nameFromSung(["Vir- gin un - spot-ted, the Pro-phet fore - told, Should"]), "Virgin Unspotted");
  assert.equal(nameFromSung(["mf The Hol - ly and the J vy Now both are full"]), "The Holly and the J Vy Now");
  assert.equal(nameFromSung(["— ! ="]), null);
});

test("personFromCredit writes a credit line's name in title case", () => {
  assert.equal(personFromCredit("IRA D. SANKEY."), "Ira D. Sankey");
  assert.equal(personFromCredit("Geo. F. Root"), "Geo. F. Root");
  assert.equal(personFromCredit("“The Lord is nigh unto them that are of a broken heart; and saveth"), null);
});

test("runImport writes draft tunes, rejects merged pieces and finds our tunes in any key", () => {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), "scans-"));
  const tunes = path.join(dir, "tunes");
  fs.mkdirSync(tunes);
  // Ours: a tune in C; the book has it in D.
  fs.writeFileSync(path.join(tunes, "ours.json"), JSON.stringify({ name: "OURS", music: [{ name: "X", role: "Music" }], key: "C major", time: "4/4", tempo: 90, melody: "C4:1 D4:1 E4:1 F4:1 | G4:1 A4:1 B4:1 C5:1 | C5:1 B4:1 A4:1 G4:1 | F4:1 E4:1 D4:1 C4:1" }));
  const bar = (s) => [s, 4, 4];
  const pieces = [
    { number: 1, pages: ["pg-010", "pg-011"], notes: 16, time: "4/4", sharps: 2, sung: ["Hark the glad sound"], bars_text: [bar("D4:1 E4:1 F#4:1 G4:1"), bar("A4:1 B4:1 C#5:1 D5:1"), bar("D5:1 C#5:1 B4:1 A4:1"), bar("G4:1 F#4:1 E4:1 D4:1")] },
    { number: 2, pages: ["pg-012"], notes: 16, time: "3/4", sharps: 0, sung: ["Come ye lof-ty, come, ye low-ly"], bars_text: [["G4:1 A4:1 B4:1", 3, 3], ["C5:1 B4:1 A4:1", 3, 3], ["G4:1 F4:1 E4:1", 3, 3], ["D4:1 E4:1 F4:1", 3, 3], ["G4:1 G4:1 C5:1", 3, 3], ["C5:3", 3, 3]] },
    { number: 3, pages: ["a", "b", "c", "d", "e", "f", "g"], notes: 200, time: "4/4", bars_text: [] },
  ];
  const r = runImport({ book: "carols-new-and-old-1", pieces, today: "2026-12-02", tunesDir: tunes, reportDir: dir, dryRun: false, log: () => {} });
  assert.equal(r.duplicates[0].ours, "ours");
  assert.match(r.rejected[0].reason, /several pieces/);
  assert.equal(r.drafts.length, 1);
  const t = JSON.parse(fs.readFileSync(path.join(tunes, `${r.drafts[0].slug}.json`), "utf8"));
  assert.equal(t.title, "Come Ye Lofty");
  assert.equal(t.draft, true);
  assert.equal(t.reviewed, false);
  assert.deepEqual(t.occasions, ["Christmas"]);
  assert.match(t.sourceUrl, /^https:\/\/archive\.org\/details\/chricarolsn00bram\/page\/n11\//);
  fs.rmSync(dir, { recursive: true });
});
