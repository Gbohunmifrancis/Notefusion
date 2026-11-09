/**
 * The Library's list as months (audit L42): a long library sorted by date read as one flat run of rows, with nothing
 * to say where October ended. Given the sheets already sorted (newest or oldest first), this puts a month's name above
 * the first sheet of each month, on the phone's calendar: "November" this year, "December 2025" before it. A library
 * that all falls in one month gets no header, as it would only repeat what every row says. Results not saved yet come
 * first, under their own header (`withUnsavedFirst`). Pure; tests:
 * libraryMonths.test.ts. Each sheet's time comes from `savedAt` (the screen passes `sheetMeta.parseUtc`), so this
 * imports nothing and runs under `node --test` as it is.
 */

const MONTHS = [
  "January",
  "February",
  "March",
  "April",
  "May",
  "June",
  "July",
  "August",
  "September",
  "October",
  "November",
  "December",
];

export type LibraryEntry<T> =
  | { kind: "month"; key: string; label: string }
  /** `first`: the first row under its header (or of the list), which has no divider above it. */
  | { kind: "sheet"; item: T; first: boolean };

/** The month's name as a header says it: the year only when it is not this one. */
export function monthLabel(at: Date, now: Date): string {
  const month = MONTHS[at.getMonth()]!;
  return at.getFullYear() === now.getFullYear() ? month : `${month} ${at.getFullYear()}`;
}

/** `always`: a header even when every sheet falls in one month (they follow another group, and need their own name). */
export function withMonthHeaders<T>(
  sorted: readonly T[],
  savedAt: (item: T) => number,
  now: Date,
  always = false,
): LibraryEntry<T>[] {
  const monthOf = (item: T) => {
    const at = new Date(savedAt(item));
    return { key: `${at.getFullYear()}-${at.getMonth()}`, at };
  };
  const months = new Set(sorted.map((i) => monthOf(i).key));
  if (months.size < 2 && !always) return sorted.map((item, i) => ({ kind: "sheet", item, first: i === 0 }));
  const out: LibraryEntry<T>[] = [];
  let last: string | null = null;
  for (const item of sorted) {
    const { key, at } = monthOf(item);
    const first = key !== last;
    if (first) out.push({ kind: "month", key: `month-${key}`, label: monthLabel(at, now) });
    out.push({ kind: "sheet", item, first });
    last = key;
  }
  return out;
}

/** The header over the results their owner has not saved yet. */
export const NOT_SAVED_LABEL = "Not saved yet";

/**
 * The Library with its unsaved results first, in a group of their own under "Not saved yet": a finished transcription
 * is filed by the server but is its owner's to save, and one left unsaved used to be nowhere in the Library (and off
 * Home after a day). The saved sheets follow by month as before, each month named once there is such a group above
 * them. With nothing unsaved the list is exactly `withMonthHeaders`.
 */
export function withUnsavedFirst<T>(
  sorted: readonly T[],
  unsaved: (item: T) => boolean,
  savedAt: (item: T) => number,
  now: Date,
): LibraryEntry<T>[] {
  const loose = sorted.filter(unsaved);
  if (loose.length === 0) return withMonthHeaders(sorted, savedAt, now);
  return [
    { kind: "month", key: "not-saved", label: NOT_SAVED_LABEL },
    ...loose.map((item, i): LibraryEntry<T> => ({ kind: "sheet", item, first: i === 0 })),
    ...withMonthHeaders(sorted.filter((i) => !unsaved(i)), savedAt, now, true),
  ];
}
