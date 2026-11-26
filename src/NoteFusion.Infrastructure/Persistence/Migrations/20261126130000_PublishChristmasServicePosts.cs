using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NoteFusion.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// The two Christmas posts the Yuletide push queued (YuletideBlogTopicsAndLinks moved their topics to the front of the
    /// writer's queue) but the writer never wrote: from 24 Nov 2026 every scheduled batch failed, Gemini answering 503 on
    /// every model it tried. Both are written here by hand and published as the founder's own (Source Manual, author
    /// francis): the nine lessons and carols order of service, and teaching a Christmas carol in four parts. Every hymn,
    /// solfa block and link is one the site has (checked by building the site with them). Each post is added once (a slug
    /// already taken is left alone), its topic is marked used with the post, and a site rebuild is staged; the covers are
    /// drawn at the API's start (BlogGenerationRunner.AddMissingCoversAsync). Down takes the two posts out again (only
    /// these rows, by id) and puts their topics back in the queue.
    /// </summary>
    public partial class PublishChristmasServicePosts : Migration
    {
        internal sealed record Post(string Id, string Slug, string Title, string SeoTitle, string Description, string Keyword,
            string Tags, string Faq, string Body);

        internal static readonly Post[] Posts =
        [
            new(
                Id: "6c1f4d9e-2b7a-4e35-9a51-0d3c8e7b9a01",
                Slug: "nine-lessons-and-carols-order-of-service",
                Title: "Nine Lessons and Carols Order of Service, with Carols in Tonic Solfa",
                SeoTitle: "Nine Lessons and Carols Order of Service (Tonic Solfa)",
                Description: "The nine lessons and carols order of service: each reading, what it tells and a carol to follow it, with the doh and time and a link to each in Tonic Solfa.",
                Keyword: "nine lessons and carols order of service",
                Tags: "[\"christmas\",\"choir\",\"carol-service\",\"tonic-solfa\"]",
                Faq: "[{\"question\":\"What are the nine lessons in a Festival of Nine Lessons and Carols?\",\"answer\":\"Genesis 3 (the Fall), Genesis 22 (the promise to Abraham), Isaiah 9 and Isaiah 11 (the prophecies), Luke 1 (the angel greets Mary), Luke 2 twice (the birth, then the shepherds), Matthew 2 (the wise men) and John 1 (the Word made flesh).\"},{\"question\":\"Which carol opens a Nine Lessons and Carols service?\",\"answer\":\"Traditionally Once in Royal David's City, sung as the choir processes in, with the first verse often sung by a single voice.\"},{\"question\":\"Which hymn ends the service?\",\"answer\":\"Hark! The Herald Angels Sing is the traditional final hymn, sung after the collect and blessing, with O Come, All Ye Faithful sung after the ninth lesson.\"}]",
                Body: """"
The nine lessons and carols order of service runs like this: a processional carol, a bidding prayer, nine Bible readings that tell the Christmas story from the Fall to the Word made flesh, a carol or hymn after each reading, then a closing prayer, the blessing and a final hymn. Below is the traditional order, what each lesson tells, and a carol that fits each one, every carol linked to its page in Tonic Solfa so your choir can start learning tonight.

The service began on Christmas Eve 1880 at Truro, in Cornwall, where Bishop Edward White Benson drew it up for his new cathedral. King's College, Cambridge took it up in 1918, and its broadcast has made the shape familiar to churches all over the world, from village chapels in England to cathedral choirs in Lagos, Accra and Nairobi.

## What is the order of a Festival of Nine Lessons and Carols?

| Part | Reading | Carol to follow (doh, time) |
|---|---|---|
| Processional | The choir enters | [Once in Royal David's City](/hymns/once-in-royal-davids-city) (F, 4/4) |
| Bidding prayer | The call to hear the story | |
| Lesson 1 | Genesis 3: the Fall, and the promise that the serpent will be crushed | [Of the Father's Love Begotten](/hymns/of-the-fathers-love-begotten-divinum-mysterium-isorythmic) (Eb, 4/4) |
| Lesson 2 | Genesis 22: God's promise to Abraham | [It Came upon a Midnight Clear](/hymns/it-came-upon-a-midnight-clear) (Bb, 6/8) |
| Lesson 3 | Isaiah 9: a great light, and a child born | [O Little Town of Bethlehem](/hymns/o-little-town-of-bethlehem) (F, 4/4) |
| Lesson 4 | Isaiah 11: the stem of Jesse and the peaceable kingdom | [Joy to the World](/hymns/joy-to-the-world) (D, 2/4) |
| Lesson 5 | Luke 1: the angel Gabriel greets Mary | [Gentle Mary Laid Her Child](/hymns/gentle-mary-laid-her-child) (A, 4/4) |
| Lesson 6 | Luke 2: Jesus is born | [Silent Night](/hymns/silent-night) (Bb, 6/8) |
| Lesson 7 | Luke 2: the shepherds | [While Shepherds Watched Their Flocks](/hymns/while-shepherds-watched-their-flocks) (F, 4/4) |
| Lesson 8 | Matthew 2: the wise men | [We Three Kings](/hymns/we-three-kings) (G, 3/8) |
| Lesson 9 | John 1: the Word made flesh | [O Come, All Ye Faithful](/hymns/o-come-all-ye-faithful) (G, 4/4) |
| Final hymn | After the collect and blessing | [Hark! The Herald Angels Sing](/hymns/hark-the-herald-angels-sing) (F, 4/4) |

King's College reads Genesis 3:8–15, 17–19; Genesis 22:15–18; Isaiah 9:2, 6–7; Isaiah 11:1–3a, 4a, 6–9; Luke 1:26–35, 38; Luke 2:1, 3–7; Luke 2:8–16; Matthew 2:1–12; and John 1:1–14. Many churches shorten a lesson or swap one for a reading of their own, and that is fine. The carols are suggestions that fit the reading they follow, with the doh and time of each as it is written on its page. Choose what your choir can sing well rather than what a cathedral sings.

## The processional: Once in Royal David's City

The service opens with the choir processing in to Once in Royal David's City. At King's a single treble sings the first verse unaccompanied, the choir joins for the second and the congregation for the third. A small church can do the same with any steady voice, as the tune lies in a comfortable range.

```solfa
hymn: once-in-royal-davids-city
bars: 1-3
```

Give the soloist the doh on F before the doors open, and have them sing the first verse slowly enough for the procession to reach the front.

## Lessons one to four: the promise

The first four readings look forward. They tell of the Fall, the promise to Abraham and the prophecies of Isaiah, so the carols here can be quieter and more thoughtful than the ones that come later.

- **After lesson 1**, Of the Father's Love Begotten speaks of Christ "Alpha and Omega", which answers the story of the Fall well. Its plainsong tune moves almost entirely by step.
- **After lesson 2**, It Came upon a Midnight Clear sings of the peace that was promised. It swings gently in 6/8.
- **After lesson 3**, O Little Town of Bethlehem answers Isaiah's "great light" with "in thy dark streets shineth the everlasting light".
- **After lesson 4**, Joy to the World is a bright place for the congregation to stand and sing before the story turns to Mary.

## Lessons five to nine: the story

From the fifth lesson the readings tell the story itself, and the carols follow it closely. Silent Night after the birth is the moment most people remember, so sing it simply:

```solfa
hymn: silent-night
bars: 1-4
```

While Shepherds Watched Their Flocks after the seventh lesson is often sung by everyone, and its tune, Winchester Old, is one almost every congregation knows. After the eighth lesson We Three Kings works as a solo for three men's voices on the middle verses, with everyone on the refrain. [The First Noel](/hymns/the-first-noel) is a good alternative if your choir knows it better.

The ninth lesson, John's prologue, is followed by O Come, All Ye Faithful, whose last verse ("Word of the Father, now in flesh appearing") answers the reading directly.

```solfa
hymn: o-come-all-ye-faithful
bars: 1-3
```

## How do you prepare a choir for the service?

Start four weeks out and learn the carols in the order you will sing them, so the choir rehearses the shape of the evening as well as the notes.

1. **Week one:** sing every carol through on solfa from its doh, tune only. Twelve tunes is a lot for one rehearsal, so take the congregational hymns quickly; the congregation will carry them.
2. **Week two:** add the parts for the carols the choir sings alone. Silent Night's four parts are on [its page](/hymns/silent-night) in solfa, all read from the same doh, so each section can see how its line fits the tune.
3. **Week three:** rehearse the processional while walking, and decide who sings the solo verses.
4. **Week four:** a full run in the church with the readers, so everyone knows when to stand.

Between rehearsals, singers can practise their own line in [NoteFusion](/app), which plays one part loud with the others softly under it. If a carol you want is not in the library, the [Tonic Solfa converter](/tools/tonic-solfa-converter) will write it out from a recording or a link, and every carol above is collected in [Christmas carols in Tonic Solfa](/hymns/occasions/christmas).
""""),
            new(
                Id: "6c1f4d9e-2b7a-4e35-9a51-0d3c8e7b9a02",
                Slug: "how-to-teach-a-christmas-carol-in-four-parts",
                Title: "How to Teach a Christmas Carol in Four Parts (SATB) with Tonic Solfa",
                SeoTitle: "How to Teach a Christmas Carol in Four Parts (SATB)",
                Description: "How to teach a Christmas carol in four parts: one doh for every voice, the tune first, then each part alone, then in pairs. Worked through with Silent Night.",
                Keyword: "how to teach a christmas carol in four parts",
                Tags: "[\"christmas\",\"choir\",\"satb\",\"tonic-solfa\",\"teaching\"]",
                Faq: "[{\"question\":\"Which part should I teach first?\",\"answer\":\"Teach the tune to everyone first, then start the parts with the bass, the slowest-moving line, followed by the tenor and the alto.\"},{\"question\":\"Can a choir learn a carol in four parts in one rehearsal?\",\"answer\":\"A simple carol like Silent Night can be learned in about 30 minutes by a choir that reads solfa; expect a second rehearsal before all four parts are secure.\"},{\"question\":\"Where can I find Silent Night in four parts in Tonic Solfa?\",\"answer\":\"Its page on NoteFusion shows the soprano, alto, tenor and bass in solfa, all read from the same doh, and the parts can be played one at a time in the app.\"}]",
                Body: """"
How to teach a Christmas carol in four parts, in one sentence: give everyone the same doh, teach the tune to the whole choir, then teach each part alone on solfa, put the parts together two at a time, and only then add the words. Reading every part from one doh is what makes it quick, because sopranos, altos, tenors and basses are all counting from the same home note. Here is how I do it with Silent Night, whose four parts are written out in Tonic Solfa on [its page](/hymns/silent-night).

## Why teach every part from one doh?

In staff notation the altos, tenors and basses each have their own clef, their own ledger lines and their own way of seeing the key. In Tonic Solfa they all read the same syllables. When the bass sees d, and the soprano sees d', they know they are singing the same note two octaves apart, and when the alto sees m under a soprano s they can hear the third between them. That shared language means you can call out "altos, start on doh" and everyone understands, which saves you most of a rehearsal.

## Step 1: Set the doh and sing the scale

Silent Night is in B flat, so doh is Bb, in 6/8 time. Give the choir the doh, then sing the scale up and down together on solfa. Take the lower voices down too: tenors and basses sing d s, m, d, below it, because their parts live there.

Five minutes on the scale pays for itself. Every interval in the carol is somewhere in it.

## Step 2: Everyone learns the tune

Teach the whole choir the tune before anyone touches a harmony line, men an octave lower. Everyone needs to know where the tune goes so they can hear their own part against it.

```solfa
hymn: silent-night
bars: 1-4
```

Sing it on solfa first, then on "loo", and only then with the words. When the choir can sing the first two lines without you, move on.

## Step 3: Each part on its own

Now take one section at a time while the others listen. The opening of each part in Silent Night, read from the same doh:

| Part | First notes | What to listen for |
|---|---|---|
| Soprano | s l s m, s l s m | The tune itself |
| Alto | d m r d, d m r d | Stays close under the tune; the same small shape twice |
| Tenor | m, s, m, s, | Rocks between two notes, like a cradle |
| Bass | d, d, d, d, | Holds doh while the others move, then walks down to the dominant |

Start with the bass. It is the slowest-moving part and gives everyone else their footing. Then the tenors, then the altos. Sing each part slowly on solfa, then let the section sing it alone while you play or hum the tune quietly underneath.

## Step 4: Put the parts together two at a time

Do not jump to all four. Pair them up, so each section hears one other line at a time:

1. **Bass and tenor:** the low voices lock together first. With the bass on d, and the tenor rocking on m, s, you can already hear the chord.
2. **Soprano and alto:** the alto sits close under the tune, so this pair teaches the altos to hold their line rather than drift up to the melody.
3. **Soprano and bass:** the outer parts. If these two are in tune with each other, the inner parts have something firm to fit between.

## Step 5: All four, slowly, then the words

Now sing all four parts on solfa at about two-thirds of the speed you will perform it. Stop at the end of each line and hold the last chord so everyone can hear whether it is in tune. When the solfa is secure, sing it on "loo", and only then add the words. Words take attention, and a part that is not yet secure will slide onto the tune the moment the words arrive.

## How long does it take?

With a choir that reads solfa, Silent Night can be learned in four parts in a single 30-minute session:

| Minutes | What you do |
|---|---|
| 0–5 | The doh and the scale, up and down |
| 5–10 | Everyone learns the tune |
| 10–20 | Bass, tenor and alto alone, about three minutes each |
| 20–25 | The parts in pairs |
| 25–30 | All four slowly, then with the words |

The second rehearsal is when it settles. Expect to go over the parts in pairs again before the choir can hold all four with confidence.

## Practising between rehearsals

Most of a choir's progress happens at home, when each singer has their own part in their ears. In [NoteFusion](/app), "Learn my part" plays the part you choose loud with the other three softly under it, so an alto can hear exactly how their line sits against the tune. Every carol in the [Christmas carol pack](/app?view=carols) comes in four parts this way, and Silent Night's parts are free.

## Which carol should you teach in four parts next?

Once the choir has Silent Night, these follow naturally, each a little harder:

- [Once in Royal David's City](/hymns/once-in-royal-davids-city): slow, with a tune that sits comfortably, good for building confidence.
- [While Shepherds Watched Their Flocks](/hymns/while-shepherds-watched-their-flocks): a plain hymn tune where all four parts move together.
- [O Come, All Ye Faithful](/hymns/o-come-all-ye-faithful): the refrain is where the parts open out.
- [Hark! The Herald Angels Sing](/hymns/hark-the-herald-angels-sing): the most demanding of the four, best kept for a choir that is already secure.

Every carol is in [Christmas carols in Tonic Solfa](/hymns/occasions/christmas), and for a song that is not in the library the [Tonic Solfa converter](/tools/tonic-solfa-converter) writes it out from a recording.
""""),
        ];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            foreach (var p in Posts)
            {
                migrationBuilder.Sql($"""
                    INSERT INTO blog_posts ("Id", "Slug", "Title", "Dek", "Description", "Body", tags_json, "Keyword", faq_json,
                        "SeoTitle", "Author", "Status", "Source", "PublishedAtUtc", "CreatedAtUtc", "UpdatedAtUtc", "TopicId",
                        generation_usage_json, review_notes_json, "Version")
                    SELECT '{p.Id}', '{p.Slug}', '{Quote(p.Title)}', NULL, '{Quote(p.Description)}', '{Quote(p.Body)}',
                        '{Quote(p.Tags)}', '{Quote(p.Keyword)}', '{Quote(p.Faq)}', '{Quote(p.SeoTitle)}', 'francis',
                        'Published', 'Manual', now(), now(), now(),
                        (SELECT "Id" FROM blog_topics WHERE "Slug" = '{p.Slug}'), '[]', '[]', 0
                    WHERE NOT EXISTS (SELECT 1 FROM blog_posts WHERE "Slug" = '{p.Slug}' OR "Title" = '{Quote(p.Title)}');
                    """);
                migrationBuilder.Sql($"""
                    UPDATE blog_topics SET "Status" = 'Used', "PostId" = '{p.Id}', "UpdatedAtUtc" = now()
                    WHERE "Slug" = '{p.Slug}' AND EXISTS (SELECT 1 FROM blog_posts WHERE "Id" = '{p.Id}');
                    """);
            }

            migrationBuilder.Sql("""
                INSERT INTO blog_site_rebuilds ("Id", "Reason", "RequestedAtUtc", "Attempts")
                SELECT gen_random_uuid(), 'Christmas service posts published', now(), 0
                WHERE EXISTS (SELECT 1 FROM blog_posts WHERE "Id" IN ('6c1f4d9e-2b7a-4e35-9a51-0d3c8e7b9a01', '6c1f4d9e-2b7a-4e35-9a51-0d3c8e7b9a02'));
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (var p in Posts)
            {
                migrationBuilder.Sql($"""
                    UPDATE blog_topics SET "Status" = 'Unused', "PostId" = NULL, "UpdatedAtUtc" = now()
                    WHERE "Slug" = '{p.Slug}' AND "PostId" = '{p.Id}';
                    DELETE FROM blog_posts WHERE "Id" = '{p.Id}';
                    """);
            }
        }

        /// <summary>Text as a SQL string literal's contents.</summary>
        internal static string Quote(string text) => text.Replace("'", "''");
    }
}
