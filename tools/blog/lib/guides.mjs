// The guides (/guides, /guides/<slug>): answer-first pages on the questions people put to a search engine or an AI
// assistant about Tonic Solfa ("what is tonic solfa", "tonic solfa vs staff notation", "how do I convert a song to
// tonic solfa", "which app writes tonic solfa"). Each opens with the short answer in a sentence or three, the way an
// assistant quotes a source, then the detail: a table, steps, and questions marked up as FAQPage. What a page says of
// another app is only what that app's own listing says (render-tools.mjs COMPARISONS), named and dated, never its
// price or ratings. The same text, as plain text, is llms-full.txt (llmsFull), for the assistants that read it.
import { ORIGIN, ASSET_VERSION, WHATSAPP_PATH, MUSIC_OPEN } from "./site.mjs";
import { escapeHtml } from "./util.mjs";
import { page, breadcrumbs, breadcrumbLd, ctaBox, PUBLISHER } from "./layout.mjs";
import { tryBox, sample, faqSection, faqLd, STYLES, TRY_SCRIPTS, COMPARISONS, comparedOn, TOOLS_PATH } from "./render-tools.mjs";
import { SAMPLE_HYMN } from "./render-home.mjs";

export const GUIDES_PATH = "/guides";
export const GUIDES_PUBLISHED = "2026-11-17";
/** The day the guides last changed: their sitemap date and dateModified. */
export const GUIDES_UPDATED = "2026-12-09";

/** "2,500": the hymns we hold, rounded down to the hundred, so a page never claims one more than the site has. */
const hymnsOver = (n) => (Math.floor(n / 100) * 100).toLocaleString("en-GB");

const SYLLABLES = [
  ["doh", "d", "1st, the key note", "C", "G"],
  ["ray", "r", "2nd", "D", "A"],
  ["me", "m", "3rd", "E", "B"],
  ["fah", "f", "4th", "F", "C"],
  ["soh", "s", "5th", "G", "D"],
  ["lah", "l", "6th (the key note of a minor key)", "A", "E"],
  ["te", "t", "7th", "B", "F♯"],
];

const table = (head, rows) => `<div class="tool-table">
<table>
  <thead><tr>${head.map((h) => `<th scope="col">${escapeHtml(h)}</th>`).join("")}</tr></thead>
  <tbody>
${rows.map(([first, ...rest]) => `    <tr><th scope="row">${escapeHtml(first)}</th>${rest.map((c) => `<td>${escapeHtml(c)}</td>`).join("")}</tr>`).join("\n")}
  </tbody>
</table>
</div>`;

