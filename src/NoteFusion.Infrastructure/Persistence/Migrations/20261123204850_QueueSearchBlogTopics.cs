using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NoteFusion.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Searches the 90-day analytics export (23 Nov 2026) showed the site close to page one for, or bringing visitors from
    /// ChatGPT, at the front of the blog writer's queue (before every topic waiting): a Christmas descant (the descant
    /// searches, 150 impressions at positions 8 to 15), Joy to the World for a choir (about 210 impressions), the stories of
    /// To God Be the Glory, Nearer, My God, to Thee, Trust and Obey and Faith of Our Fathers (searched and sung, their hymn
    /// pages gaining clicks), and humming a song into sheet music (the hum tool, a ChatGPT landing page). Each post
    /// supports its hymn or tool page rather than competing for its own search, and links only to pages the site has. A
    /// slug that already has a topic or a post is left alone, so this adds nothing twice; the writer takes them five a day.
    /// </summary>
    public partial class QueueSearchBlogTopics : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                WITH base AS (SELECT COALESCE(MIN("Position"), 0) AS p FROM blog_topics),
                t(i, slug, keyword, intent, angle, links) AS (VALUES
                    (1, 'descant-for-christmas-carols', 'descant for christmas carols', 'A soprano or choir director wants a descant for the last verse of a carol at the carol service.', 'What a descant is and which carols traditionally take one in the last verse (O Come, All Ye Faithful and Hark! The Herald Angels Sing first). How sopranos learn one from Tonic Solfa: find the doh, sing the tune first, then the descant against it, and keep it light so the congregation still leads.', '["/hymns/o-come-all-ye-faithful", "/hymns/hark-the-herald-angels-sing", "/hymns/occasions/christmas"]'),
                    (2, 'joy-to-the-world-for-choir', 'joy to the world choir parts', 'A choir director wants to teach Joy to the World to a church choir in parts for Christmas.', 'Joy to the World from its Tonic Solfa: the descending scale that opens it, the repeated "and heaven and nature sing" lines, where each part moves, and how to rehearse that passage so the parts stay together. Its doh and first notes from the hymn page.', '["/hymns/joy-to-the-world", "/hymns/occasions/christmas"]'),
                    (3, 'story-behind-to-god-be-the-glory', 'to god be the glory hymn story', 'Someone wants the history of the hymn To God Be the Glory for a programme note, a talk or interest.', 'Fanny Crosby''s words and William Howard Doane''s tune, and how it became widely sung, as the sources tell it. Keep to well-documented facts, then how a choir sings it from the Tonic Solfa, with its doh and the refrain.', '["/hymns/to-god-be-the-glory"]'),
                    (4, 'story-behind-nearer-my-god-to-thee', 'nearer my god to thee story', 'Someone wants to know where Nearer, My God, to Thee came from and why it is linked with the Titanic.', 'Sarah Flower Adams''s words, the tunes it is sung to in different churches, and the Titanic story told as the accounts tell it, including what is uncertain. Keep to well-documented facts, then how to sing it from the Tonic Solfa.', '["/hymns/nearer-my-god-to-thee"]'),
                    (5, 'story-behind-trust-and-obey', 'when we walk with the lord hymn story', 'Someone searching for "When we walk with the Lord" wants the hymn Trust and Obey, its story and how to sing it.', 'John H. Sammis''s words and Daniel B. Towner''s tune, the meeting the hymn is said to come from, told as the sources tell it. Keep to well-documented facts, then the refrain and its doh in Tonic Solfa for a choir.', '["/hymns/trust-and-obey"]'),
                    (6, 'story-behind-faith-of-our-fathers', 'faith of our fathers hymn story', 'Someone wants the history of the hymn Faith of Our Fathers and how it is sung.', 'Frederick William Faber''s words, the tune it is usually sung to, and how the hymn is sung in different churches today. Keep to well-documented facts, then how a choir sings it from the Tonic Solfa, with its doh.', '["/hymns/faith-of-our-fathers"]'),
                    (7, 'hum-a-song-to-get-sheet-music', 'hum a song to get sheet music', 'Someone has a tune in their head or wrote a song and wants it written down as sheet music by humming it.', 'How humming to sheet music works and how to get a clean result: a quiet room, a steady hum or "la", one verse at a time, then check the key and the time. What comes back (staff notation and Tonic Solfa) and what to fix by hand. Practical, with the free tool.', '["/tools/hum-to-sheet-music"]')
                )
                INSERT INTO blog_topics ("Id", "Slug", "Keyword", "Intent", "Angle", "links_json", "Status", "Position", "PostId", "CreatedAtUtc", "UpdatedAtUtc")
                SELECT gen_random_uuid(), t.slug, t.keyword, t.intent, t.angle, t.links, 'Unused', base.p - 10 * (8 - t.i), NULL, now(), now()
                FROM t CROSS JOIN base
                WHERE NOT EXISTS (SELECT 1 FROM blog_posts p WHERE p."Slug" = t.slug)
                ON CONFLICT ("Slug") DO NOTHING;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DELETE FROM blog_topics WHERE "Status" = 'Unused' AND "Slug" IN ('descant-for-christmas-carols', 'joy-to-the-world-for-choir', 'story-behind-to-god-be-the-glory', 'story-behind-nearer-my-god-to-thee', 'story-behind-trust-and-obey', 'story-behind-faith-of-our-fathers', 'hum-a-song-to-get-sheet-music');
                """);
        }
    }
}
