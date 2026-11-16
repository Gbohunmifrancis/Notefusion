using System.Text;
using NoteFusion.Application.Support;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Infrastructure.Media;
using NoteFusion.Infrastructure.Transcriptions;
using SkiaSharp;

namespace NoteFusion.Tests.Support;

/// <summary>
/// Pictures in the support chat: only a JPEG, PNG or WebP that decodes as one is taken, whatever it calls itself; what is
/// kept is the server's own new JPEG (scaled down, no metadata, nothing riding along), in the file store under the thread
/// owner's folder; a picture is handed only to its thread's customer and the admins, and goes with its account; and the
/// day's limits hold.
/// </summary>
public class SupportPictureTests
{
    private static readonly DateTime Now = new(2026, 11, 16, 15, 0, 0, DateTimeKind.Utc);
    private const string VisitorKey = "pppppppppppppppppppppppppppppppp";
    private const string OtherKey = "qqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqq";

    private static byte[] Picture(int width, int height, SKEncodedImageFormat format = SKEncodedImageFormat.Jpeg, SKColor? colour = null)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        bitmap.Erase(colour ?? new SKColor(30, 90, 200));
        using var data = bitmap.Encode(format, 90);
        return data.ToArray();
    }

    private static bool Contains(byte[] haystack, string needle)
        => haystack.AsSpan().IndexOf(Encoding.ASCII.GetBytes(needle)) >= 0;

    // ── The picture itself ────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(SKEncodedImageFormat.Jpeg)]
    [InlineData(SKEncodedImageFormat.Png)]
    [InlineData(SKEncodedImageFormat.Webp)]
    public void A_jpeg_png_or_webp_is_kept_as_a_new_jpeg_at_most_1600_on_its_longest_side(SKEncodedImageFormat format)
    {
        var made = SupportPictureMaker.Make(Picture(3200, 1800, format));

        Assert.True(made.IsSuccess);
        Assert.Equal((1600, 900), (made.Value.Width, made.Value.Height));
        Assert.True(made.Value.Jpeg.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]));
        using var codec = SKCodec.Create(new MemoryStream(made.Value.Jpeg));
        Assert.Equal(SKEncodedImageFormat.Jpeg, codec.EncodedFormat);
        Assert.Equal((1600, 900), (codec.Info.Width, codec.Info.Height));
    }

    [Fact]
    public void A_small_picture_keeps_its_size()
    {
        var made = SupportPictureMaker.Make(Picture(400, 300, SKEncodedImageFormat.Png));
        Assert.Equal((400, 300), (made.Value.Width, made.Value.Height));
    }

    [Fact]
    public void Nothing_that_rode_along_with_the_upload_is_kept_metadata_or_a_payload_after_the_picture()
    {
        // A JPEG with an EXIF block (a camera's make and a GPS tag's name) spliced in after its start, and a page and a
        // script appended after its end: a polyglot that some readers would take for HTML.
        var jpeg = Picture(800, 600);
        var exif = new List<byte> { 0xFF, 0xE1 };
        var exifBody = Encoding.ASCII.GetBytes("Exif\0\0MakeEvilCam GPSLatitude 6.5244N comment<script>alert(1)</script>");
        var length = exifBody.Length + 2;
        exif.Add((byte)(length >> 8));
        exif.Add((byte)(length & 0xFF));
        exif.AddRange(exifBody);
        var upload = jpeg.Take(2).Concat(exif).Concat(jpeg.Skip(2))
            .Concat(Encoding.ASCII.GetBytes("<html><script>fetch('/api/admin')</script></html>")).ToArray();
        Assert.True(Contains(upload, "<script>"));

        var made = SupportPictureMaker.Make(upload);

        Assert.True(made.IsSuccess);
        foreach (var kept in new[] { "Exif", "EvilCam", "GPS", "<script", "<html", "fetch(" })
            Assert.False(Contains(made.Value.Jpeg, kept), kept);
    }

    [Fact]
    public void A_see_through_picture_is_drawn_on_white()
    {
        var made = SupportPictureMaker.Make(Picture(64, 64, SKEncodedImageFormat.Png, SKColors.Transparent));
        using var back = SKBitmap.Decode(made.Value.Jpeg);
        var pixel = back.GetPixel(32, 32);
        Assert.True(pixel.Red > 245 && pixel.Green > 245 && pixel.Blue > 245, pixel.ToString());
    }

    public static TheoryData<string, byte[]> NotPictures() => new()
    {
        { "an SVG (it can carry script)", Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\" onload=\"alert(1)\"/>") },
        { "an HTML page", Encoding.UTF8.GetBytes("<!doctype html><script>alert(1)</script>") },
        { "a GIF", Encoding.ASCII.GetBytes("GIF89a\x01\0\x01\0\0\0\0;") },
        { "a PDF", Encoding.ASCII.GetBytes("%PDF-1.7\n1 0 obj<</JS(app.alert(1))>>") },
        { "a Windows program", Encoding.ASCII.GetBytes("MZ\x90\0\x03\0\0\0\x04\0\0\0\xFF\xFF\0\0This program cannot be run in DOS mode") },
        { "a shell script", Encoding.ASCII.GetBytes("#!/bin/sh\nrm -rf /\n") },
        { "a HEIC photo", [0, 0, 0, 0x18, (byte)'f', (byte)'t', (byte)'y', (byte)'p', (byte)'h', (byte)'e', (byte)'i', (byte)'c', 0, 0, 0, 0] },
        { "a JPEG's first bytes and nothing of a picture", [0xFF, 0xD8, 0xFF, 0xE0, .. Encoding.ASCII.GetBytes("<?php system($_GET['c']); ?>")] },
        { "a RIFF that is a WAV, not a WebP", [.. Encoding.ASCII.GetBytes("RIFF"), 36, 0, 0, 0, .. Encoding.ASCII.GetBytes("WAVEfmt ")] },
        { "nothing", [] },
    };

    [Theory]
    [MemberData(nameof(NotPictures))]
    public void Anything_that_is_not_a_jpeg_png_or_webp_picture_is_refused(string what, byte[] upload)
    {
        var made = SupportPictureMaker.Make(upload);
        Assert.True(made.IsFailure, what);
        Assert.Equal("SUPPORT_PICTURE_TYPE", made.Error.Code);
    }

    [Fact]
    public void A_picture_that_declares_more_pixels_than_allowed_is_refused_before_it_is_decoded()
    {
        // A real 1×1 PNG whose header is rewritten to claim 20,000 × 20,000 (400 MP, 1.6 GB decoded), its checksum mended.
        var png = Picture(1, 1, SKEncodedImageFormat.Png);
        WriteBigEndian(png, 16, 20_000);
        WriteBigEndian(png, 20, 20_000);
        WriteBigEndian(png, 29, Crc32(png.AsSpan(12, 17)));

        var started = DateTime.UtcNow;
        var made = SupportPictureMaker.Make(png);

        Assert.Equal("SUPPORT_PICTURE_TYPE", made.Error.Code);
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(2));
    }

    [Fact]
    public void A_picture_over_5_mb_is_refused_without_being_read()
    {
        var upload = new byte[SupportPictureRules.MaxUploadBytes + 1];
        new byte[] { 0xFF, 0xD8, 0xFF }.CopyTo(upload, 0);
        Assert.Equal("SUPPORT_PICTURE_TOO_LARGE", SupportPictureMaker.Make(upload).Error.Code);
    }

    private static void WriteBigEndian(byte[] bytes, int at, uint value)
    {
        bytes[at] = (byte)(value >> 24);
        bytes[at + 1] = (byte)(value >> 16);
        bytes[at + 2] = (byte)(value >> 8);
        bytes[at + 3] = (byte)value;
    }

    private static uint Crc32(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data)
        {
            crc ^= b;
            for (var k = 0; k < 8; k++)
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
        }
        return ~crc;
    }

    // ── In the chat ───────────────────────────────────────────────────────────────────────────────────────────────

    private sealed class World : IDisposable
    {
        public TestHarness H { get; } = new(Now);
        public InMemoryJobEvents Events { get; } = new();
        public User Admin { get; }

        public World()
        {
            Admin = User.CreateAdmin("Francis Gbohunmi", "francis@notefusion.studio", H.Hasher.Hash("pw"), Now.AddDays(-90));
            H.Db.Users.Add(Admin);
            H.Db.WebPushSubscriptions.Add(WebPushSubscription.Create(Admin.Id, "https://fcm.googleapis.com/fcm/send/console", "p", "a", null, Now,
                WebPushSubscription.ConsoleAudience));
            H.Db.SaveChanges();
        }

        public User Customer(string email)
        {
            var user = User.Create("Ada Obi", email, H.Hasher.Hash("pw"), Now.AddDays(-10));
            H.Db.Users.Add(user);
            H.Db.SaveChanges();
            return user;
        }

        public Task<NoteFusion.Shared.Results.Result<SupportMessageDto>> Send(byte[]? picture, string? body = null, Guid? userId = null, string? key = VisitorKey)
            => new SendSupportMessageCommandHandler(H.Db, new StubCurrentUser(userId), H.Clock, Events, H.Push, H.WebPush, new SupportPictureMaker(), H.SupportPictures)
                .Handle(new SendSupportMessageCommand(body, userId is null ? key : null, "web", "/app", null, null, picture), default);

        public Task<NoteFusion.Shared.Results.Result<SupportMessageDto>> Answer(Guid conversationId, byte[] picture, string? body = null)
            => new ReplySupportCommandHandler(H.Db, new StubCurrentUser(Admin.Id, UserRole.Admin), H.Clock, Events, H.Push, H.WebPush, new SupportPictureMaker(), H.SupportPictures)
                .Handle(new ReplySupportCommand(conversationId, body, picture), default);

        public Task<NoteFusion.Shared.Results.Result<byte[]>> Fetch(Guid messageId, Guid? userId = null, string? key = VisitorKey)
            => new GetSupportPictureQueryHandler(H.Db, new StubCurrentUser(userId), H.SupportPictures).Handle(new GetSupportPictureQuery(messageId, key), default);

        public void Dispose() => H.Dispose();
    }

    [Fact]
    public async Task A_picture_alone_is_a_message_the_thread_shows_with_its_size_and_the_admins_are_told_it_is_a_picture()
    {
        using var w = new World();

        var sent = await w.Send(Picture(2000, 1000));

        Assert.True(sent.IsSuccess);
        Assert.Equal("", sent.Value.Body);
        Assert.Equal(new SupportPictureDto(1600, 800), sent.Value.Picture);
        // Kept in the file store as the server's JPEG, under the visitor thread's own folder and a name nobody is told.
        var conversation = w.H.Db.SupportConversations.Single();
        var key = w.H.Db.SupportMessages.Single().PictureKey!;
        Assert.StartsWith($"support/v/{conversation.Id:N}/", key);
        Assert.True(w.H.SupportPictures.Files[key].AsSpan().StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]));

        var thread = await new GetSupportThreadQueryHandler(w.H.Db, new StubCurrentUser(null), w.H.Clock)
            .Handle(new GetSupportThreadQuery(VisitorKey), default);
        var shown = Assert.Single(thread.Value.Messages);
        Assert.Equal(new SupportPictureDto(1600, 800), shown.Picture);
        Assert.Equal("[Picture]", shown.Said);

        var (_, push) = Assert.Single(w.H.WebPush.SentToConsole);
        Assert.Equal("[Picture]", push.Body);
        var row = Assert.Single((await new GetSupportInboxQueryHandler(w.H.Db).Handle(new GetSupportInboxQuery(), default)).Value);
        Assert.Equal("[Picture]", row.LastMessage);
    }

    [Fact]
    public async Task Words_can_go_with_a_picture()
    {
        using var w = new World();
        var sent = await w.Send(Picture(300, 200), "This is the screen I get");
        Assert.Equal(("This is the screen I get", "[Picture] This is the screen I get"), (sent.Value.Body, sent.Value.Said));
    }

    [Fact]
    public async Task A_refused_picture_leaves_nothing_behind()
    {
        using var w = new World();
        var sent = await w.Send(Encoding.UTF8.GetBytes("<svg onload=alert(1)>"), "look");
        Assert.Equal("SUPPORT_PICTURE_TYPE", sent.Error.Code);
        Assert.Empty(w.H.Db.SupportMessages);
        Assert.Empty(w.H.SupportPictures.Files);
    }

    [Fact]
    public async Task When_the_file_store_is_down_nothing_is_sent_and_the_customer_is_told_in_words()
    {
        using var w = new World();
        w.H.SupportPictures.Refuse = true;
        var sent = await w.Send(Picture(300, 200), "look");
        Assert.Equal("SUPPORT_PICTURE_UNAVAILABLE", sent.Error.Code);
        Assert.Empty(w.H.Db.SupportMessages);
    }

    [Fact]
    public async Task An_accounts_pictures_are_in_its_own_folder_and_go_when_the_account_is_deleted()
    {
        using var w = new World();
        var ada = w.Customer("ada@example.com");
        await w.Send(Picture(300, 200), userId: ada.Id);
        var id = w.H.Db.SupportConversations.Single().Id;
        await w.Answer(id, Picture(300, 200));   // ours goes in the customer's thread's folder too
        Assert.Equal(2, w.H.SupportPictures.Files.Count);
        Assert.All(w.H.SupportPictures.Files.Keys, k => Assert.StartsWith($"support/u/{ada.Id:N}/", k));

        w.H.Db.Users.Remove(ada);
        await w.H.Db.SaveChangesAsync();

        Assert.Contains($"u/{ada.Id:N}", w.H.SupportPictures.SweptFolders);
        Assert.Empty(w.H.SupportPictures.Files);
    }

    [Fact]
    public async Task A_picture_is_handed_to_its_own_customer_and_the_admins_and_to_no_one_else()
    {
        using var w = new World();
        var ada = w.Customer("ada@example.com");
        var bola = w.Customer("bola@example.com");
        var adas = (await w.Send(Picture(300, 200), userId: ada.Id)).Value.Id;
        var visitors = (await w.Send(Picture(300, 200))).Value.Id;

        Assert.True((await w.Fetch(adas, ada.Id)).IsSuccess);
        Assert.True((await w.Fetch(visitors, key: VisitorKey)).IsSuccess);

        // Another account, another visitor, nobody, and a visitor naming an account's picture: all as if it did not exist.
        Assert.Equal("SUPPORT_PICTURE_NOT_FOUND", (await w.Fetch(adas, bola.Id)).Error.Code);
        Assert.Equal("SUPPORT_PICTURE_NOT_FOUND", (await w.Fetch(visitors, key: OtherKey)).Error.Code);
        Assert.Equal("SUPPORT_PICTURE_NOT_FOUND", (await w.Fetch(visitors, key: null)).Error.Code);
        Assert.Equal("SUPPORT_PICTURE_NOT_FOUND", (await w.Fetch(adas, key: VisitorKey)).Error.Code);

        var admin = new GetAdminSupportPictureQueryHandler(w.H.Db, w.H.SupportPictures);
        Assert.True((await admin.Handle(new GetAdminSupportPictureQuery(adas), default)).IsSuccess);
        Assert.Equal("SUPPORT_PICTURE_NOT_FOUND", (await admin.Handle(new GetAdminSupportPictureQuery(Guid.NewGuid()), default)).Error.Code);
    }

    [Fact]
    public async Task An_admin_can_answer_with_a_picture_and_the_customer_can_open_it()
    {
        using var w = new World();
        var ada = w.Customer("ada@example.com");
        await w.Send(null, "Where is the Save button?", ada.Id);
        var id = w.H.Db.SupportConversations.Single().Id;

        var answer = await w.Answer(id, Picture(1170, 2532, SKEncodedImageFormat.Png), "It's here, top right.");

        Assert.True(answer.IsSuccess);
        Assert.True(answer.Value.FromAdmin);
        Assert.Equal(new SupportPictureDto(739, 1600), answer.Value.Picture);
        Assert.True((await w.Fetch(answer.Value.Id, ada.Id)).IsSuccess);
    }

    [Fact]
    public async Task A_customer_sends_ten_pictures_a_day_and_is_then_asked_for_words()
    {
        using var w = new World();
        for (var i = 0; i < SupportPictureRules.PerCustomerPerDay; i++)
        {
            w.H.Clock.UtcNow = Now.AddMinutes(10 * i);   // past the five-minute burst limit
            Assert.True((await w.Send(Picture(50, 50))).IsSuccess);
        }

        var refused = await w.Send(Picture(50, 50));
        Assert.Equal("SUPPORT_PICTURE_LIMIT", refused.Error.Code);
        Assert.True((await w.Send(null, "Words still go")).IsSuccess);

        w.H.Clock.UtcNow = Now.AddDays(1).AddMinutes(1);
        Assert.True((await w.Send(Picture(50, 50))).IsSuccess);   // a day after the first
    }

    [Fact]
    public async Task Website_visitors_share_one_days_allowance_of_pictures_and_accounts_are_not_held_by_it()
    {
        using var w = new World();
        // The day's visitor pictures, already sent from many made-up keys.
        for (var i = 0; i < SupportPictureRules.VisitorsPerDay; i++)
        {
            var c = SupportConversation.ForVisitor($"hash{i}", Now.AddHours(-1));
            var m = SupportMessage.WithPicture(c.Id, null, null, $"support/v/{c.Id:N}/x.jpg", 10, 10, Now.AddHours(-1));
            w.H.Db.SupportConversations.Add(c);
            w.H.Db.SupportMessages.Add(m);
        }
        w.H.Db.SaveChanges();

        Assert.Equal("SUPPORT_PICTURE_BUSY", (await w.Send(Picture(50, 50), key: OtherKey)).Error.Code);
        Assert.True((await w.Send(Picture(50, 50), userId: w.Customer("ada@example.com").Id)).IsSuccess);
    }
}
