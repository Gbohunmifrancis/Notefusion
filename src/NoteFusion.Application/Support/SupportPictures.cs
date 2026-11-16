using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Support;

// Pictures in the support chat (a screenshot of what went wrong, a photo of a page). Nothing a client says about a file is
// believed: not its name, not its Content-Type. The bytes must open as a JPEG, PNG or WebP by their own signature, within
// the size and pixel limits below, and are then decoded and encoded afresh as a JPEG at most 1600 px on its longest side
// (ISupportPictureMaker). What is kept and handed out is only that new JPEG: no metadata (a phone's location included), no
// second format hidden in the file, nothing a browser could read as a page or a script. It is kept in the profile photos'
// R2 bucket (ISupportPictureStore) under a name with 128 random bits that never leaves the server, since that bucket is
// served publicly, and is handed out by the API alone: to the thread's own customer (their token or their visitor key) and
// to the admins. It goes with its message, its thread and its account (SupportPictureCleanupInterceptor).

/// <summary>The picture a message carries: its size, so the chat can hold its place before it loads.</summary>
public sealed record SupportPictureDto(int Width, int Height);

/// <summary>A picture made ready to keep: the server's own JPEG and its size.</summary>
public sealed record PreparedSupportPicture(byte[] Jpeg, int Width, int Height);

/// <summary>
/// Checks an uploaded picture and makes the JPEG that is kept. Implemented on Skia in Infrastructure; a few at a time, as
/// each decode can hold a large picture's pixels.
/// </summary>
public interface ISupportPictureMaker
{
    /// <returns><see cref="SupportErrors.PictureType"/> for anything that is not a JPEG, PNG or WebP that decodes as one still picture.</returns>
    Task<Result<PreparedSupportPicture>> MakeAsync(byte[] upload, CancellationToken ct);
}

/// <summary>
/// Where pictures are kept: the profile photos' R2 bucket, under <c>support/{folder}/{128 random bits}.jpg</c>. The names
/// never leave the server.
/// </summary>
public interface ISupportPictureStore
{
    /// <returns>The new picture's name; <see cref="SupportErrors.PictureUnavailable"/> when the store is off or unreachable.</returns>
    Task<Result<string>> SaveAsync(string folder, byte[] jpeg, CancellationToken ct);

    /// <returns><see cref="SupportErrors.PictureNotFound"/> when it is not there.</returns>
    Task<Result<byte[]>> ReadAsync(string key, CancellationToken ct);

    /// <summary>Best effort: a failure is logged, and the folder's own sweep still finds the file.</summary>
    Task DeleteAsync(IReadOnlyCollection<string> keys, CancellationToken ct);

    /// <summary>Every picture in <paramref name="folder"/>, the ones no message names any more included. Best effort.</summary>
    Task DeleteFolderAsync(string folder, CancellationToken ct);
}

public static class SupportPictureRules
{
    /// <summary>
    /// A thread's folder: its account's (<c>u/{id}</c>), so a closed account's pictures are found without its messages, or
    /// the visitor thread's own (<c>v/{id}</c>). An admin's picture goes in the customer's thread's folder.
    /// </summary>
    public static string FolderOf(SupportConversation conversation)
        => conversation.UserId is { } userId ? AccountFolder(userId) : $"v/{conversation.Id:N}";

    public static string AccountFolder(Guid userId) => $"u/{userId:N}";

    /// <summary>The largest upload read, in bytes. The apps send a picture already made smaller; a phone's photo as it is still fits.</summary>
    public const int MaxUploadBytes = 5 * 1024 * 1024;

    /// <summary>The kept JPEG's longest side: a screenshot stays readable, and a picture stays a few hundred kilobytes.</summary>
    public const int LongestSide = 1600;

    public const int JpegQuality = 82;

    /// <summary>
    /// The most pixels a picture's header may declare before a pixel is decoded (25 MP, about 100 MB once decoded): a few
    /// kilobytes of PNG can declare far more, and decoding it would hold four bytes for each.
    /// </summary>
    public const long MaxPixels = 25_000_000;

