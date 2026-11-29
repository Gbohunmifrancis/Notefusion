// /whatsapp: NoteFusion on WhatsApp (launched 29 Nov 2026; the API's Application/WhatsApp answers the chat). The page
// says what a person can send and what comes back, answer first, with one big key into the chat (site.mjs
// WHATSAPP_CHAT_URL) and its QR code for a computer (web-site/assets/whatsapp-qr.svg). The owner's rule: link and QR
// only, so the number is never printed as text here or anywhere else on the site. What the page claims is only what the
// chat does: a voice note, a photo or PDF of the page, a song link, a hymn's name, a carol's part, and the words help,
// link, remind me and stop; a free 30-second preview without an account, an account's own allowance once linked.
import { ORIGIN, WHATSAPP_CHAT_URL, WHATSAPP_PATH } from "./site.mjs";
import { escapeHtml } from "./util.mjs";
import { page, breadcrumbs, breadcrumbLd, ctaBox, icon } from "./layout.mjs";
import { faqSection, faqLd, STYLES, TOOLS_PATH } from "./render-tools.mjs";

/** The page's own date for the sitemap: change it when the words change. */
export const WHATSAPP_UPDATED = "2026-11-29";
/** The hymn the "type a hymn's name" example names, with its real doh (content/hymns). */
export const WHATSAPP_EXAMPLE_HYMN = "abide-with-me";

/** The key into the chat; `source` tells the clicks apart. Opens WhatsApp itself on a phone, WhatsApp Web on a computer. */
export function whatsAppLink(source, text, cls = "") {
  return `<a${cls ? ` class="${cls}"` : ""} href="${WHATSAPP_CHAT_URL}" target="_blank" rel="noopener" data-track="WhatsApp: open chat (${source})">${text}</a>`;
}

/** The QR code of the chat's address, on white in both themes so every phone camera reads it. */
export function whatsAppQr(size = 164) {
  return `<img class="wa-qr-code" src="/assets/whatsapp-qr.svg" width="${size}" height="${size}" loading="lazy" decoding="async" alt="QR code that opens the NoteFusion chat on WhatsApp">`;
}

/**
 * The home page's strip under the hero: the chat in one line, a key into it and the way to /whatsapp, with the QR code
 * from a tablet up (loading="lazy" and hidden on a phone, so a phone never fetches it). web-site/index.html, written by
 * hand, carries exactly this markup (tests/build.test.mjs compares them); styled in home.css.
 */
export function whatsAppStrip() {
  return `<section class="wa-strip" aria-labelledby="wa-strip-title">
  <div class="wrap wa-strip-inner">
    <div class="wa-strip-copy">
      <p class="wa-strip-kicker">New</p>
      <h2 id="wa-strip-title">NoteFusion is on WhatsApp</h2>
      <p>Send the chat a voice note, a song link or a photo of the page, and get the Tonic Solfa back with a PDF.</p>
      <div class="wa-strip-actions">
        ${whatsAppLink("home", `${icon("message")}Open WhatsApp`, "btn btn-secondary")}
        <a class="text-link" href="${WHATSAPP_PATH}" data-track="WhatsApp: how it works (home)">How it works ${icon("arrow-right", "ic-16")}</a>
      </div>
    </div>
    <figure class="wa-strip-qr">
      ${whatsAppQr(112)}
      <figcaption>Scan with your phone</figcaption>
    </figure>
  </div>
</section>`;
}

const FAQ = [
  { q: "Is NoteFusion on WhatsApp free?", a: "Yes, to start. Without an account you get one free 30-second preview. Link the chat to a free NoteFusion account and your first transcription is a full free trial, then you get one free every week. Pro gives you more." },
  { q: "Do I need to install anything?", a: "No. If you have WhatsApp, you can use it. Tap Open WhatsApp on this page, or scan the code with your phone's camera, and send “hi”." },
  { q: "What can I send?", a: "A voice note of a tune you hum, sing or play; a photo or PDF of sheet music; a YouTube, Spotify or Apple Music link; a hymn's name; or a voice part and a carol, such as “alto Silent Night”." },
  { q: "My page is already printed in Tonic Solfa. Can it read that?", a: "Yes. Send the photo or PDF with the caption “solfa”, and NoteFusion reads it as a page of Tonic Solfa rather than staff notation." },
  { q: "Can I get my choir part for a carol?", a: "Yes. Type the part and the carol, for example “alto Silent Night”, and NoteFusion sends that part back as a practice track in a voice note. Silent Night is free; the other carols come with Pro or the Christmas carol pack." },
  { q: "How do I link the chat to my account?", a: "Send “link”. NoteFusion replies with a link; open it and sign in to NoteFusion, or create a free account. From then on the chat uses your own account's allowance." },
  { q: "How do I stop the messages?", a: "Send “stop” and NoteFusion stops messaging you. Send “help” any time to see the menu again." },
];