const GUIDES = [
  {
    slug: "what-is-tonic-solfa",
    name: "What is Tonic Solfa?",
    title: "What Is Tonic Solfa? Movable Doh Explained Simply | NoteFusion",
    description: "Tonic Solfa writes music with the syllables d r m f s l t, doh always the key note. How it works, how to read its rhythm, and where it is used.",
    h1: "What is Tonic Solfa?",
    answer: "Tonic Solfa is a way of writing music with syllables instead of notes on a staff: doh, ray, me, fah, soh, lah, te (d r m f s l t). Doh is always the key note of the song, so a tune is written the same way in every key. Bar lines and colons show the rhythm. John Curwen developed it in England in the 1840s, and church choirs across Africa and beyond still learn their parts from it.",
    body: () => `<h2>The seven syllables</h2>
<p>Each note of the scale has a syllable, written by its first letter. Doh is the key note; the others are counted up from it.</p>
${table(["Syllable", "Written", "Step of the scale", "In the key of C", "In the key of G"], SYLLABLES)}
<p>Because doh moves with the key (“movable doh”), the tune of a hymn is written with the same syllables whether the choir sings it in C or in G. A singer learns how the notes sound against doh, not which key they are in.</p>

<h2>Minor keys</h2>
<p>A minor key is written with lah as its key note, the way hymn books print it: a tune in A minor has doh on C and ends on lah.</p>

<h2>Sharps and flats</h2>
<p>A note raised by a semitone changes its vowel to “e” (a raised fah is <strong>fe</strong>, a raised soh is <strong>se</strong>); a note lowered by a semitone changes it to “a” (a lowered te is <strong>ta</strong>, a lowered me is <strong>ma</strong>). The name follows where the note is going: fe leads up to soh, ta falls back to lah.</p>

<h2>High and low notes</h2>
<p>A mark above or after a syllable puts it an octave higher (d′, the top doh), and a mark below or after it an octave lower (s,, the soh below doh). Notes without a mark sit in the octave from doh up to te.</p>

<h2>Rhythm</h2>
<p>Tonic Solfa shows time with punctuation between the syllables rather than with note shapes:</p>
<ul>
  <li><strong>|</strong> a bar line, and <strong>:</strong> the start of each beat (a short bar line marks the middle of a four-beat bar).</li>
  <li><strong>.</strong> splits a beat in half, and <strong>,</strong> into quarters.</li>
  <li><strong>–</strong> holds the note before it through the beat; an empty beat is a rest.</li>
</ul>
<p>So <code>| d :d .r | m :– |</code> is two beats of doh and doh-ray, then me held for two beats.</p>

<h2>Where it comes from, and where it is used</h2>
<p>John Curwen (1816–1880), an English minister, built Tonic Sol-fa in the 1840s from Sarah Glover's Norwich Sol-fa, to teach whole congregations to sing at sight. He spelt the syllables so each starts with a different letter (te rather than si) and added the hand signs still used in classrooms. Missionaries and teachers took it around the world. It is how many choirs in Nigeria, Ghana, Kenya, South Africa and across Africa read their parts, and it lives on in schools in the UK and elsewhere, through the Kodály method's movable doh.</p>

<h2>Getting any tune in Tonic Solfa</h2>
<p>You can write it out by hand (see <a href="${GUIDES_PATH}/how-to-convert-a-song-to-tonic-solfa">how to convert a song to Tonic Solfa</a>), or let <a href="${TOOLS_PATH}/tonic-solfa-converter">NoteFusion's Tonic Solfa converter</a> do it: sing, hum or play the tune, upload a recording, paste a song link or photograph the sheet music, and it writes the solfa with the staff notation under it.</p>`,
    faq: [
      { q: "Is Tonic Solfa the same as solfège?", a: "They share the syllables but not the system. In fixed-do solfège, used in much of Europe and Latin America, do always means the note C. In Tonic Solfa, doh is the key note of each song, so it moves with the key." },
      { q: "Why is it te and not ti or si?", a: "John Curwen changed si to te so that every syllable starts with a different letter and can be written as one: d r m f s l t. American books often spell it ti." },
      { q: "Who invented Tonic Solfa?", a: "John Curwen developed Tonic Sol-fa in England in the 1840s, building on Sarah Ann Glover's Norwich Sol-fa." },
      { q: "Can I turn staff notation into Tonic Solfa?", a: "Yes. Find the key from the key signature, call its key note doh, and name each note by its step from doh. NoteFusion does it from a photo or PDF of the page." },
    ],
  },
  {
    slug: "tonic-solfa-vs-staff-notation",
    name: "Tonic Solfa vs staff notation",
    title: "Tonic Solfa vs Staff Notation: Which to Use When | NoteFusion",
    description: "Tonic Solfa and staff notation side by side: how each shows pitch, rhythm and key, which is quicker to learn, and why many choirs use both.",
    h1: "Tonic Solfa vs staff notation",
    answer: "Staff notation shows the exact pitch of every note on five lines; Tonic Solfa shows where each note sits in the key, with syllables (d r m f s l t). Staff is the language of instruments and a fixed key. Solfa is quicker for singers to learn and reads the same in any key. Many choirs use both: solfa to learn their parts, staff for the instruments.",
    body: () => `<h2>Side by side</h2>
${table(["", "Tonic Solfa", "Staff notation"], [
  ["Pitch is shown as", "A syllable: its step in the key (d r m f s l t)", "A note's place on five lines and the clef"],
  ["Changing the key", "Nothing changes but the doh at the top", "Every note moves and the key signature changes"],
  ["Rhythm is shown by", "Bar lines, colons, dots and dashes between syllables", "Note shapes, flags, beams and rests"],
  ["Learning to read it", "Days to start singing from it", "Months to read fluently"],
  ["Best for", "Singers, choirs, sight-singing, ear training", "Instruments, conductors, exact printed keys"],
  ["Choir parts", "Four lines of solfa under one doh", "Two or four staves"],
  ["Typing and sending", "Plain text: easy to type and share", "Needs notation software or a photo"],
])}

<h2>What staff notation does better</h2>
<ul>
  <li>An instrumentalist plays the written note at once, without working out the key.</li>
  <li>Long, chromatic or fast-changing music stays readable, where solfa fills up with fe, ta and key changes.</li>
  <li>Almost all published music for instruments, and most of the world's choral music, is printed in it.</li>
</ul>

<h2>What Tonic Solfa does better</h2>
<ul>
  <li>A singer reads how a note sounds against the key, which is how a voice finds it.</li>
  <li>The same hymn reads the same in any key, so a choir can move it up or down for its voices without re-learning it.</li>
  <li>It is quick to teach a whole choir, and quick to write out by hand or type into a message.</li>
</ul>

<h2>Moving between them</h2>
<p>From staff to solfa: read the key signature, call its key note doh (lah for a minor key), and name every note by its step from doh. From solfa to staff: put doh on the key note and write each syllable at its step above it. <a href="${TOOLS_PATH}/sheet-music-to-tonic-solfa">NoteFusion reads a photo or PDF of staff notation</a> and writes the solfa, or a page of solfa and writes the staff, and every transcription it makes has both, one under the other.</p>`,
    faq: [
      { q: "Is Tonic Solfa easier than staff notation?", a: "For singers, usually yes: most people sing simple tunes from solfa within days, because each syllable says how the note sounds in the key. Staff notation takes longer but says more, especially for instruments." },
      { q: "Can a piano or keyboard player use Tonic Solfa?", a: "Yes, once they know the key: doh is the key note, so in G doh is G, ray is A, and so on. Many church keyboardists play from solfa this way." },
      { q: "Should a choir learn both?", a: "Many do. Solfa lets the singers learn their parts fast; staff lets them read published music and work with the band. A sheet with both, like NoteFusion's, teaches one through the other." },
    ],
  },
  {
    slug: "how-to-convert-a-song-to-tonic-solfa",
    name: "How to convert a song to Tonic Solfa",
    title: "How to Convert a Song to Tonic Solfa, Step by Step | NoteFusion",
    description: "How to convert any song to Tonic Solfa: find doh, name each note, mark the octave and the rhythm. Or let NoteFusion write it from a recording or link.",
    h1: "How to convert a song to Tonic Solfa",
    answer: "Find the song's key note and call it doh. Name every note of the melody by its step in the scale (d r m f s l t), mark the notes above or below that octave, and set the rhythm in bars with a colon before each beat. Or let NoteFusion do it: hum the tune, upload the song, paste its YouTube, Spotify or Apple Music link, or photograph the sheet music, and it writes the Tonic Solfa and the staff notation for you.",
    steps: [
      ["Get the melody", "Sing it, play it on a keyboard, or read it from sheet music: you need the tune itself, not the chords."],
      ["Find the key note, and call it doh", "Most tunes end on their key note. On sheet music, the key signature tells you. If the tune is minor and ends on lah, doh is a minor third above it."],
      ["Name each note from doh", "Count each note's step up from doh: d r m f s l t. A note a semitone off the scale is a chromatic: fe, se, ta, ma."],
      ["Mark the octave", "Mark notes above te as high (d′) and notes below doh as low (s,)."],
      ["Write the rhythm", "Draw a bar line for each bar and a colon before each beat; a dot halves a beat, a dash holds the note on."],
      ["Sing it back", "Sing the solfa against doh on a keyboard. Where it sounds wrong, the note or the doh is wrong."],
    ],
    body: (g) => `<h2>By hand, in six steps</h2>
<ol>
${g.steps.map(([s, d]) => `  <li><strong>${escapeHtml(s)}.</strong> ${escapeHtml(d)}</li>`).join("\n")}
</ol>

<h2>In seconds, with NoteFusion</h2>
<p>NoteFusion writes the solfa for you in the browser at <a href="/app">notefusion.studio/app</a> or in the Android app:</p>
<ul>
  <li><strong>Sing, hum or play</strong> the tune into your phone or computer.</li>
  <li><strong>Upload a recording</strong> of the song. With a band behind the singer, the voice is separated from the instruments first.</li>
  <li><strong>Paste a link</strong> from YouTube, Spotify or Apple Music and choose the part of the song you want.</li>
  <li><strong>Photograph or upload sheet music</strong> (a photo or a PDF) to turn staff notation into solfa.</li>
</ul>
<p>It finds the doh, writes every note in movable-doh Tonic Solfa the way a hymn book prints it (la-based minor, chromatics, octave marks, bars), and puts the staff notation under it. If two dohs fit the tune, it asks which one your choir sings. You can change the key, fix a note, add alto, tenor and bass, and download a PDF.</p>
<p>Prefer WhatsApp? There is nothing to install: <a href="${WHATSAPP_PATH}">send the NoteFusion chat a voice note, a song link, a photo of the page or a hymn's name</a>, and the solfa comes back in the chat with a PDF.</p>
<p>Try it below: the first 30 seconds need no account.</p>`,
    faq: [
      { q: "Can I convert a YouTube song to Tonic Solfa?", a: "Yes. Paste the YouTube link into NoteFusion, pick the part of the song you want, and it separates the singer from the band and writes the melody in Tonic Solfa and staff notation. Spotify and Apple Music links work too." },
      { q: "Is it free?", a: "The first 30 seconds on the website need no account. A free account gets one full transcription with everything Pro has, then one a week of anything you sing, hum, play or upload (its first minute), with no card. Whole songs from links need Pro, or one song bought on its own." },
      { q: "What if the doh is wrong?", a: "When two keys fit the tune, NoteFusion asks which doh it is and rewrites the solfa for your choice. You can also set the key yourself, and change it later without re-transcribing." },
      { q: "Can it write the alto, tenor and bass?", a: "Yes. NoteFusion writes soprano, alto, tenor and bass under a tune on request, or reads a recording of a choir part by part." },
    ],
  },
  {
    slug: "tonic-solfa-apps",
    name: "Tonic Solfa apps",
    title: "Tonic Solfa Apps: Which Write Movable-Doh Solfa? | NoteFusion",
    description: "Which music apps write Tonic Solfa? What to look for in one (movable doh, la-based minor, chromatics, octave marks) and how the transcription apps compare.",
    h1: "Tonic Solfa apps: which ones write movable-doh solfa?",
    answer: "NoteFusion writes every transcription in movable-doh Tonic Solfa with the staff notation under it, from singing, humming, an uploaded song, a YouTube, Spotify or Apple Music link, or a photo of sheet music, in any browser and on Android. The other transcription apps compared below, Sing2Notes, Melody Scanner, ScoreCloud and Songscription, are made for staff notation; their own listings and websites don't mention Tonic Solfa (checked October and December 2026).",
    body: () => `<h2>What to look for</h2>
<ul>
  <li><strong>Movable doh.</strong> An app that calls C “do” in every key is using fixed-do solfège, not Tonic Solfa. In Tonic Solfa, doh is the key note of the song.</li>
  <li><strong>Minor keys on lah,</strong> as hymn books print them.</li>
  <li><strong>Chromatic notes by name</strong> (fe, se, ta, ma), not as sharps and flats.</li>
  <li><strong>Octave marks</strong> on high and low notes, and <strong>bars and beats</strong> in Curwen's rhythm.</li>
  <li><strong>Where the music comes from:</strong> your voice, a recording, a song link, or printed sheet music.</li>
  <li><strong>Parts</strong> for a choir, and a way to <strong>share</strong> the sheet: a PDF, or a link.</li>
</ul>

<h2>Transcription apps compared</h2>
${table(["App", "Made by", "Tonic Solfa", "Made for"], [
  ["NoteFusion", "NoteFusion", "Yes, movable doh, on every sheet", "Voices, songs, hymns and choirs; staff notation too"],
  ...COMPARISONS.map((c) => [c.other, c.maker, (c.rows.find(([what]) => /Tonic Solfa/.test(what)) || [])[2] || "Not in its listing", c.theyDo[0]]),
])}
<p class="tool-source">What this table says of each other app comes from its own listing or website (${COMPARISONS.map((c) => `${escapeHtml(c.other)}: ${escapeHtml(c.source)}, as of ${comparedOn(c)}`).join("; ")}), and may have changed since. None of them has anything to do with NoteFusion.</p>
<p>Side by side, one at a time: ${COMPARISONS.map((c) => `<a href="/compare/${c.slug}">NoteFusion and ${escapeHtml(c.other)}</a>`).join(", ")}.</p>

<h2>What NoteFusion writes</h2>
<p>Every transcription comes back in movable-doh Tonic Solfa as a hymn book prints it, with the doh named (“Doh is G”), bars and beats, octave marks and chromatics, the staff notation under it, and a piano to play it back. It also holds public-domain hymns already written out in solfa with their words, writes alto, tenor and bass under a tune, and marks a singer's part as they sing it back.</p>

${musicGuideSection()}

<h2>Without an app: Tonic Solfa on WhatsApp</h2>
<p>NoteFusion also answers on WhatsApp, on any phone. <a href="${WHATSAPP_PATH}">Send the NoteFusion chat</a> a voice note of a tune, a photo or PDF of sheet music, a YouTube, Spotify or Apple Music link, or a hymn's name, and it sends the Tonic Solfa back in the chat with a PDF of the sheet and a link to the full result. Type a voice part and a carol, such as “alto Silent Night”, and it sends that part as a practice track.</p>`,
    faq: [
      { q: "Is there an app that converts songs to Tonic Solfa?", a: "Yes. NoteFusion converts a sung, hummed or recorded tune, a song from a YouTube, Spotify or Apple Music link, or a photo of sheet music into movable-doh Tonic Solfa with the staff notation under it, on Android and in any browser." },
      { q: "Is there a free Tonic Solfa app?", a: "NoteFusion is free to start: 30 seconds on its website with no account, then one full transcription and one a week on a free account, with no card." },
      { q: "Does it work on iPhone?", a: "NoteFusion runs in any browser, Safari on iPhone and iPad included, at notefusion.studio/app. The installable app is on Android. On any phone with WhatsApp, you can also send NoteFusion a voice note and get the solfa back in the chat." },
    ],
  },
];

