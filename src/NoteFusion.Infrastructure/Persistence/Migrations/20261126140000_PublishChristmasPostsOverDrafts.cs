using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NoteFusion.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// PublishChristmasServicePosts added nothing: both slugs were already taken by drafts the writer made from their topics
    /// before 24 Nov 2026 and left unpublished (a draft with problems stays a Draft), so its "only if the slug is free"
    /// guard skipped them. This puts the hand-written posts into those rows and publishes them: the words, title, search
    /// title, description, keyword, tags and FAQ become the hand-written ones (Source Manual, author francis), and the
    /// cover is cleared so the API draws one for the new title at its start (BlogGenerationRunner.AddMissingCoversAsync).
    /// A post already published under either slug is left alone. A site rebuild is staged. Down puts these two back to
    /// Draft (the drafts' old words are not kept).
    /// </summary>
    public partial class PublishChristmasPostsOverDrafts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            foreach (var p in PublishChristmasServicePosts.Posts)
            {
                migrationBuilder.Sql($"""
                    UPDATE blog_posts SET
                        "Title" = '{Q(p.Title)}', "SeoTitle" = '{Q(p.SeoTitle)}', "SeoDescription" = NULL, "Dek" = NULL,
                        "Description" = '{Q(p.Description)}', "Body" = '{Q(p.Body)}', tags_json = '{Q(p.Tags)}',
                        "Keyword" = '{Q(p.Keyword)}', faq_json = '{Q(p.Faq)}', review_notes_json = '[]',
                        "CoverUrl" = NULL, "CoverAlt" = NULL, "CoverWidth" = NULL, "CoverHeight" = NULL,
                        "Author" = 'francis', "Source" = 'Manual', "Status" = 'Published', "PublishAtUtc" = NULL,
                        "PublishedAtUtc" = now(), "RevisedAtUtc" = now(), "UpdatedAtUtc" = now(), "Version" = "Version" + 1
                    WHERE "Slug" = '{p.Slug}' AND "Status" <> 'Published'
                      AND NOT EXISTS (SELECT 1 FROM blog_posts o WHERE o."Title" = '{Q(p.Title)}' AND o."Slug" <> '{p.Slug}');
                    """);
            }

            migrationBuilder.Sql("""
                INSERT INTO blog_site_rebuilds ("Id", "Reason", "RequestedAtUtc", "Attempts")
                SELECT gen_random_uuid(), 'Christmas service posts published', now(), 0
                WHERE EXISTS (SELECT 1 FROM blog_posts WHERE "Slug" IN ('nine-lessons-and-carols-order-of-service', 'how-to-teach-a-christmas-carol-in-four-parts')
                    AND "Source" = 'Manual' AND "Status" = 'Published' AND "UpdatedAtUtc" > now() - interval '1 minute');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (var p in PublishChristmasServicePosts.Posts)
            {
                migrationBuilder.Sql($"""
                    UPDATE blog_posts SET "Status" = 'Draft', "PublishedAtUtc" = NULL, "UpdatedAtUtc" = now(), "Version" = "Version" + 1
                    WHERE "Slug" = '{p.Slug}' AND "Source" = 'Manual' AND "Id" <> '{p.Id}';
                    """);
            }
        }

        private static string Q(string text) => PublishChristmasServicePosts.Quote(text);
    }
}