    /// <summary>Neither side may be longer than this, whatever the area (a 1×25,000,000 strip is no picture anyone took).</summary>
    public const int MaxSide = 12_000;

    /// <summary>Pictures one customer may send in a day; past it they are asked to describe it in words.</summary>
    public const int PerCustomerPerDay = 10;

    /// <summary>Pictures website visitors may send in a day, in all: a visitor is only a key their browser made up.</summary>
    public const int VisitorsPerDay = 100;

    /// <summary>What a picture is called where only words can go: a push, the console's list, an email, Claude's transcript.</summary>
    public const string Called = "Picture";

    /// <summary>The words of a message as one line: "[Picture] …" when it carries one, so a reader of words knows it is there.</summary>
    public static string Said(string body, bool hasPicture)
        => !hasPicture ? body : body.Length == 0 ? $"[{Called}]" : $"[{Called}] {body}";

    /// <summary>
    /// The upload's own signature: JPEG (FF D8 FF), PNG (its eight bytes) or WebP (RIFF….WEBP). Anything else is refused
    /// before a decoder sees it: HEIC, GIF, SVG, BMP, TIFF, a PDF, a page, a program.
    /// </summary>
    public static bool LooksLikeAllowedPicture(ReadOnlySpan<byte> bytes)
        => bytes.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF])
           || bytes.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A])
           || (bytes.Length >= 12 && bytes[..4].SequenceEqual("RIFF"u8) && bytes[8..12].SequenceEqual("WEBP"u8));
}

/// <summary>
/// The picture behind a message, for the thread's own customer (an account's token, or the visitor key that owns the thread);
/// <see cref="SupportErrors.PictureNotFound"/> for anyone else's, exactly as for one that does not exist.
/// </summary>
public sealed record GetSupportPictureQuery(Guid MessageId, string? VisitorKey) : IRequest<Result<byte[]>>;

public sealed class GetSupportPictureQueryHandler : IRequestHandler<GetSupportPictureQuery, Result<byte[]>>
{
    private readonly IApplicationDbContext _db;
    private readonly ICurrentUser _caller;
    private readonly ISupportPictureStore _store;

    public GetSupportPictureQueryHandler(IApplicationDbContext db, ICurrentUser caller, ISupportPictureStore store)
    {
        _db = db;
        _caller = caller;
        _store = store;
    }

    public async Task<Result<byte[]>> Handle(GetSupportPictureQuery request, CancellationToken ct)
    {
        var conversation = await SupportCaller.FindAsync(_db, _caller.UserId, request.VisitorKey, ct);
        if (conversation is null)
            return SupportErrors.PictureNotFound;
        var key = await _db.SupportMessages.AsNoTracking()
            .Where(m => m.Id == request.MessageId && m.ConversationId == conversation.Id)
            .Select(m => m.PictureKey)
            .FirstOrDefaultAsync(ct);
        return key is null ? SupportErrors.PictureNotFound : await _store.ReadAsync(key, ct);
    }
}

/// <summary>The picture behind any message, for the console (admins only, by the controller's policy).</summary>
public sealed record GetAdminSupportPictureQuery(Guid MessageId) : IRequest<Result<byte[]>>;

public sealed class GetAdminSupportPictureQueryHandler : IRequestHandler<GetAdminSupportPictureQuery, Result<byte[]>>
{
    private readonly IApplicationDbContext _db;
    private readonly ISupportPictureStore _store;

    public GetAdminSupportPictureQueryHandler(IApplicationDbContext db, ISupportPictureStore store)
    {
        _db = db;
        _store = store;
    }

    public async Task<Result<byte[]>> Handle(GetAdminSupportPictureQuery request, CancellationToken ct)
    {
        var key = await _db.SupportMessages.AsNoTracking()
            .Where(m => m.Id == request.MessageId).Select(m => m.PictureKey).FirstOrDefaultAsync(ct);
        return key is null ? SupportErrors.PictureNotFound : await _store.ReadAsync(key, ct);
    }
}