const guideUrl = (g) => `${GUIDES_PATH}/${g.slug}`;

/** A guide's own structured data: the article, and its steps where it has them. */
function guideLd(g, path) {
  const ld = [{
    "@context": "https://schema.org",
    "@type": "Article",
    headline: g.h1,
    description: g.description,
    abstract: g.answer,
    datePublished: GUIDES_PUBLISHED,
    dateModified: GUIDES_UPDATED,
    inLanguage: "en",
    url: ORIGIN + path,
    mainEntityOfPage: { "@type": "WebPage", "@id": ORIGIN + path },
    author: { "@type": "Organization", name: "NoteFusion", url: ORIGIN + "/" },
    publisher: PUBLISHER,
    about: { "@type": "Thing", name: "Tonic sol-fa", sameAs: "https://en.wikipedia.org/wiki/Tonic_sol-fa" },
  }];
  if (g.steps) ld.push({
    "@context": "https://schema.org",
    "@type": "HowTo",
    name: g.h1,
    description: g.answer,
    step: g.steps.map(([name, text], i) => ({ "@type": "HowToStep", position: i + 1, name, text })),
  });
  return ld;
}

function otherGuides(current) {
  return `<h2>More guides</h2>
<ul class="tool-links">
${GUIDES.filter((g) => g.slug !== current).map((g) => `  <li><a href="${guideUrl(g)}">${escapeHtml(g.name)}</a> <span>${escapeHtml(g.description.split(": ")[0].split(". ")[0])}.</span></li>`).join("\n")}
</ul>`;
}

