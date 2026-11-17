using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NoteFusion.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Advent and Christmas searches for the blog writer, at the front of its queue (before every topic waiting), so they
    /// are written and indexed while people search for them: Advent from 29 November, carol services, the crossover night.
    /// Each links only to pages the site has. A slug that already has a topic or a post is left alone, so this adds nothing
    /// twice; the writer takes them five a day as it takes any topic.
    /// </summary>
    public partial class QueueSeasonBlogTopics : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                WITH base AS (SELECT COALESCE(MIN("Position"), 0) AS p FROM blog_topics),
                t(i, slug, keyword, intent, angle, links) AS (VALUES
                    (1, 'advent-hymns-in-tonic-solfa', 'advent hymns in tonic solfa', 'Choir directors and organists planning the four Sundays of Advent want hymns their choir can read in Tonic Solfa.', 'Advent starts on 29 November 2026. Suggest hymns for each of the four Sundays from the site''s Advent page, say what each one is for, give its doh and how to teach it in solfa, and end with getting ready for the carols.', '["/hymns/occasions/advent", "/hymns/occasions/christmas"]'),
                    (2, 'easy-christmas-carols-for-church-choir', 'easy christmas carols for church choir', 'A director of a small or new church choir wants carols the choir can learn quickly before Christmas.', 'Name specific carols that are easy and why: a small range, few different notes, a steady rhythm. Give each one''s doh, its range in solfa and a tip for teaching it. Silent Night, Away in a Manger and Once in Royal David''s City first.', '["/hymns/occasions/christmas", "/hymns/silent-night", "/hymns/away-in-a-manger", "/hymns/once-in-royal-davids-city"]'),
                    (3, 'christmas-carol-rehearsal-plan-for-choir', 'christmas carol rehearsal plan for choir', 'A choir director has about four weeks before the carol service and needs a rehearsal plan that gets every part ready.', 'A week-by-week plan: choosing the carols, learning the tunes in solfa, then the parts, then putting it together and the dress rehearsal. Practical times per rehearsal, what singers practise at home, and how part tracks help.', '["/hymns/occasions/christmas", "/hymns/silent-night"]'),
                    (4, 'how-to-teach-a-christmas-carol-in-four-parts', 'how to teach a christmas carol in four parts', 'A choir director wants to teach soprano, alto, tenor and bass a carol from Tonic Solfa.', 'Step by step with Silent Night, whose four parts are on its page in solfa: find doh, sing the tune together, then each part on its own, then two parts at once, then all four. How reading every part from one doh helps.', '["/hymns/silent-night", "/hymns/occasions/christmas"]'),
                    (5, 'nine-lessons-and-carols-order-of-service', 'nine lessons and carols order of service', 'A church planning a festival of nine lessons and carols wants the traditional order and the carols that go with each reading.', 'The traditional order from the opening carol to the final hymn: each lesson, what it tells, and a carol that fits it, linking to the carols on the site in Tonic Solfa so the choir can prepare them.', '["/hymns/occasions/christmas", "/hymns/o-come-all-ye-faithful", "/hymns/once-in-royal-davids-city", "/hymns/hark-the-herald-angels-sing"]'),
                    (6, 'carol-service-songs-list', 'carol service songs list', 'Someone planning a church carol service wants a list of carols to choose from.', 'A practical list grouped by place in the service (opening, the story, the shepherds, the wise men, closing), each with its doh and a link to its solfa page, and a note on what suits a congregation singing along.', '["/hymns/occasions/christmas", "/hymns/joy-to-the-world", "/hymns/the-first-noel"]'),
                    (7, 'choir-warm-ups-before-a-carol-service', 'choir warm ups before carol service', 'A choir director wants a short warm-up before the choir sings at a carol service.', 'A ten-minute warm-up: breath, humming, solfa scales from doh, a tricky interval from one of the carols, and singing the first line of the opening carol. Every exercise in solfa.', '["/hymns/occasions/christmas"]'),
                    (8, 'christmas-songs-for-children-in-tonic-solfa', 'christmas songs for children in tonic solfa', 'A teacher or children''s choir leader wants Christmas songs children can learn from solfa.', 'Carols with small ranges and simple rhythms for children: Away in a Manger, Silent Night, Once in Royal David''s City. How to teach them with hand signs and solfa, with each one''s doh and first notes.', '["/hymns/away-in-a-manger", "/hymns/silent-night", "/hymns/once-in-royal-davids-city"]'),
                    (9, 'how-to-sing-alto-in-christmas-carols', 'how to sing alto in christmas carols', 'An alto, or a director with new altos, wants to hold the alto part in carols instead of drifting to the tune.', 'Why the alto part is hard, and how solfa helps: reading the alto from the same doh as the tune, singing it slowly against the tune, using a part track with the alto loud. Silent Night''s alto as the worked example.', '["/hymns/silent-night", "/hymns/occasions/christmas"]'),
                    (10, 'convert-a-christmas-song-to-tonic-solfa', 'convert christmas song to tonic solfa', 'Someone has a Christmas song (a recording, a YouTube video, a printed page) and wants it in Tonic Solfa for their choir.', 'The ways to get a song into solfa: record or hum it, upload the recording, paste a YouTube link, or photograph the sheet music, with what to check afterwards (the doh, the time). Mention the carols already on the site.', '["/tools/tonic-solfa-converter", "/tools/youtube-to-sheet-music", "/hymns/occasions/christmas"]'),
                    (11, 'best-key-for-christmas-carols-congregation', 'best key for christmas carols for a congregation', 'A music director wants to pitch carols so a congregation can sing them comfortably.', 'What range a congregation sings comfortably, how to choose a doh for each carol, and when to move a carol down. Movable doh means the solfa stays the same in any key. Examples from the carols on the site.', '["/hymns/occasions/christmas", "/hymns/hark-the-herald-angels-sing"]'),
                    (12, 'choir-rehearsal-tracks-for-christmas-carols', 'choir rehearsal tracks for christmas carols', 'A director wants singers to practise their own part at home before the carol service.', 'What a good part track is (your part loud, the others soft, a count-in, the choir''s key), how singers use one at home, and how to send them on WhatsApp. Silent Night''s four parts as the example.', '["/hymns/silent-night", "/hymns/occasions/christmas"]'),
                    (13, 'story-behind-silent-night', 'story behind silent night carol', 'Someone wants to know where Silent Night came from, for a talk, a programme note or interest.', 'Oberndorf, Christmas Eve 1818: Joseph Mohr''s words and Franz Gruber''s tune for guitar, and how it spread. Keep to well-documented facts, then how to sing it from the solfa.', '["/hymns/silent-night"]'),
                    (14, 'christmas-cantata-for-small-church-choir', 'christmas cantata for small church choir', 'A small church choir wants to put on a Christmas cantata or service of song without a big choir.', 'How to build a simple cantata from public-domain carols and readings: an order, which carols for unison and which in parts, keys, and a rehearsal timeline.', '["/hymns/occasions/christmas", "/hymns/silent-night"]'),
                    (15, 'crossover-night-service-songs', 'crossover night service songs', 'A church in Nigeria or Ghana planning the 31 December crossover (watchnight) service wants hymns and songs for it.', 'Hymns of thanksgiving and the new year for a crossover service, in the order of the night (thanksgiving, prayer, the countdown, the first hymn of the year), with solfa for the hymns on the site.', '["/hymns", "/hymns/occasions/thanksgiving"]')
                )
                INSERT INTO blog_topics ("Id", "Slug", "Keyword", "Intent", "Angle", "links_json", "Status", "Position", "PostId", "CreatedAtUtc", "UpdatedAtUtc")
                SELECT gen_random_uuid(), t.slug, t.keyword, t.intent, t.angle, t.links, 'Unused', base.p - 10 * (16 - t.i), NULL, now(), now()
                FROM t CROSS JOIN base
                WHERE NOT EXISTS (SELECT 1 FROM blog_posts p WHERE p."Slug" = t.slug)
                ON CONFLICT ("Slug") DO NOTHING;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DELETE FROM blog_topics WHERE "Status" = 'Unused' AND "Slug" IN ('advent-hymns-in-tonic-solfa', 'easy-christmas-carols-for-church-choir', 'christmas-carol-rehearsal-plan-for-choir', 'how-to-teach-a-christmas-carol-in-four-parts', 'nine-lessons-and-carols-order-of-service', 'carol-service-songs-list', 'choir-warm-ups-before-a-carol-service', 'christmas-songs-for-children-in-tonic-solfa', 'how-to-sing-alto-in-christmas-carols', 'convert-a-christmas-song-to-tonic-solfa', 'best-key-for-christmas-carols-congregation', 'choir-rehearsal-tracks-for-christmas-carols', 'story-behind-silent-night', 'christmas-cantata-for-small-church-choir', 'crossover-night-service-songs');
                """);
        }
    }
}