const STEPS = [
  ["Open the chat", "Tap Open WhatsApp, or scan the code with your phone's camera. The chat opens with “hi” typed for you."],
  ["Send your music", "A voice note of the tune, a photo or PDF of the page, a song link, or a hymn's name."],
  ["Get the solfa back", "NoteFusion answers in the chat with the Tonic Solfa, a PDF of the sheet and a link to the full result."],
];

/** One message in an example exchange: `from` "you" or "nf". */
const bubble = (from, html) => `<div class="wa-msg wa-msg-${from}"><span class="wa-who">${from === "you" ? "You" : "NoteFusion"}</span>${html}</div>`;
const chip = (ic, text) => `<span class="wa-chip">${icon(ic, "ic-16")}${escapeHtml(text)}</span>`;
const attached = (...items) => `<span class="wa-attached">${items.join("")}</span>`;

/** What a person can send, each with a tiny example exchange. `hymn` is the example hymn, prepared (its `view`). */
function sends(hymn) {
  const items = [
    {
      ic: "mic", title: "A voice note of the tune",
      text: "Hum it, sing it or play it into a voice note. NoteFusion writes it out in movable-doh Tonic Solfa and sends it back as text, with a PDF of the sheet and a link to the full result on notefusion.studio: the doh, the time signature and the tempo.",
      chat: [
        bubble("you", chip("mic", "Voice note · 0:21")),
        bubble("nf", `<p>Here is your tune in Tonic Solfa. Doh is G, 3/4.</p><code class="wa-solfa">:s, | d :– :m .d | m :– :r |</code>${attached(chip("download", "Sheet PDF"), chip("link", "Full result"))}`),
      ],
    },
    {
      ic: "camera", title: "A photo or PDF of sheet music",
      text: "Photograph the page, or send the PDF, and get its solfa back. If the page is already printed in Tonic Solfa, add the caption “solfa”.",
      chat: [
        bubble("you", chip("camera", "Photo of a hymn book page")),
        bubble("nf", `<p>Here is the page in Tonic Solfa.</p>${attached(chip("download", "Sheet PDF"), chip("link", "Full result"))}`),
      ],
    },
    {
      ic: "link", title: "A YouTube, Spotify or Apple Music link",
      text: "Paste the song's link and NoteFusion writes its melody in solfa.",
      chat: [
        bubble("you", chip("link", "A song's YouTube link")),
        bubble("nf", `<p>Here is the song's melody in Tonic Solfa.</p>${attached(chip("download", "Sheet PDF"), chip("link", "Full result"))}`),
      ],
    },
    {
      ic: "music", title: "A hymn's name",
      text: "Type the name of a hymn and get its solfa page and its PDF.",
      chat: [
        bubble("you", `<p>${escapeHtml((hymn.view.title || hymn.title))}</p>`),
        bubble("nf", `<p>${escapeHtml((hymn.view.title || hymn.title))} in Tonic Solfa. ${escapeHtml(hymn.view.header)}.</p>${attached(chip("link", "Its page on notefusion.studio"), chip("download", "The PDF"))}`),
      ],
      more: `<p class="wa-more">See the page it sends: <a href="/hymns/${hymn.slug}">${escapeHtml((hymn.view.title || hymn.title))} in Tonic Solfa</a>.</p>`,
    },
    {
      ic: "sing", title: "Your part of a carol",
      text: "Type a voice part and a carol, such as “alto Silent Night”, and get that part as a practice track, sent as a voice note. Silent Night is free; the other carols come with Pro or the Christmas carol pack.",
      chat: [
        bubble("you", "<p>alto Silent Night</p>"),
        bubble("nf", `${chip("sing", "Voice note · Silent Night, alto")}<p>Your alto part to practise with.</p>`),
      ],
    },
  ];
  return `<ul class="wa-sends">
${items.map((it) => `  <li class="wa-send">
    <h3>${icon(it.ic)}${escapeHtml(it.title)}</h3>
    <p>${escapeHtml(it.text)}</p>
    <div class="wa-chat" role="group" aria-label="An example chat">
      ${it.chat.join("\n      ")}
    </div>${it.more ? `\n    ${it.more}` : ""}
  </li>`).join("\n")}
</ul>`;
}

const WORDS = [
  ["help", "The menu: everything the chat can do."],
  ["link", "Connects the chat to your NoteFusion account."],
  ["remind me", "A daily practice reminder on WhatsApp, once the chat is linked."],
  ["stop", "NoteFusion stops messaging you."],
];