function renderGuide(g, { hymnsBySlug }) {
  const path = guideUrl(g);
  const crumbs = [["/", "Home"], [GUIDES_PATH, "Guides"], [path, g.name]];
  const body = `${breadcrumbs(crumbs)}
<article class="post">
  <header class="post-header">
    <p class="kicker">Guide</p>
    <h1>${escapeHtml(g.h1)}</h1>
  </header>
  <div class="post-body">
<section class="answer" aria-labelledby="answer-title">
  <h2 id="answer-title">The short answer</h2>
  <p>${escapeHtml(g.answer)}</p>
</section>
${g.body(g, { hymnsBySlug })}
  </div>
${tryBox()}
${sample(hymnsBySlug.get(SAMPLE_HYMN))}
${faqSection(g.faq)}
  <div class="post-body">
${otherGuides(g.slug)}
<p class="tool-source">Written by the NoteFusion team, ${new Date(GUIDES_UPDATED + "T12:00:00Z").toLocaleDateString("en-GB", { day: "numeric", month: "long", year: "numeric", timeZone: "UTC" })}.</p>
  </div>
${ctaBox("guide-" + g.slug)}
</article>`;
  return page({
    path, title: g.title, description: g.description, body, bodyClass: "tool-page", ads: false, head: STYLES, scripts: TRY_SCRIPTS, ogType: "article",
    article: { published: GUIDES_PUBLISHED, modified: GUIDES_UPDATED, tags: ["Tonic Solfa"] },
    jsonLd: [...guideLd(g, path), breadcrumbLd(crumbs), faqLd(g.faq)],
  });
}

