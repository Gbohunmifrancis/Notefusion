using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NoteFusion.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Two Christmas posts went live titled with the request typed into the writer, "Write More Blogpost on Christmas",
    /// in their title, slug, description, keyword, headings and opening. A published post's slug is locked in the
    /// console, so they are put right here: a title, description and search phrase for the reader, the two sentences and
    /// three headings that quoted the request rewritten, every post's links to them moved to the new addresses, the
    /// covers (which drew the old title) dropped so start-up draws new ones, and a site rebuild staged. The old
    /// addresses answer 301 from web-site/_redirects. A slug already taken leaves that post as it is. Three other titles
    /// lose a capital on a small word mid-title ("Sing It a Cappella").
    /// </summary>
    public partial class RetitleChristmasBlogPosts : Migration
    {
        private const string Openings = "christmas-carol-openings-in-tonic-solfa", CountIn = "how-to-count-in-christmas-carols";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql($"""
                UPDATE blog_posts SET
                    "Slug" = '{Openings}',
                    "Title" = '6 Christmas Carol Openings in Tonic Solfa',
                    "Description" = 'The first solfa notes of six Christmas carols, grouped by starting syllable, so your choir comes in together on every carol.',
                    "Keyword" = 'christmas carol openings in tonic solfa',
                    "Body" = REPLACE(REPLACE("Body",
                        'My own note to myself this autumn was short: write more blogpost on Christmas, and make it something a choir can use at the very next rehearsal.',
                        'This page puts the Christmas carol openings in tonic solfa side by side, as something a choir can use at the very next rehearsal.'),
                        '## Why write more blogpost on Christmas carols at all?',
                        '## Why do carol openings need their own page?'),
                    "CoverUrl" = NULL, "CoverAlt" = NULL, "CoverWidth" = NULL, "CoverHeight" = NULL,
                    "RevisedAtUtc" = now(), "UpdatedAtUtc" = now(), "Version" = "Version" + 1
                WHERE "Slug" = 'write-more-blogpost-on-christmas'
                  AND NOT EXISTS (SELECT 1 FROM blog_posts o WHERE o."Slug" = '{Openings}');

                UPDATE blog_posts SET
                    "Slug" = '{CountIn}',
                    "Title" = 'How to Count in a Christmas Carol: 8 Carols in Solfa',
                    "Description" = 'How to count in eight Christmas carols in 3/4, 4/4 and 6/8, with pickups shown in solfa so the choir starts together.',
                    "Keyword" = 'how to count in a christmas carol',
                    "Body" = REPLACE(REPLACE(REPLACE("Body",
                        'The brief I set myself for this page was short: write more blogpost on Christmas, and make it useful at the next rehearsal.',
                        'This page answers how to count in a Christmas carol so the whole choir starts together, in a way you can use at the next rehearsal.'),
                        '## Write more blogpost on Christmas: why the count-in matters',
                        '## Why the count-in matters'),
                        '## Write more blogpost on Christmas: what to take into Sunday',
                        '## What to take into Sunday'),
                    "CoverUrl" = NULL, "CoverAlt" = NULL, "CoverWidth" = NULL, "CoverHeight" = NULL,
                    "RevisedAtUtc" = now(), "UpdatedAtUtc" = now(), "Version" = "Version" + 1
                WHERE "Slug" = 'write-more-blogpost-on-christmas-2'
                  AND NOT EXISTS (SELECT 1 FROM blog_posts o WHERE o."Slug" = '{CountIn}');

                -- Links to them from any post (the part-two link first: the part-one address is its prefix).
                UPDATE blog_posts SET
                    "Body" = REPLACE(REPLACE("Body",
                        '(/blog/write-more-blogpost-on-christmas-2', '(/blog/{CountIn}'),
                        '(/blog/write-more-blogpost-on-christmas', '(/blog/{Openings}'),
                    "UpdatedAtUtc" = now(), "Version" = "Version" + 1
                WHERE "Body" LIKE '%(/blog/write-more-blogpost-on-christmas%'
                  AND EXISTS (SELECT 1 FROM blog_posts o WHERE o."Slug" = '{Openings}')
                  AND EXISTS (SELECT 1 FROM blog_posts o WHERE o."Slug" = '{CountIn}');

                -- Three titles with a small word capitalised mid-title (their covers drew it, so they are drawn again).
                UPDATE blog_posts SET "Title" = t.fixed, "CoverUrl" = NULL, "CoverAlt" = NULL, "CoverWidth" = NULL, "CoverHeight" = NULL,
                    "UpdatedAtUtc" = now(), "Version" = "Version" + 1
                FROM (VALUES
                    ('Beautiful Savior Tonic Solfa for Choir: Sing It A Cappella', 'Beautiful Savior Tonic Solfa for Choir: Sing It a Cappella'),
                    ('How to Train a Choir to Sing A Cappella: 6 Solfa Steps', 'How to Train a Choir to Sing a Cappella: 6 Solfa Steps'),
                    ('Choir Singing Sharp? How to Fix It With 4 Solfa Drills', 'Choir Singing Sharp? How to Fix It with 4 Solfa Drills')
                ) AS t(was, fixed)
                WHERE blog_posts."Title" = t.was;

                -- A request still waiting in the queue would be written up the same way.
                UPDATE blog_topics SET "Status" = 'Skipped', "UpdatedAtUtc" = now()
                WHERE "Status" = 'Unused' AND ("Keyword" ILIKE '%blogpost%' OR "Keyword" ILIKE '%blog post%');

                INSERT INTO blog_site_rebuilds ("Id", "Reason", "RequestedAtUtc", "Attempts")
                SELECT gen_random_uuid(), 'Two Christmas posts and three titles put right', now(), 0
                WHERE EXISTS (SELECT 1 FROM blog_posts WHERE "Slug" IN ('{Openings}', '{CountIn}'))
                   OR EXISTS (SELECT 1 FROM blog_posts WHERE "Title" LIKE '%Sing It a Cappella' OR "Title" LIKE '%Sing a Cappella: 6 Solfa Steps' OR "Title" LIKE '%Fix It with 4 Solfa Drills');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The words are not put back: the old ones were the mistake. Only the addresses return, so a rollback's
            // site and its redirects agree.
            migrationBuilder.Sql($"""
                UPDATE blog_posts SET "Body" = REPLACE(REPLACE("Body",
                        '(/blog/{CountIn}', '(/blog/write-more-blogpost-on-christmas-2'),
                        '(/blog/{Openings}', '(/blog/write-more-blogpost-on-christmas')
                WHERE "Body" LIKE '%(/blog/{CountIn}%' OR "Body" LIKE '%(/blog/{Openings}%';
                UPDATE blog_posts SET "Slug" = 'write-more-blogpost-on-christmas' WHERE "Slug" = '{Openings}';
                UPDATE blog_posts SET "Slug" = 'write-more-blogpost-on-christmas-2' WHERE "Slug" = '{CountIn}';
                """);
        }
    }
}