/** The /whatsapp page. `hymnsBySlug` must hold the example hymn. */
export function renderWhatsAppPage({ hymnsBySlug }) {
  const hymn = hymnsBySlug.get(WHATSAPP_EXAMPLE_HYMN);
  if (!hymn) throw new Error(`the WhatsApp page needs the published hymn ${WHATSAPP_EXAMPLE_HYMN}`);
  const path = WHATSAPP_PATH;
  const crumbs = [["/", "Home"], [path, "NoteFusion on WhatsApp"]];
  const title = "Get Tonic Solfa on WhatsApp: Send a Voice Note | NoteFusion";
  const description = "Send NoteFusion a voice note, a song link, a photo of sheet music or a hymn's name on WhatsApp, and get the Tonic Solfa back in the chat with a PDF.";
  const answer = "Open the NoteFusion chat on WhatsApp and send a voice note of the tune: hum it, sing it or play it. NoteFusion writes it out in movable-doh Tonic Solfa and sends it back as text, with a PDF of the sheet and a link to the full result. You can also send a song link, a photo or PDF of sheet music, or a hymn's name. There is nothing to install, and your first 30-second preview needs no account.";
  const body = `${breadcrumbs(crumbs)}
<article class="post wa-page">
  <header class="post-header">
    <p class="kicker">New: on WhatsApp</p>
    <h1>Get Tonic Solfa on WhatsApp</h1>
    <p class="post-lede">Send a voice note, a song link or a photo of the page. NoteFusion answers in the chat with the solfa, a PDF and a link to the full sheet.</p>
  </header>
  <div class="home tool-try wa-open">
    <div class="wa-open-main">
      ${whatsAppLink("page", `${icon("message")}Open WhatsApp`, "btn btn-primary btn-lg wa-go")}
      <p class="wa-open-note">The chat opens with “hi” typed for you. Send it and NoteFusion shows you what it can do.</p>
    </div>
    <figure class="wa-qr">
      ${whatsAppQr()}
      <figcaption>On a computer? Scan this with your phone's camera.</figcaption>
    </figure>
  </div>
  <div class="post-body">
<section class="answer" aria-labelledby="answer-title">
  <h2 id="answer-title">The short answer</h2>
  <p>${escapeHtml(answer)}</p>
</section>

<h2 id="send">What you can send</h2>
${sends(hymn)}

<h2 id="words">Words it knows</h2>
<dl class="wa-words">
${WORDS.map(([w, d]) => `  <div><dt><code>${escapeHtml(w)}</code></dt><dd>${escapeHtml(d)}</dd></div>`).join("\n")}
</dl>

<h2 id="free">Free to try, with or without an account</h2>
<ul>
  <li><strong>No account?</strong> You get one free 30-second preview.</li>
  <li><strong>Linked to your account,</strong> the chat uses your own allowance: your first transcription is a full free trial, then you get one free every week. Send <code>link</code> to connect it.</li>
  <li><strong>Want more?</strong> <a href="/#pricing">Pro</a> gives you more transcriptions, and whole songs from links.</li>
</ul>

<h2 id="start">How to start</h2>
<ol>
${STEPS.map(([s, d]) => `  <li><strong>${escapeHtml(s)}.</strong> ${escapeHtml(d)}</li>`).join("\n")}
</ol>
<p>${whatsAppLink("page steps", "Open the NoteFusion chat on WhatsApp")}</p>
  </div>
${faqSection(FAQ)}
  <div class="post-body">
<h2>Other ways to get the solfa</h2>
<ul class="tool-links">
  <li><a href="/app">The web app</a> <span>Record, upload, paste a link or a photo of the page, in any browser.</span></li>
  <li><a href="${TOOLS_PATH}/tonic-solfa-converter">Tonic Solfa converter</a> <span>Try 30 seconds right on the page, with no account.</span></li>
  <li><a href="/hymns">Hymns in Tonic Solfa</a> <span>Public-domain hymns written out with their words and a PDF.</span></li>
</ul>
<p class="tool-source">What we receive and keep when you message NoteFusion on WhatsApp is in our <a href="/privacy">privacy policy</a>. WhatsApp is a trademark of WhatsApp LLC.</p>
  </div>
${ctaBox("whatsapp")}
</article>`;
  const howTo = {
    "@context": "https://schema.org",
    "@type": "HowTo",
    name: "How to get Tonic Solfa on WhatsApp",
    description: answer,
    step: STEPS.map(([name, text], i) => ({ "@type": "HowToStep", position: i + 1, name, text })),
  };
  return page({
    path, title, description, body, bodyClass: "tool-page", ads: false, head: STYLES,
    jsonLd: [breadcrumbLd(crumbs), howTo, faqLd(FAQ)],
  });
}

export function whatsAppSitemapEntry() {
  return { loc: ORIGIN + WHATSAPP_PATH, lastmod: WHATSAPP_UPDATED, changefreq: "monthly", priority: "0.9" };
}