function renderGuidesIndex() {
  const crumbs = [["/", "Home"], [GUIDES_PATH, "Guides"]];
  const description = "Guides to Tonic Solfa: what it is, how it compares with staff notation, how to convert a song to solfa, and which apps write it.";
  const body = `${breadcrumbs(crumbs)}
<article class="post">
  <header class="post-header">
    <h1>Tonic Solfa guides</h1>
    <p class="post-lede">Short, plain answers to what people ask about Tonic Solfa, each with the detail behind it.</p>
  </header>
  <div class="post-body">
<ul class="tool-links tool-links-big">
${GUIDES.map((g) => `  <li><a href="${guideUrl(g)}">${escapeHtml(g.name)}</a> <span>${escapeHtml(g.description)}</span></li>`).join("\n")}
</ul>
<p>Or go straight to the <a href="${TOOLS_PATH}">free tools</a> and the <a href="/hymns">hymns in Tonic Solfa</a>.</p>
  </div>
${ctaBox("guides")}
</article>`;
  const list = {
    "@context": "https://schema.org",
    "@type": "ItemList",
    itemListElement: GUIDES.map((g, i) => ({ "@type": "ListItem", position: i + 1, name: g.name, url: ORIGIN + guideUrl(g) })),
  };
  return page({
    path: GUIDES_PATH, title: "Tonic Solfa Guides: Reading, Converting and Apps | NoteFusion", description, body, bodyClass: "tool-page", ads: false,
    head: `<link rel="stylesheet" href="/assets/tools.css?v=${ASSET_VERSION.toolsCss}">`, jsonLd: [breadcrumbLd(crumbs), list],
  });
}

