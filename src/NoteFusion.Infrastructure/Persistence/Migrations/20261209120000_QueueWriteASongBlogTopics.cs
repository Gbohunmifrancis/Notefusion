using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NoteFusion.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Write a song and Practice grooves (9 Dec 2026): ten searches for the blog writer at the front of its queue (before
    /// every topic waiting), each linking /tools/write-a-song or /tools/practice-grooves and only pages the site has. The
    /// promotion goes out before the feature is switched on, so every angle says what it does, that it is Pro's with one
    /// free to try, and that it is not open yet: never a date, never an artist, the music only ever "made with AI". A
    /// slug that already has a topic or a post is left alone, so this adds nothing twice; the writer takes them as it takes
    /// any topic. Down removes those still unused.
    /// </summary>
    public partial class QueueWriteASongBlogTopics : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                WITH base AS (SELECT COALESCE(MIN("Position"), 0) AS p FROM blog_topics),
                t(i, slug, keyword, intent, angle, links) AS (VALUES
                    (1, 'how-to-write-a-praise-chorus-for-your-choir', 'how to write a praise chorus for choir', 'A choir director or worship leader wants a new short praise chorus the choir can learn quickly for a service.', 'What makes a chorus easy to sing: a few short lines, a small range, one syllable to a note, a refrain that repeats. Write the words first, then shape the tune in solfa from doh. End with NoteFusion''s Write a song (Pro, one free song to try): describe the chorus or give its words, one voice sings it and its solfa, staff and SATB parts come back. The feature is not open yet: never promise a date, never name an artist.', '["/tools/write-a-song", "/tools/tonic-solfa-converter", "/guides/what-is-tonic-solfa"]'),
                    (2, 'write-a-song-in-yoruba-for-church', 'write a yoruba gospel song for church', 'A Yoruba-speaking choir director or worship leader wants a new church song in Yoruba.', 'How to write Yoruba words that sing well: the tones of the words and the rise and fall of the tune, short lines, a call and response. Then getting it to the choir in Tonic Solfa. Mention that NoteFusion''s Write a song sings words in Yoruba as well as English and writes the solfa and four parts (Pro, one free song to try). The feature is not open yet: never promise a date, never name an artist.', '["/tools/write-a-song", "/hymns", "/guides/what-is-tonic-solfa"]'),
                    (3, 'afro-gospel-drum-grooves-to-practise-with', 'afro gospel drum groove for practice', 'A church singer, keyboardist or choir wants a steady Afro gospel beat to rehearse over at home.', 'What an Afro gospel groove is made of (kick, talking drum accents, shaker), why practising with a steady beat helps a choir keep time, and how to count it in solfa bars. Then NoteFusion''s Practice grooves: a percussion-only loop in a chosen feel, locked to the beats of any sheet (Pro, one free groove to try). The feature is not open yet: never promise a date, never name an artist.', '["/tools/practice-grooves", "/tools/backing-track-maker"]'),
                    (4, 'from-lyrics-to-tonic-solfa', 'turn lyrics into tonic solfa', 'Someone has the words of a song but no tune, and wants it in Tonic Solfa for a choir.', 'The honest answer first: solfa writes a tune, so words need a melody. The ways to get one: sing it yourself and transcribe the recording, ask a musician, or use NoteFusion''s Write a song, which has one voice sing the words exactly as written and writes the solfa, staff and SATB parts (Pro, one free song to try). Made with AI; say so plainly. The feature is not open yet: never promise a date, never name an artist.', '["/tools/write-a-song", "/tools/hum-to-sheet-music", "/tools/tonic-solfa-converter"]'),
                    (5, 'how-to-write-a-harvest-thanksgiving-song', 'harvest thanksgiving song for choir', 'A church choir in Nigeria or Ghana preparing the harvest thanksgiving service wants a new song for it.', 'Themes and words for a harvest song (thanks, the seasons, giving), a joyful style such as highlife or Afro gospel, a chorus everyone can join, and teaching it in four parts. Mention the thanksgiving hymns on the site and NoteFusion''s Write a song for a new one (Pro, one free song to try). The feature is not open yet: never promise a date, never name an artist.', '["/tools/write-a-song", "/hymns/occasions/harvest", "/hymns"]'),
                    (6, 'new-songs-for-a-youth-choir', 'new song for youth choir', 'A youth choir leader wants fresh songs young singers will enjoy and can learn from solfa.', 'Picking a style young singers like, keeping the range small, writing words about their own lives, and teaching it in solfa with parts. NoteFusion''s Write a song as one way to make a new song with its sheet and SATB parts (Pro, one free song to try). The feature is not open yet: never promise a date, never name an artist.', '["/tools/write-a-song", "/guides/what-is-tonic-solfa"]'),
                    (7, 'practise-hymns-with-a-highlife-groove', 'highlife rhythm for hymns', 'A church musician wants to play or sing familiar hymns over a highlife rhythm.', 'Which hymns in 4/4 suit a highlife lilt, how the rhythm sits under a hymn tune, and practising at a slow speed first. Then NoteFusion''s Practice grooves: a highlife loop locked to the beats of the hymn''s sheet (Pro, one free groove to try). The feature is not open yet: never promise a date, never name an artist.', '["/tools/practice-grooves", "/hymns"]'),
                    (8, 'how-to-teach-a-new-chorus-in-four-parts', 'teach a new chorus in satb', 'A choir director has a new chorus and wants soprano, alto, tenor and bass to learn it.', 'Step by step: the tune first in solfa from one doh, then each part on its own, then two parts, then all four, with part tracks for home practice. Mention that a song written with NoteFusion''s Write a song comes with its four parts written (Pro, one free song to try). The feature is not open yet: never promise a date, never name an artist.', '["/tools/write-a-song", "/tools/tonic-solfa-of-worship-songs"]'),
                    (9, 'hymns-in-3-4-time-with-a-drum-loop', 'practise a hymn in 3/4 time', 'A singer or choir struggles to keep a steady three-beat bar in hymns written in 3/4.', 'How a 3/4 bar is counted and felt, common 3/4 hymns, clapping and counting in solfa, and practising over a gentle church 3/4 groove with NoteFusion''s Practice grooves (Pro, one free groove to try). The feature is not open yet: never promise a date, never name an artist.', '["/tools/practice-grooves", "/hymns", "/guides/what-is-tonic-solfa"]'),
                    (10, 'can-ai-write-a-song-for-church', 'can ai write a song for church', 'A worship leader wonders whether AI can help write a new song for church, and what to watch for.', 'Plainly: what AI music can and cannot do, keeping your own words, avoiding imitation of real artists, checking the sheet by ear. NoteFusion''s Write a song as an example: the music is made with AI by ElevenLabs, sung by one voice, then written down in solfa with four parts (Pro, one free song to try). The feature is not open yet: never promise a date, never name an artist.', '["/tools/write-a-song", "/tools/practice-grooves"]')
                )
                INSERT INTO blog_topics ("Id", "Slug", "Keyword", "Intent", "Angle", "links_json", "Status", "Position", "PostId", "CreatedAtUtc", "UpdatedAtUtc")
                SELECT gen_random_uuid(), t.slug, t.keyword, t.intent, t.angle, t.links, 'Unused', base.p - 10 * (11 - t.i), NULL, now(), now()
                FROM t CROSS JOIN base
                WHERE NOT EXISTS (SELECT 1 FROM blog_posts p WHERE p."Slug" = t.slug)
                ON CONFLICT ("Slug") DO NOTHING;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DELETE FROM blog_topics WHERE "Status" = 'Unused' AND "Slug" IN ('how-to-write-a-praise-chorus-for-your-choir', 'write-a-song-in-yoruba-for-church', 'afro-gospel-drum-grooves-to-practise-with', 'from-lyrics-to-tonic-solfa', 'how-to-write-a-harvest-thanksgiving-song', 'new-songs-for-a-youth-choir', 'practise-hymns-with-a-highlife-groove', 'how-to-teach-a-new-chorus-in-four-parts', 'hymns-in-3-4-time-with-a-drum-loop', 'can-ai-write-a-song-for-church');
                """);
        }
    }
}
