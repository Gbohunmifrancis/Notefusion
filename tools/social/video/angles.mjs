// What each scheduled video is about, so twelve a day are twelve different videos: who it speaks to, the feature it
// opens on (`lead`, a take id: the first beat must be that take; one angle per take, so a day's twelve open on twelve
// different features), and how it is told (`FORMATS`). Each is grounded in
// the brand brief (docs/marketing/brand-brief.md); Claude writes the hook and captions for it and is also shown the
// recent posts. A run by hand with an idea uses the idea instead.
export const ANGLES = [
  { lead: "parts", text: "Choir directors who still write the alto, tenor and bass parts out by hand: show the four parts." },
  { lead: "learn-part", text: "A chorister learning their own part before Sunday: Learn my part, one voice loud, looped and slowed." },
  { lead: "hum-record", text: "Someone who can hum a tune but cannot read the staff: hum it, read it in solfa." },
  { lead: "hymn-finder", text: "A hymn you half remember and cannot name: the hymn finder names it from a hummed line." },
  { lead: "staff", text: "Music teachers and sight-singing classes: the same tune shown as staff and as solfa." },
  { lead: "hymn-library", text: "The free hymn library: hymns with their solfa line by line under the words." },
  { lead: "hymnbook", text: "A tune hummed into a phone coming back as the published hymnbook version." },
  { lead: "practice-path", text: "Practice that feels like a game: levels, a streak, XP and a path of short drills, a few minutes a day." },
  { lead: "game-which-note", text: "Ear training as a game: hear doh, then a note, and name it. How good is your ear?" },
  { lead: "game-staff", text: "Learning to read the staff: a note lands on the stave, tap its solfa before the time runs out." },
  { lead: "game-hymn", text: "A quiz for church people: can you name the hymn from its first few notes?" },
  { lead: "game-scale", text: "Major, minor, pentatonic: can you tell the scales apart by ear? A game that teaches it." },
  { lead: "piano-roll", text: "Someone who wants to play a hymn on the piano without reading music: the notes fall onto the keys, each one labelled." },
  { lead: "play-along", text: "Learning a tune on the keyboard note by note: the roll waits until you press the right key." },
  { lead: "slow-loop", text: "A hard passage before rehearsal: slow it down and loop the bars until it is in your ear." },
  { lead: "transpose", text: "The tune sits too high for the choir: move it down a tone; the solfa stays the same, only doh moves." },
  { lead: "fix-note", text: "A note came out wrong: fix it by typing what you would say to a choir member." },
  { lead: "song-link", text: "A song you heard on YouTube, Spotify or Apple Music: paste the link and get its melody written out." },
  { lead: "sheet-photo", text: "An old hymnbook page or a printed score: take a photo and get it in solfa." },
  { lead: "library", text: "Every tune you transcribe is kept: your own library of sheets, searchable, ready for Sunday." },
  { lead: "solfa", text: "Tonic solfa readers who were handed staff notation: the same tune, in the solfa they read." },
  { lead: "home", text: "Three free transcriptions every week: record, upload, paste a link or a photo, and try it." },
];

/** How a video is told; one per slot of the day, turning with the days, so the same angle is not told the same way twice. */
export const FORMATS = [
  "POV: open on the moment the viewer is in (\"POV: rehearsal is tonight and...\"), then the app solving it.",
  "A quiz to the viewer: ask them to guess or answer in the hook, then show the answer in the app.",
  "A quick how-to in steps: \"How to ... in 3 steps\", one step a beat.",
  "Before and after: the old way in the hook (writing parts by hand, guessing the notes), the app's way after.",
  "A challenge: dare the viewer to try it or beat a score.",
  "A myth or a mistake people make, corrected by what the screen shows.",
  "A list: \"3 things you didn't know your phone could do for your choir\"-style, one thing a beat.",
  "A story in first person, the creator talking about their own week (\"I lead a church choir. This saved my Thursday.\").",
  "A reply to a question someone could have asked in the comments (\"Can it read a photo of a hymnbook?\"), answered on screen.",
  "A plain demonstration, no setup: the feature working from the first second, captions saying what it does.",
  "Teacher's tip: what a music teacher would tell a student, with the app showing it.",
  "Relatable church-music humour in the hook (the alto line nobody can find), then the fix.",
];

/** The tunes the piano can play under a video whose takes show no particular tune: one a slot, turning with the days. */
export const FREE_TUNES = [
  "holy-holy-holy", "abide-with-me", "praise-my-soul-the-king-of-heaven", "all-hail-the-power-of-jesus-name",
  "o-god-our-help-in-ages-past", "when-i-survey-the-wondrous-cross", "what-a-friend-we-have-in-jesus",
  "it-is-well-with-my-soul", "crown-him-with-many-crowns", "lead-kindly-light", "jesus-loves-me",
];

/**
 * Which run of the day this is (UTC hour / 2), and what it gets: an angle, a format and a tune, each turning on its own
 * step so the same slot is different every day and the twelve of a day are twelve different angles; dark and light
 * alternate, and the captions' look (director.mjs LOOKS) turns too.
 */
export function angleFor(date = new Date()) {
  const slot = Math.floor(date.getUTCHours() / 2);
  const day = Math.floor(Date.UTC(date.getUTCFullYear(), date.getUTCMonth(), date.getUTCDate()) / 86_400_000);
  const angle = ANGLES[(day * 5 + slot) % ANGLES.length];
  return {
    slot,
    angle: angle.text,
    lead: angle.lead,
    format: FORMATS[(day * 7 + slot * 5) % FORMATS.length],
    tune: FREE_TUNES[(day * 3 + slot) % FREE_TUNES.length],
    theme: slot % 2 === 0 ? "dark" : "light",
    look: ["white", "blue", "ink"][(day + slot) % 3],
  };
}