/** Every guide page, as [urlPath, html]. `hymnsBySlug` must hold the sample hymn. */
export function renderGuidePages({ hymnsBySlug }) {
  if (!hymnsBySlug.get(SAMPLE_HYMN)) throw new Error(`the guides need the published hymn ${SAMPLE_HYMN}`);
  return [[GUIDES_PATH, renderGuidesIndex()], ...GUIDES.map((g) => [guideUrl(g), renderGuide(g, { hymnsBySlug })])];
}

export function guideSitemapEntries() {
  return [
    { loc: ORIGIN + GUIDES_PATH, lastmod: GUIDES_UPDATED, changefreq: "monthly", priority: "0.7" },
    ...GUIDES.map((g) => ({ loc: ORIGIN + guideUrl(g), lastmod: GUIDES_UPDATED, changefreq: "monthly", priority: "0.8" })),
  ];
}

/** The guides' names and addresses, for llms.txt and the footers. */
export const GUIDE_LINKS = GUIDES.map((g) => [guideUrl(g), g.name]);

/** HTML as plain text for llms-full.txt: links as "text (address)", lists and table rows on lines of their own. */
export function htmlToText(html) {
  return html
    .replace(/<a href="([^"]+)">([\s\S]*?)<\/a>/g, (_, href, text) => `${text} (${href.startsWith("/") ? ORIGIN + href : href})`)
    .replace(/<\/(th|td)>\s*(?=<t[hd])/g, " | ")
    .replace(/<\/?(p|li|tr|h[1-6]|ul|ol|table|thead|tbody|div|section)\b[^>]*>/g, "\n")
    .replace(/<[^>]+>/g, "")
    .replace(/&amp;/g, "&").replace(/&lt;/g, "<").replace(/&gt;/g, ">").replace(/&quot;/g, "\"").replace(/&#39;/g, "'")
    .split("\n").map((l) => l.replace(/\s+/g, " ").trim()).filter(Boolean).join("\n");
}

