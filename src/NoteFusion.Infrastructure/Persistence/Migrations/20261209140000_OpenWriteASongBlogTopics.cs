using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NoteFusion.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Write a song and Practice grooves open (9 Dec 2026). The ten topics <c>QueueWriteASongBlogTopics</c> queued told the
    /// writer the feature was not open yet; those still unused now say it is open, on the web app for Pro with one free song
    /// and one free groove to try, still never naming an artist. Two launch topics go in front of every topic waiting: what
    /// Write a song does, and practice grooves for a choir. A slug that already has a topic or a post is left alone. Down
    /// puts the old words back on the ten still unused and removes the two launch topics still unused.
    /// </summary>
    public partial class OpenWriteASongBlogTopics : Migration
    {
        private const string Closed = "The feature is not open yet: never promise a date, never name an artist.";

        private const string Open =
            "The feature is open now: on notefusion.studio/app for Pro, with one free song and one free groove to try for every account; say so plainly and send readers there. Never name an artist.";

        private const string Slugs =
            "'how-to-write-a-praise-chorus-for-your-choir', 'write-a-song-in-yoruba-for-church', 'afro-gospel-drum-grooves-to-practise-with', 'from-lyrics-to-tonic-solfa', 'how-to-write-a-harvest-thanksgiving-song', 'new-songs-for-a-youth-choir', 'practise-hymns-with-a-highlife-groove', 'how-to-teach-a-new-chorus-in-four-parts', 'hymns-in-3-4-time-with-a-drum-loop', 'can-ai-write-a-song-for-church'";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql($"""
                UPDATE blog_topics SET "Angle" = replace("Angle", '{Closed}', '{Open}'), "UpdatedAtUtc" = now()
                WHERE "Status" = 'Unused' AND "Slug" IN ({Slugs});
                """);

            migrationBuilder.Sql("""
                WITH base AS (SELECT COALESCE(MIN("Position"), 0) AS p FROM blog_topics),
                t(i, slug, keyword, intent, angle, links) AS (VALUES
                    (1, 'write-a-song-and-get-the-tonic-solfa', 'write a song and get the sheet music', 'Someone with words or an idea for a song wants it sung and written down as sheet music for a choir.', 'Introduce NoteFusion''s Write a song, open now: give your own words (sung exactly as written) or describe an idea, pick a style, English or Yoruba, 4/4 or 3/4; one voice sings it (the music is made with AI by ElevenLabs, say so plainly), and NoteFusion writes the Tonic Solfa, the staff notation and four SATB parts, with the band kept as a backing to rehearse over. Pro has 10 songs a month; every account has one free song to try, on notefusion.studio/app. Then tips for words that sing well and for teaching the parts. Never name an artist or imitate one.', '["/tools/write-a-song", "/tools/practice-grooves", "/guides/what-is-tonic-solfa"]'),
                    (2, 'drum-loops-for-choir-practice', 'drum loop for choir practice', 'A choir director or church singer wants a steady beat to rehearse a song or hymn over.', 'Why a choir keeps time better over a steady groove, how to start slow, and how to count bars in solfa. Then NoteFusion''s Practice grooves, open now: a percussion-only loop in a feel such as Afro gospel, highlife or a gentle church 3/4, locked to the beats and bar lines of any sheet in your library. Pro has 30 a month; every account has one free groove to try, on notefusion.studio/app. Never name an artist.', '["/tools/practice-grooves", "/hymns", "/tools/tonic-solfa-converter"]')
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
                UPDATE blog_topics SET "Angle" = replace("Angle", '{Open}', '{Closed}'), "UpdatedAtUtc" = now()
                WHERE "Status" = 'Unused' AND "Slug" IN ({Slugs});
                """);

            migrationBuilder.Sql("""
                DELETE FROM blog_topics WHERE "Status" = 'Unused' AND "Slug" IN ('write-a-song-and-get-the-tonic-solfa', 'drum-loops-for-choir-practice');
                """);
        }
    }
}
