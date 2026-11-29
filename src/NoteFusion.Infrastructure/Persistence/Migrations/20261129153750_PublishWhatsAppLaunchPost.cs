using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NoteFusion.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// The launch post for NoteFusion on WhatsApp (answering there since 29 Nov 2026), written by hand and published as the
    /// founder's own (Source Manual, author francis), as PublishChristmasServicePosts published its two: what to send, what
    /// comes back, free against a linked account, carol parts, and a short FAQ. It links only to pages the site has and to
    /// /whatsapp, the page with the chat's link and QR code; it never prints the number (BlogChecks pass it in
    /// <c>WhatsAppLaunchPostTests</c>). Added once (a slug or title already taken is left alone); a site rebuild is staged and
    /// the cover is drawn at the API's start (BlogGenerationRunner.AddMissingCoversAsync). Two follow-up topics go to the
    /// front of the blog writer's queue, as QueueSeasonBlogTopics put its own there. Down takes the post out (this row, by
    /// id) and the two topics while they wait unused.
    /// </summary>
    public partial class PublishWhatsAppLaunchPost : Migration
    {
        internal static readonly PublishChristmasServicePosts.Post Post = new(
            Id: "7d2e5a1f-3c8b-4f46-8b62-1e4d9f8c0b01",
            Slug: "tonic-solfa-on-whatsapp",
            Title: "Tonic Solfa on WhatsApp: Send a Voice Note, Get the Solfa",
            SeoTitle: "Get Tonic Solfa on WhatsApp: Voice Note to Solfa",
            Description: "Get Tonic Solfa on WhatsApp: send NoteFusion a voice note, a photo of sheet music, a song link or a hymn's name, and the solfa comes back in the chat.",
            Keyword: "tonic solfa on whatsapp",
            Tags: "[\"whatsapp\",\"tonic-solfa\",\"choir\",\"carols\"]",
            Faq: "[{\"question\":\"How do I start a chat with NoteFusion on WhatsApp?\",\"answer\":\"Open [notefusion.studio/whatsapp](/whatsapp) on your phone and tap the button, or scan its QR code from a computer, then send the hi that WhatsApp has typed for you.\"},"
                 + "{\"question\":\"Is NoteFusion on WhatsApp free?\",\"answer\":\"Yes, to begin with. Without an account the chat gives you one free 30-second preview, and once you link your account it uses that account's own free or Pro allowance.\"},"
                 + "{\"question\":\"Can I get the alto, tenor or bass part of a carol on WhatsApp?\",\"answer\":\"Yes. Type the voice and the carol, such as alto Silent Night, and that part comes back as a voice note. Silent Night is free, and the other carols come with Pro, a choir plan or the carol pack.\"},"
                 + "{\"question\":\"Are the sheets I make on WhatsApp kept anywhere?\",\"answer\":\"Once the chat is linked to your NoteFusion account, every sheet you make there is filed in your library, so you can open it again later in the app or on the web.\"}]",
            Body: """"
You can now get Tonic Solfa on WhatsApp. Open the NoteFusion chat from [our WhatsApp page](/whatsapp), send a voice note of a tune you hum, sing or play, and the solfa comes back in the same chat: the syllables as text you can read straight away, a PDF of the sheet, and a link to the full result. You can also send a photo of sheet music, a song link or the name of a hymn. NoteFusion has answered on WhatsApp since 29 November 2026.

## How do you get Tonic Solfa on WhatsApp?

It takes four steps, and the first one only happens once.

1. **Open the chat.** Go to [notefusion.studio/whatsapp](/whatsapp) on your phone and tap the button, or scan the QR code there from a computer. WhatsApp opens with a "hi" already typed for you. Send it, and NoteFusion answers with what you can send.
2. **Send a voice note.** Hold the microphone and hum, sing or play the tune. Ten to thirty seconds of one clear line is plenty. A quiet room and the phone close to you give the best sheet.
3. **Wait a moment.** NoteFusion writes the tune down, works out the doh and the time, and replies in the chat.
4. **Read, save or share.** The reply has the solfa as text, a PDF you can print or forward to your choir group, and a link that opens the result in NoteFusion with the staff notation beside the solfa.

## What can you send?

The chat understands more than voice notes. Each of these gets its own kind of answer:

| What you send | What comes back |
|---|---|
| A voice note (hummed, sung or played) | The tune in Tonic Solfa as text, a PDF and a link to the result |
| A photo or PDF of printed sheet music | The tune read off the page, in solfa |
| A YouTube, Spotify or Apple Music link | The song's melody in solfa |
| A hymn's name, such as Amazing Grace | Its solfa page on the website and its PDF |
| A carol part, such as alto Silent Night | That part as a voice note to sing along with |
| remind me | Practice reminders in the chat |
| link | A link that connects the chat to your NoteFusion account |

**Voice notes** are the quickest way to get a tune you know into solfa. The doh is found from what you sang, so you can sing in whatever key suits your voice and the solfa still reads the same way.

**Sheet music** works from a straight, well-lit photo of the page, or from the PDF itself: handy when the choir has a staff copy and half the singers read only solfa. Reading a printed page needs your account linked, as explained below.

**Song links** are fetched, the singer's line is taken out of the band, and the melody is written in solfa. It works best on songs with one clear lead voice.

**Hymns by name** are the fastest of all. Type a title such as [Amazing Grace](/hymns/amazing-grace) and the chat sends its page on our website, with the solfa laid out bar by bar, and a PDF to print for Sunday.

## Carol parts for your choir

Christmas is the busiest season for most choirs, so the chat sends carol parts as practice tracks. Type the voice and the carol, for example "alto Silent Night". You get a voice note of that part played on the piano, loud, with the other parts quieter under it and a bar of clicks to count you in, so you can learn your line on the bus and arrive at rehearsal ready.

Silent Night is free for everyone, in every part. The other carols come with Pro, a choir plan or the Christmas carol pack. Every carol is on the [Christmas carols page](/hymns/occasions/christmas) in solfa, and [Silent Night's page](/hymns/silent-night) has all four of its parts written out, each read from the same doh.

## Is NoteFusion on WhatsApp free?

Without an account, the chat gives you one free 30-second preview, so you can hear what it makes of your own tune. To keep going, send "link". The chat replies with a link: open it on your phone while signed in to NoteFusion, or create an account there, and the chat is connected to your account.

From then on, everything you send uses your account's own allowance, exactly as the app does: the free transcriptions a free account has, or everything Pro includes if you are a member. Every sheet you make on WhatsApp is filed in your library too, so you can open it later in the [NoteFusion web app](/app), rename it, transpose it or share it.

A linked chat can also remind you to practise. Send "remind me" and NoteFusion writes to you on WhatsApp in the evening on days you have not practised yet. Send "reminders off" to stop them.

## Tips for a clean result

- **One line at a time.** One voice or one instrument. Two people singing different lines confuse any listener.
- **Close and quiet.** Hold the phone near you and turn off the fan or the television.
- **Clear starts.** If you do not know the words, sing on "loo" or "da" so each note starts cleanly.
- **Check the doh.** If it is not the one your hymn book prints, open the link and change the key: the solfa is relabelled to match.

## Other ways to get solfa

WhatsApp is the easiest way in when the tune, the photo or the link is already on your phone. For a longer piece, the [free tools](/tools) and the [Tonic Solfa converter](/tools/tonic-solfa-converter) do the same work in your browser, and the [NoteFusion app](/app) adds editing, four-part harmony and daily practice. Send a voice note today, and forward the PDF to your choir before the next rehearsal.
"""");

        /// <summary>The follow-up searches, at the front of the writer's queue.</summary>
        internal static readonly string[] TopicSlugs = ["alto-part-of-a-carol-on-whatsapp", "hymn-photo-to-tonic-solfa-on-whatsapp"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            var p = Post;
            migrationBuilder.Sql($"""
                INSERT INTO blog_posts ("Id", "Slug", "Title", "Dek", "Description", "Body", tags_json, "Keyword", faq_json,
                    "SeoTitle", "Author", "Status", "Source", "PublishedAtUtc", "CreatedAtUtc", "UpdatedAtUtc", "TopicId",
                    generation_usage_json, review_notes_json, "Version")
                SELECT '{p.Id}', '{p.Slug}', '{Q(p.Title)}', NULL, '{Q(p.Description)}', '{Q(p.Body)}',
                    '{Q(p.Tags)}', '{Q(p.Keyword)}', '{Q(p.Faq)}', '{Q(p.SeoTitle)}', 'francis',
                    'Published', 'Manual', now(), now(), now(),
                    (SELECT "Id" FROM blog_topics WHERE "Slug" = '{p.Slug}'), '[]', '[]', 0
                WHERE NOT EXISTS (SELECT 1 FROM blog_posts WHERE "Slug" = '{p.Slug}' OR "Title" = '{Q(p.Title)}');
                """);
            migrationBuilder.Sql($"""
                UPDATE blog_topics SET "Status" = 'Used', "PostId" = '{p.Id}', "UpdatedAtUtc" = now()
                WHERE "Slug" = '{p.Slug}' AND EXISTS (SELECT 1 FROM blog_posts WHERE "Id" = '{p.Id}');
                """);
            migrationBuilder.Sql($"""
                INSERT INTO blog_site_rebuilds ("Id", "Reason", "RequestedAtUtc", "Attempts")
                SELECT gen_random_uuid(), 'WhatsApp launch post published', now(), 0
                WHERE EXISTS (SELECT 1 FROM blog_posts WHERE "Id" = '{p.Id}');
                """);

            migrationBuilder.Sql("""
                WITH base AS (SELECT COALESCE(MIN("Position"), 0) AS p FROM blog_topics),
                t(i, slug, keyword, intent, angle, links) AS (VALUES
                    (1, 'alto-part-of-a-carol-on-whatsapp', 'how to get the alto part of a carol on whatsapp', 'A choir singer wants to learn their own part of a Christmas carol (alto, tenor or bass) on their phone, without an app or a score.', 'Step by step: open the NoteFusion chat from the WhatsApp page, type the voice and the carol (alto Silent Night), and practise with the voice note that comes back: that part loud, the others soft, a bar of clicks first. Silent Night is free in every part; the other carols come with Pro, a choir plan or the carol pack. How to practise a part a phrase at a time, and Silent Night''s four parts in solfa on its page. Never print a phone number: link to /whatsapp.', '["/whatsapp", "/hymns/silent-night", "/hymns/occasions/christmas"]'),
                    (2, 'hymn-photo-to-tonic-solfa-on-whatsapp', 'send a hymn photo on whatsapp and get tonic solfa', 'A chorister or choir director has a hymn printed in staff notation and wants it in Tonic Solfa from a photo sent on WhatsApp.', 'How to photograph a hymn page so it reads well (flat, straight, well lit, one page), sending it or its PDF to the NoteFusion chat, linking the chat to an account first (reading a page needs one), and what comes back: the tune in solfa, a PDF and the hymn book version when the hymn is recognised. What to check afterwards: the doh and the time. Never print a phone number: link to /whatsapp.', '["/whatsapp", "/tools/sheet-music-to-tonic-solfa", "/hymns"]')
                )
                INSERT INTO blog_topics ("Id", "Slug", "Keyword", "Intent", "Angle", "links_json", "Status", "Position", "PostId", "CreatedAtUtc", "UpdatedAtUtc")
                SELECT gen_random_uuid(), t.slug, t.keyword, t.intent, t.angle, t.links, 'Unused', base.p - 10 * (3 - t.i), NULL, now(), now()
                FROM t CROSS JOIN base
                WHERE NOT EXISTS (SELECT 1 FROM blog_posts p WHERE p."Slug" = t.slug)
                ON CONFLICT ("Slug") DO NOTHING;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql($"""
                DELETE FROM blog_topics WHERE "Status" = 'Unused' AND "Slug" IN ('{TopicSlugs[0]}', '{TopicSlugs[1]}');
                UPDATE blog_topics SET "Status" = 'Unused', "PostId" = NULL, "UpdatedAtUtc" = now()
                WHERE "Slug" = '{Post.Slug}' AND "PostId" = '{Post.Id}';
                DELETE FROM blog_posts WHERE "Id" = '{Post.Id}';
                """);
        }

        private static string Q(string text) => PublishChristmasServicePosts.Quote(text);
    }
}