/**
 * The apps guide's section on writing a new song, by MUSIC_OPEN (site.mjs): "coming soon to Pro" while it is false, never a
 * date.
 */
export function musicGuideSection(open = MUSIC_OPEN) {
  return `<h2>An app that writes a new song into solfa</h2>
<p>The apps above write down music that already exists. ${open ? "NoteFusion can also" : "Coming soon to Pro, NoteFusion will also"} <a href="/tools/write-a-song">write a new song</a>: describe it or bring your own words, in English or Yorùbá, and it has one solo voice sing it over a band (the music is made with AI, by ElevenLabs Music), then writes that song down in Tonic Solfa and staff notation with alto, tenor and bass under the tune. ${open
    ? `It is part of Pro, with one free song to try, and Pro adds <a href="/tools/practice-grooves">practice grooves</a>: a percussion loop locked to the beats of any sheet.`
    : `It is not open yet; when it opens, a free account gets one song to try, and Pro also gets <a href="/tools/practice-grooves">practice grooves</a>: a percussion loop locked to the beats of any sheet.`}</p>`;
}

/** llms-full.txt's two facts on Write a song and Practice grooves, by MUSIC_OPEN. */
export function musicFacts(open = MUSIC_OPEN) {
  const when = open ? "Pro" : "coming soon to Pro, not open yet";
  return `- Write a song (${when}, ${ORIGIN}/tools/write-a-song): describe a song or give its words, in English or Yoruba, choose a style, voice, pace, length and 4/4 or 3/4; it is sung by one solo voice over a band (made with AI, by ElevenLabs Music; Claude drafts the words when none are given), and NoteFusion writes it down in Tonic Solfa and staff with soprano, alto, tenor and bass, the band kept as its backing. ${open ? "Pro: 10 songs a month; a free account: one song to try, once. In the web app." : "When it opens: Pro 10 songs a month; a free account one song to try, once. No date is set."}
- Practice grooves (${when}, ${ORIGIN}/tools/practice-grooves): a percussion-only loop in a chosen feel (Highlife, Afrobeats, Afro gospel, Jùjú, Church 3/4, Simple kit, Brushes ballad, or described), made at a sheet's tempo, cut to whole bars and played on the sheet's own beats. ${open ? "Pro: 30 a month; a free account: one to try, once." : "When it opens: Pro 30 a month; a free account one to try, once."}`;
}

/**
 * llms-full.txt: what NoteFusion is and does in plain facts, then every guide's short answer, its text and its
 * questions, so an assistant that reads the file has the whole of it in one place.
 */
