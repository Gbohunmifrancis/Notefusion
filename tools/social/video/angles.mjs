// What each scheduled video is about, so twelve a day are twelve different videos: who it speaks to and what it shows.
// Each is grounded in the brand brief (docs/marketing/brand-brief.md); Claude writes the hook and captions for it and is
// also shown the recent posts. A run by hand with an idea uses the idea instead.
export const ANGLES = [
  "Choir directors who still write the alto, tenor and bass parts out by hand: show the four parts.",
  "A chorister learning their own part before Sunday: Learn my part, one voice loud, looped and slowed.",
  "Someone who can hum a tune but cannot read the staff: hum it, read it in solfa.",
  "A hymn you half remember and cannot name: the hymn finder names it from a hummed line.",
  "Music teachers and sight-singing classes: the same tune shown as staff and as solfa.",
  "Church pianists and organists who need the staff for a tune the choir sings by ear.",
  "The free hymn library: hymns with their solfa line by line under the words.",
  "A tune hummed into a phone coming back as the published hymnbook version.",
  "Finding the doh: the app says which key it is in (Doh is G) before you sing a note.",
  "Choir rehearsal tonight, no sheet music: hum the line and share the sheet with the choir.",
  "Practice that grows with you, from first steps to harder lines.",
  "Three free transcriptions every week: hum a tune and try it.",
];

/** Which run of the day this is (UTC hour / 2), and the angle for it: the same slot gets a different one each day. */
export function angleFor(date = new Date()) {
  const slot = Math.floor(date.getUTCHours() / 2);
  const day = Math.floor(Date.UTC(date.getUTCFullYear(), date.getUTCMonth(), date.getUTCDate()) / 86_400_000);
  return { slot, angle: ANGLES[(day * 5 + slot) % ANGLES.length], theme: slot % 2 === 0 ? "dark" : "light" };
}
