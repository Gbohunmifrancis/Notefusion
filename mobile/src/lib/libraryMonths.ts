/**
 * The Library's list as months (audit L42): a long library sorted by date read as one flat run of rows, with nothing
 * to say where October ended. Given the sheets already sorted (newest or oldest first), this puts a month's name above
 * the first sheet of each month, on the phone's calendar: "November" this year, "December 2025" before it. A library
 * that all falls in one month gets no header, as it would only repeat what every row says. Pure; tests:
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

export function withMonthHeaders<T>(sorted: readonly T[], savedAt: (item: T) => number, now: Date): LibraryEntry<T>[] {
  const monthOf = (item: T) => {
    const at = new Date(savedAt(item));
    return { key: `${at.getFullYear()}-${at.getMonth()}`, at };
  };
  const months = new Set(sorted.map((i) => monthOf(i).key));
  if (months.size < 2) return sorted.map((item, i) => ({ kind: "sheet", item, first: i === 0 }));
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