export function llmsFull({ hymnCount, tuneCount, tools }) {
  const guides = GUIDES.map((g) => [
    `## ${g.h1}`,
    `${ORIGIN}${guideUrl(g)}`,
    "",
    `Short answer: ${g.answer}`,
    "",
    htmlToText(g.body(g, {})),
    "",
    ...g.faq.flatMap((f) => [`Q: ${f.q}`, `A: ${f.a}`, ""]),
  ].join("\n"));
  return `# NoteFusion — the full text for language models

> NoteFusion (notefusion.studio) transcribes music into Tonic Solfa (movable doh) and staff notation. This file holds the facts about it and the full text of its guides to Tonic Solfa. The short index is ${ORIGIN}/llms.txt.

## Facts

- What it is: a music transcription app that writes any tune in movable-doh Tonic Solfa with the staff notation under it.
- Where: in any web browser at ${ORIGIN}/app, and as an Android app (Google Play, com.notefusion.com). Sheets sync between them.
- On WhatsApp (${ORIGIN}${WHATSAPP_PATH}): send the NoteFusion chat a voice note of a tune, a photo or PDF of sheet music (caption "solfa" for a page printed in Tonic Solfa), a YouTube, Spotify or Apple Music link, or a hymn's name, and it answers with the Tonic Solfa as text, a PDF of the sheet and a link to the full result. "alto Silent Night" (a voice part and a carol) sends that part as a practice track in a voice note: Silent Night is free, the other carols come with Pro or the Christmas carol pack. "remind me" sets daily practice reminders, "link" connects the chat to a NoteFusion account, "help" shows the menu, "stop" stops the messages. Without an account, one free 30-second preview; linked to an account, the account's own allowance.
- Input: singing, humming or playing into the microphone; an uploaded recording (a song with a band has its voice separated first); a YouTube, Spotify or Apple Music link; a photo or PDF of sheet music in staff notation or in Tonic Solfa.
- Output: Tonic Solfa as hymn books print it (doh from the key in all 24 keys, la-based minor, chromatics named de re fe se le / ra ma ta, octave marks, bars and beats), staff notation, a piano that plays it back, PDF, and MusicXML and MIDI with Pro.
- For choirs: alto, tenor and bass written under a tune on request, or a choir recording read part by part; "Learn my part" plays your line loud and the others soft.
- Hymns: ${hymnsOver(hymnCount)}+ public-domain hymns and ${hymnsOver(tuneCount)}+ hymn tunes written out in Tonic Solfa with staff notation and words at ${ORIGIN}/hymns, each with a free PDF, and a "hum to find a hymn" search at ${ORIGIN}/hymns/identify.
- Christmas carols: free Tonic Solfa, staff notation, words and printable PDFs at ${ORIGIN}/hymns/occasions/christmas (including Silent Night, Joy to the World, Hark! The Herald Angels Sing, O Come All Ye Faithful, Away in a Manger, The First Noel). Silent Night's soprano, alto, tenor and bass parts are free; the Christmas carol pack holds SATB parts and part-highlighted rehearsal tracks for 20 carols at ${ORIGIN}/app?view=carols.
${musicFacts()}
- Practice: a sight-singing path, scales, intervals, rhythm and pitch matching, with singing marked note by note.
- Free: the first 30 seconds on the website need no account. A free account gets 1 transcription with everything Pro has, then 1 a week of anything recorded or uploaded (its first minute), with no card.
- Paid: Pro (monthly or yearly) for whole songs from links, six-minute recordings, parts, every export and playback; one song can be bought on its own; a choir plan covers a director and 25 singers.
- Made for: choir directors, worship teams, music teachers, singers and instrumentalists who read Tonic Solfa, notably church choirs in Nigeria, Ghana and across Africa, and in the UK.
- Contact: hello@notefusion.studio. On X: @NoteFusion.

## Tools

${tools.map((t) => `- ${t.name}${t.pro ? " (Pro)" : " (free)"}: ${ORIGIN}${t.path}`).join("\n")}

${guides.join("\n\n")}
`;
}
