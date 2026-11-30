using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NoteFusion.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// The 29 Nov 2026 analytics export's ten suggested posts, less those the blog already has. Seven of the ten searches
    /// already have a live post or a hymn or tool page of their own (tonic solfa for Christmas songs is the Christmas hub's,
    /// tonic solfa explained what-is-movable-doh's and how-to-read-tonic-solfa's, the descant two posts', la-based minor,
    /// finding doh, To God Be the Glory's story and reading a hymn book each a post's), so a second post would compete with
    /// it. The rest go to the front of the writer's queue, before every topic waiting, the Christmas ones first: Hark! The
    /// Herald Angels Sing for a choir (new), Joy to the World for a choir and the story of Nearer, My God, to Thee (queued
    /// on 23 Nov; moved up if still waiting), and the hymn book online (new: where to find hymns in solfa without a printed
    /// book, not how to read one). Each supports its hymn page or the hymn library rather than competing for its search, and
    /// links only to pages the site has. A slug that already has a post is left alone, so this adds nothing twice.
    /// </summary>
    public partial class QueueAnalyticsBlogTopics : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                WITH base AS (SELECT COALESCE(MIN("Position"), 0) AS p FROM blog_topics),
                t(i, slug, keyword, intent, angle, links) AS (VALUES
                    (1, 'hark-the-herald-angels-sing-for-choir', 'hark the herald angels sing choir parts', 'A choir director or singer wants to rehearse Hark! The Herald Angels Sing from its Tonic Solfa for the carol service.', 'Hark! The Herald Angels Sing from its Tonic Solfa: its doh and time from the hymn page, the bright opening, the long "Glory to the newborn King" line and where the breaths go, how the parts move in the refrain, and a three-rehearsal plan before the carol service. Send readers to the hymn page for the whole solfa and the free PDF rather than printing the hymn.', '["/hymns/hark-the-herald-angels-sing", "/hymns/occasions/christmas"]'),
                    (3, 'tonic-solfa-hymn-book-online', 'tonic solfa hymn book online', 'Someone without a printed tonic solfa hymn book wants hymns in solfa on their phone for choir or for practice at home.', 'Where to find hymns in Tonic Solfa without a printed book: the NoteFusion hymn library (search by title or first line; each hymn with its doh, time, words and a free PDF to print), hearing a hymn played to check the tune, humming a tune to find which hymn it is, and what to do when a hymn is not in the library (photograph the page or record it). Practical, not a reading lesson: link the reading guide for that.', '["/hymns", "/hymns/identify", "/blog/how-to-read-hymn-book-solfa", "/tools/sheet-music-to-tonic-solfa"]')
                )
                INSERT INTO blog_topics ("Id", "Slug", "Keyword", "Intent", "Angle", "links_json", "Status", "Position", "PostId", "CreatedAtUtc", "UpdatedAtUtc")
                SELECT gen_random_uuid(), t.slug, t.keyword, t.intent, t.angle, t.links, 'Unused', base.p - 10 * (5 - t.i), NULL, now(), now()
                FROM t CROSS JOIN base
                WHERE NOT EXISTS (SELECT 1 FROM blog_posts p WHERE p."Slug" = t.slug)
                ON CONFLICT ("Slug") DO NOTHING;
                """);

            // The two queued on 23 Nov take places 2 and 4 among them (base read before the insert above moved the front).
            migrationBuilder.Sql("""
                WITH base AS (SELECT MIN("Position") AS p FROM blog_topics WHERE "Slug" = 'hark-the-herald-angels-sing-for-choir'),
                t(i, slug) AS (VALUES (2, 'joy-to-the-world-for-choir'), (4, 'story-behind-nearer-my-god-to-thee'))
                UPDATE blog_topics SET "Position" = base.p + 10 * (t.i - 1), "UpdatedAtUtc" = now()
                FROM t CROSS JOIN base
                WHERE base.p IS NOT NULL AND blog_topics."Slug" = t.slug AND blog_topics."Status" = 'Unused';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The two moved topics keep their new places: their old ones are not known any more.
            migrationBuilder.Sql("""
                DELETE FROM blog_topics WHERE "Status" = 'Unused' AND "Slug" IN ('hark-the-herald-angels-sing-for-choir', 'tonic-solfa-hymn-book-online');
                """);
        }
    }
}
