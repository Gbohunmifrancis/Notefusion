import { test } from "node:test";
import assert from "node:assert/strict";
import {
  autoSavedLine,
  autoSavedRowLine,
  choirToast,
  filedToast,
  folderNamed,
  isUnopened,
  offlineToast,
  takeKind,
  unsavedStillShown,
} from "./savedSheet.ts";

test("a move to a folder says where the sheets went, or that they left their folder", () => {
  assert.equal(filedToast(1, "Sunday choir"), "Moved to Sunday choir");
  assert.equal(filedToast(3, "Sunday choir"), "3 sheets moved to Sunday choir");
  assert.equal(filedToast(1, null), "Taken out of its folder");
  assert.equal(filedToast(2, null), "2 sheets taken out of their folders");
});

test("sharing with the choir says it was shared, or taken back out", () => {
  assert.equal(choirToast(1, true), "Shared with your choir");
  assert.equal(choirToast(4, true), "4 sheets shared with your choir");
  assert.equal(choirToast(1, false), "Taken out of the choir library");
  assert.equal(choirToast(2, false), "2 sheets taken out of the choir library");
});

test("keeping a sheet offline says it is on the phone, or no longer", () => {
  assert.equal(offlineToast(true), "Kept on this phone for offline use");
  assert.equal(offlineToast(false), "No longer kept on this phone");
});

test("the line under a fresh sheet's title names the kind of take", () => {
  assert.equal(takeKind({}), "Hummed");
  assert.equal(takeKind({ separated: true }), "Song");
  assert.equal(takeKind({ partsSource: "heard" }), "Choir");
  assert.equal(takeKind({ chordsSource: "heard" }), "Chords");
  assert.equal(takeKind({ separated: true, chordsSource: "heard" }), "Song", "a song's chords are its backing");
});

test("a sheet is unopened only while the server filed it and its owner has not opened it", () => {
  assert.equal(isUnopened({ savedAutomatically: true, openedAtUtc: null }), true);
  assert.equal(isUnopened({ savedAutomatically: true, openedAtUtc: "2026-10-18T17:42:00Z" }), false);
  assert.equal(isUnopened({ savedAutomatically: false }), false);
  assert.equal(isUnopened({}), false, "an older server's sheet");
});

// The evening of the day the rows below were filed.
const thatEvening = new Date(2026, 9, 18, 23, 0).getTime();

test("the row's line is the time it was filed on the phone's clock", () => {
  const d = new Date(2026, 9, 18, 18, 42);
  assert.equal(autoSavedLine(d.toISOString(), thatEvening), "Not saved · 6:42pm");
  // The API's date without its zone is still UTC.
  assert.equal(autoSavedLine(d.toISOString().replace(/Z$/, ""), thatEvening), "Not saved · 6:42pm");
});

test("the row's time is the 12-hour clock the free reset is written in", () => {
  assert.equal(autoSavedLine(new Date(2026, 9, 18, 18, 0).toISOString(), thatEvening), "Not saved · 6pm");
  assert.equal(autoSavedLine(new Date(2026, 9, 18, 0, 5).toISOString(), thatEvening), "Not saved · 12:05am");
  assert.equal(autoSavedLine(new Date(2026, 9, 18, 12, 30).toISOString(), thatEvening), "Not saved · 12:30pm");
});

test("past the day Home shows it for, an unsaved row in the Library says its day, with the year when it is not this one", () => {
  const filed = new Date(2026, 9, 18, 18, 42).toISOString();
  assert.equal(autoSavedLine(filed, new Date(2026, 9, 19, 18, 0).getTime()), "Not saved · 6:42pm");
  assert.equal(autoSavedLine(filed, new Date(2026, 9, 19, 19, 0).getTime()), "Not saved · 18 Oct");
  assert.equal(autoSavedLine(filed, new Date(2027, 0, 3).getTime()), "Not saved · 18 Oct 2026");
  assert.equal(autoSavedRowLine({ createdAtUtc: filed, folder: "Choir" }, true, new Date(2026, 10, 9).getTime()), "Not saved · 18 Oct · Choir");
});

test("under the opening, a filed sheet's line names its folder on All, never inside the folder", () => {
  const createdAtUtc = new Date(2026, 9, 18, 17, 10).toISOString();
  assert.equal(autoSavedRowLine({ createdAtUtc, folder: "Choir" }, true, thatEvening), "Not saved · 5:10pm · Choir");
  assert.equal(autoSavedRowLine({ createdAtUtc, folder: "Choir" }, false, thatEvening), "Not saved · 5:10pm");
  assert.equal(autoSavedRowLine({ createdAtUtc, folder: null }, true, thatEvening), "Not saved · 5:10pm");
});

test("an unsaved result stays among Home's recent ones for a day, then leaves the phone", () => {
  const now = Date.parse("2026-11-03T16:00:00Z");
  assert.equal(unsavedStillShown({ createdAtUtc: "2026-11-03T09:00:00Z" }, now), true);
  assert.equal(unsavedStillShown({ createdAtUtc: "2026-11-02T16:30:00" }, now), true, "the API's zoneless UTC");
  assert.equal(unsavedStillShown({ createdAtUtc: "2026-11-02T15:59:00Z" }, now), false);
  assert.equal(unsavedStillShown({ createdAtUtc: "not a date" }, now), false);
});

test("a new folder's name finds an existing folder in any case, in that folder's spelling", () => {
  const folders = ["Easter service", "Sunday choir"];
  assert.equal(folderNamed("sunday choir", folders), "Sunday choir");
  assert.equal(folderNamed("  SUNDAY CHOIR ", folders), "Sunday choir");
  assert.equal(folderNamed(" Harvest ", folders), "Harvest");
  assert.equal(folderNamed("Sunday", folders), "Sunday");
});
