import { test } from "node:test";
import assert from "node:assert/strict";
import { NOT_SAVED_LABEL, monthLabel, withMonthHeaders, withUnsavedFirst } from "./libraryMonths.ts";

// Local dates: the headers are read on the phone's calendar.
const now = new Date(2026, 10, 5, 9, 41);
const sheet = (id: string, d: Date) => ({ id, at: d.getTime() });
const savedAt = (s: { at: number }) => s.at;

test("a month's name, with its year only when it is not this one", () => {
  assert.equal(monthLabel(new Date(2026, 10, 1), now), "November");
  assert.equal(monthLabel(new Date(2025, 11, 25), now), "December 2025");
});

test("one month: no header, only the first row is first", () => {
  const rows = withMonthHeaders([sheet("a", new Date(2026, 10, 4)), sheet("b", new Date(2026, 10, 1))], savedAt, now);
  assert.deepEqual(
    rows.map((r) => (r.kind === "sheet" ? `${r.item.id}${r.first ? "*" : ""}` : r.label)),
    ["a*", "b"],
  );
});

test("several months: a header above each month's first sheet, newest or oldest first", () => {
  const newest = [
    sheet("a", new Date(2026, 10, 4)),
    sheet("b", new Date(2026, 10, 1)),
    sheet("c", new Date(2026, 9, 31, 23, 30)),
    sheet("d", new Date(2025, 11, 25)),
  ];
  const read = (list: typeof newest) =>
    withMonthHeaders(list, savedAt, now).map((r) => (r.kind === "sheet" ? `${r.item.id}${r.first ? "*" : ""}` : r.label));
  assert.deepEqual(read(newest), ["November", "a*", "b", "October", "c*", "December 2025", "d*"]);
  assert.deepEqual(read([...newest].reverse()), ["December 2025", "d*", "October", "c*", "November", "b*", "a"]);
});

test("header keys are unique per month", () => {
  const rows = withMonthHeaders([sheet("a", new Date(2026, 10, 4)), sheet("b", new Date(2025, 10, 4))], savedAt, now);
  const keys = rows.filter((r) => r.kind === "month").map((r) => (r.kind === "month" ? r.key : ""));
  assert.equal(new Set(keys).size, 2);
});

test("an empty list stays empty", () => {
  assert.deepEqual(withMonthHeaders([], savedAt, now), []);
});

test("results not saved yet come first under their own header, and the saved ones keep their months below", () => {
  const list = [
    { id: "a", at: new Date(2026, 10, 4).getTime(), loose: false },
    { id: "u1", at: new Date(2026, 10, 3).getTime(), loose: true },
    { id: "b", at: new Date(2026, 10, 1).getTime(), loose: false },
    { id: "u2", at: new Date(2026, 8, 12).getTime(), loose: true },
  ];
  const read = (rows: typeof list) =>
    withUnsavedFirst(rows, (s) => s.loose, savedAt, now).map((r) => (r.kind === "sheet" ? `${r.item.id}${r.first ? "*" : ""}` : r.label));
  assert.equal(NOT_SAVED_LABEL, "Not saved yet");
  // One month of saved sheets still gets its name here: without it they would read as part of the group above.
  assert.deepEqual(read(list), ["Not saved yet", "u1*", "u2", "November", "a*", "b"]);
  // Only unsaved ones: the header and the rows.
  assert.deepEqual(read(list.filter((s) => s.loose)), ["Not saved yet", "u1*", "u2"]);
  // Nothing unsaved: the list as it always was.
  assert.deepEqual(read(list.filter((s) => !s.loose)), ["a*", "b"]);
});
