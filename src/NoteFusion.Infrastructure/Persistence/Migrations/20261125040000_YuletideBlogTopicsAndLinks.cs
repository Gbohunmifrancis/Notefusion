using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NoteFusion.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// The Yuletide search push (25 Nov 2026). The two seasonal searches the blog has no post for yet already have a topic
    /// waiting in the writer's queue (QueueSeasonBlogTopics): the carols of a Festival of Nine Lessons and Carols, and
    /// teaching a carol in four parts. Those two move to the front of the queue. The other seasonal searches already have a
    /// post each, so instead of a second post competing with it, those posts gain a closing paragraph of links to the hymn
    /// and tool pages they lacked, and "How to Sing a Descant" gains a section naming the carols that take a soprano descant
    /// (linking the carols and the Christmas descant post). Every link is a page the site has. Each change happens once (a
    /// post that already carries it is left alone), and a site rebuild is staged when a post changed. Down takes the added
    /// text out again (a post's trailing blank lines, trimmed by Up, stay trimmed).
    /// </summary>
    public partial class YuletideBlogTopicsAndLinks : Migration
    {
        private const string DescantHeading = "## Best Christmas Carols with Soprano Descants";

        private const string DescantSection = DescantHeading + """


            Three carols take a soprano descant on their last verse more often than any others. Each has its tune in Tonic Solfa on NoteFusion, so learn the tune first and then sing the descant over it:

            - [O Come, All Ye Faithful](/hymns/o-come-all-ye-faithful): the descant rides over the last verse and lifts the final "O come, let us adore him".
            - [Hark! The Herald Angels Sing](/hymns/hark-the-herald-angels-sing): a descant on the last verse crowns the closing "Glory to the newborn King".
            - [Silent Night](/hymns/silent-night): a gentle descant from a few sopranos suits its last verse, kept soft so the carol stays a lullaby. Its four parts are free on its page.

            For a plan to learn one in the weeks before the carol service, see [Descant for Christmas Carols: A Soprano's 3-Step Guide](/blog/descant-for-christmas-carols), and every carol is in [Christmas carols in Tonic Solfa](/hymns/occasions/christmas).


            """;

        /// <summary>A closing paragraph for each seasonal post that already answers one of the push's searches.</summary>
        private static readonly (string Slug, string Marker, string Paragraph)[] ClosingLinks =
        [
            ("crossover-night-service-songs", "(/hymns/to-god-be-the-glory)",
                "Two more hymns that crossover and year-end thanksgiving services reach for are [To God Be the Glory](/hymns/to-god-be-the-glory) and [Count Your Blessings](/hymns/count-your-blessings), both in Tonic Solfa with a free PDF to print."),
            ("thanksgiving-hymns-church-choir-solfa", "(/hymns/to-god-be-the-glory)",
                "For a year-end thanksgiving or the crossover service, add [To God Be the Glory](/hymns/to-god-be-the-glory) and [Count Your Blessings](/hymns/count-your-blessings), and see every hymn for the day in [Thanksgiving hymns in Tonic Solfa](/hymns/occasions/thanksgiving)."),
            ("christmas-carols-in-tonic-solfa", "(/hymns/occasions/christmas)",
                "Every carol is in [Christmas carols in Tonic Solfa](/hymns/occasions/christmas), among them [Joy to the World](/hymns/joy-to-the-world), [Away in a Manger](/hymns/away-in-a-manger), [The First Noel](/hymns/the-first-noel), [Once in Royal David's City](/hymns/once-in-royal-davids-city) and [Hark! The Herald Angels Sing](/hymns/hark-the-herald-angels-sing), each with its doh, the words and a free PDF."),
            ("easy-christmas-carols-for-church-choir", "(/hymns/joy-to-the-world)",
                "Three more that most choirs learn quickly are [Joy to the World](/hymns/joy-to-the-world), [The First Noel](/hymns/the-first-noel) and [Hark! The Herald Angels Sing](/hymns/hark-the-herald-angels-sing). For a carol that is not in the library, the [Tonic Solfa converter](/tools/tonic-solfa-converter) writes one out from a recording."),
            ("how-to-get-tonic-solfa-from-a-youtube-song", "(/tools/youtube-to-sheet-music)",
                "If YouTube will not let a song through, the quickest way round is to upload the audio file itself, or record the song as it plays: the [Tonic Solfa converter](/tools/tonic-solfa-converter) takes a file or a recording, and [YouTube to sheet music](/tools/youtube-to-sheet-music) shows what a link gives you."),
            ("convert-a-christmas-song-to-tonic-solfa", "(/tools/hum-to-sheet-music)",
                "No recording at all? [Hum it to sheet music](/tools/hum-to-sheet-music) from memory, or photograph the printed music and turn [sheet music into Tonic Solfa](/tools/sheet-music-to-tonic-solfa)."),
        ];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                WITH base AS (SELECT COALESCE(MIN("Position"), 0) AS p FROM blog_topics),
                t(i, slug) AS (VALUES (1, 'nine-lessons-and-carols-order-of-service'), (2, 'how-to-teach-a-christmas-carol-in-four-parts'))
                UPDATE blog_topics SET "Position" = base.p - 10 * (3 - t.i), "UpdatedAtUtc" = now()
                FROM t CROSS JOIN base
                WHERE blog_topics."Slug" = t.slug AND blog_topics."Status" = 'Unused';
                """);

            migrationBuilder.Sql($"""
                UPDATE blog_posts SET
                    "Body" = REPLACE("Body", '## Practical Etiquette for Service Day', '{Quote(DescantSection)}## Practical Etiquette for Service Day'),
                    "RevisedAtUtc" = now(), "UpdatedAtUtc" = now(), "Version" = "Version" + 1
                WHERE "Slug" = 'how-to-sing-a-descant'
                  AND "Body" LIKE '%## Practical Etiquette for Service Day%'
                  AND "Body" NOT LIKE '%{Quote(DescantHeading)}%';
                """);

            foreach (var (slug, marker, paragraph) in ClosingLinks)
            {
                migrationBuilder.Sql($"""
                    UPDATE blog_posts SET
                        "Body" = RTRIM("Body") || E'\n\n' || '{Quote(paragraph)}' || E'\n',
                        "RevisedAtUtc" = now(), "UpdatedAtUtc" = now(), "Version" = "Version" + 1
                    WHERE "Slug" = '{slug}'
                      AND "Body" NOT LIKE '%{Quote(marker)}%';
                    """);
            }

            migrationBuilder.Sql("""
                INSERT INTO blog_site_rebuilds ("Id", "Reason", "RequestedAtUtc", "Attempts")
                SELECT gen_random_uuid(), 'Yuletide links added to seasonal posts', now(), 0
                WHERE EXISTS (SELECT 1 FROM blog_posts WHERE "Slug" IN ('how-to-sing-a-descant', 'crossover-night-service-songs', 'thanksgiving-hymns-church-choir-solfa', 'christmas-carols-in-tonic-solfa', 'easy-christmas-carols-for-church-choir', 'how-to-get-tonic-solfa-from-a-youtube-song', 'convert-a-christmas-song-to-tonic-solfa') AND "UpdatedAtUtc" > now() - interval '1 minute');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The two topics keep their place at the front of the queue: their old places are not known any more.
            migrationBuilder.Sql($"""
                UPDATE blog_posts SET "Body" = REPLACE("Body", '{Quote(DescantSection)}', ''), "UpdatedAtUtc" = now(), "Version" = "Version" + 1
                WHERE "Slug" = 'how-to-sing-a-descant';
                """);
            foreach (var (slug, _, paragraph) in ClosingLinks)
            {
                migrationBuilder.Sql($"""
                    UPDATE blog_posts SET "Body" = REPLACE("Body", E'\n\n' || '{Quote(paragraph)}' || E'\n', ''), "UpdatedAtUtc" = now(), "Version" = "Version" + 1
                    WHERE "Slug" = '{slug}';
                    """);
            }
        }

        /// <summary>Text as a SQL string literal's contents.</summary>
        private static string Quote(string text) => text.Replace("'", "''");
    }
}
