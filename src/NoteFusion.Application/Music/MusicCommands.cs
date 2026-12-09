using System.Text.Json;
using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Transcriptions;
using NoteFusion.Core.Entities;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Music;

// Asking for a song or a groove. A request only writes a Queued row (which rings the music worker as it is saved): nothing here
// calls ElevenLabs or Claude. Both take the same lease and read the allowance again under it, so two requests sent together
// cannot both take a free account's one try.

/// <summary><c>POST /api/music/songs</c>: a song asked for. The new row's id.</summary>
public sealed record RequestSongCommand(SongRequestDto Request) : IRequest<Result<Guid>>;

/// <summary><c>POST /api/library/{id}/groove</c>: a groove asked for on the caller's own sheet. The new row's id.</summary>
public sealed record RequestGrooveCommand(Guid SheetId, string Feel, string? FeelText) : IRequest<Result<Guid>>;

/// <summary>What both requests share: the switch, the lease, the allowance and the limits.</summary>
internal static class MusicRequests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string Serialize(SongRequestDto request) => JsonSerializer.Serialize(request, Json);

    /// <summary>A stored request read back; null for one that no longer reads.</summary>
    public static SongRequestDto? Read(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<SongRequestDto>(json, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Off while the switch is off or ElevenLabs is not set up, for any caller: the same answer for the signed-in and the not.
    /// </summary>
    public static Error? OffFor(MusicSettings settings, IMusicGenerator generator)
        => settings.Enabled && generator.Ready ? null : MusicErrors.Off;

    /// <summary>
    /// Reads answer on the switch alone: with the key missing a person still plays what they already made, and only a new request
    /// (<see cref="OffFor"/>) needs ElevenLabs.
    /// </summary>
    public static Error? ReadOff(MusicSettings settings) => settings.Enabled ? null : MusicErrors.Off;

    /// <summary>
    /// Takes the lease, then checks the allowance (<paramref name="grooves"/> picks which count) and the limits. The caller saves its
    /// row before disposing the lease. <paramref name="pro"/> and <paramref name="fingerprint"/> are read once, so the lease and the
    /// count name the same phone.
    /// </summary>
    public static async Task<(IAsyncDisposable? Lease, Error? Refusal, bool Trial)> EnterAsync(
        IApplicationDbContext db, IDateTimeProvider clock, IQuotaGate gate, MusicSettings settings, Guid userId, string? fingerprint,
        bool grooves, CancellationToken ct)
    {
        var pro = (await ProStatus.ReadAsync(db, clock, userId, ct)).IsPro;
        // A free account's one try is counted per phone as well as per account and inbox: with no phone named only the inbox
        // could be, and every new account would bring its own.
        if (!pro && fingerprint is null)
            return (null, MusicRefusals.DeviceRequired, false);

        var mailbox = pro ? null : await TrialUsage.MailboxOfAsync(db, userId, ct);
        var lease = await gate.AcquireAllAsync(
            [MusicGate.DayKey, MusicGate.UserKey(userId), pro ? null : MusicGate.DeviceKey(fingerprint), MusicGate.MailboxKey(mailbox)], ct);
        try
        {
            var balance = await MusicAllowance.ReadAsync(db, clock, settings, userId, fingerprint, pro, ct);
            if ((grooves ? balance.GroovesLeft : balance.SongsLeft) <= 0)
                return await Refused(lease, pro ? MusicRefusals.MonthUsed : MusicRefusals.ProOnly);
            if (await MusicAllowance.BusyAsync(db, clock, settings, userId, ct) is { } busy)
                return await Refused(lease, busy);
            return (lease, null, !pro);
        }
        catch
        {
            await lease.DisposeAsync();
            throw;
        }
    }

    private static async Task<(IAsyncDisposable?, Error?, bool)> Refused(IAsyncDisposable lease, Error error)
    {
        await lease.DisposeAsync();
        return (null, error, false);
    }

    /// <summary>The text trimmed, or null when there is none.</summary>
    public static string? Trimmed(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}

public sealed class RequestSongCommandHandler(
    IApplicationDbContext db, ICurrentUser user, IDateTimeProvider clock, IDeviceFingerprint device, IQuotaGate gate,
    MusicSettings settings, IMusicGenerator generator)
    : IRequestHandler<RequestSongCommand, Result<Guid>>
{
    public async Task<Result<Guid>> Handle(RequestSongCommand command, CancellationToken ct)
    {
        if (MusicRequests.OffFor(settings, generator) is { } off)
            return off;
        if (user.UserId is not { } userId)
            return MusicRefusals.NotFound;
        if (Check(command.Request) is { } invalid)
            return invalid;

        var request = Tidy(command.Request);
        var fingerprint = device.Current;
        var (lease, refusal, trial) = await MusicRequests.EnterAsync(db, clock, gate, settings, userId, fingerprint, grooves: false, ct);
        if (lease is null)
            return refusal!;
        await using (lease)
        {
            var song = MusicSong.Queue(userId, MusicRequests.Serialize(request), fingerprint, clock.UtcNow, trial);
            db.MusicSongs.Add(song);
            await db.SaveChangesAsync(ct);
            return song.Id;
        }
    }

    /// <summary>The request's own rules, or null when it keeps them.</summary>
    private static Error? Check(SongRequestDto r)
    {
        // Words or an idea is enough; an idea, when given, keeps its length.
        var idea = r.Idea?.Trim() ?? "";
        if (idea.Length == 0 && MusicRequests.Trimmed(r.Words) is null)
            return MusicRefusals.Invalid("Describe the song.");
        if (idea.Length > 0 && idea.Length is < SongRequestDto.IdeaMin or > SongRequestDto.IdeaMax)
            return MusicRefusals.Invalid($"Describe the song in {SongRequestDto.IdeaMin} to {SongRequestDto.IdeaMax} characters.");
        if (r.Words is { Length: > SongRequestDto.WordsMax })
            return MusicRefusals.Invalid($"Words are at most {SongRequestDto.WordsMax:N0} characters.");
        if (MusicPresets.Languages.All(l => l.Id != r.Language))
            return MusicRefusals.Invalid("Pick English or Yoruba.");
        if (r.Style == MusicPresets.Custom)
        {
            var text = MusicRequests.Trimmed(r.StyleText);
            if (text is null)
                return MusicRefusals.Invalid("Say what style you want.");
            if (text.Length > SongRequestDto.StyleTextMax)
                return MusicRefusals.Invalid($"A style is at most {SongRequestDto.StyleTextMax} characters.");
        }
        else if (MusicPresets.Song(r.Style) is null)
            return MusicRefusals.Invalid("Pick one of the styles.");
        if (!SongRequestDto.Voices.Contains(r.Voice))
            return MusicRefusals.Invalid("Pick a female or a male voice.");
        if (!SongRequestDto.Paces.Contains(r.Pace))
            return MusicRefusals.Invalid("Pick slow, medium or lively.");
        if (!SongRequestDto.Lengths.Contains(r.Length))
            return MusicRefusals.Invalid("Pick a short or a full song.");
        if (!SongRequestDto.Meters.Contains(r.Meter))
            return MusicRefusals.Invalid("Songs are written in 4/4 or 3/4.");
        return null;
    }

    /// <summary>Trimmed, with a preset's own words never taken from the request.</summary>
    private static SongRequestDto Tidy(SongRequestDto r) => r with
    {
        Words = MusicRequests.Trimmed(r.Words),
        Idea = (r.Idea ?? "").Trim(),
        StyleText = r.Style == MusicPresets.Custom ? MusicRequests.Trimmed(r.StyleText) : null,
    };
}

/// <summary>
/// A groove on the caller's own saved sheet whose playback is open (<see cref="SongView"/>: Pro now, or the sheet unlocked, a written
/// song's, a credit's, a trial's) and whose meter is 4/4 or 3/4. Held to the same lease and refusals as a song, with the grooves'
/// own count. The sheet is read before the lease and its tempo and meter are kept on the row, so the worker never reads it to decide.
/// </summary>
public sealed class RequestGrooveCommandHandler(
    IApplicationDbContext db, ICurrentUser user, IDateTimeProvider clock, IDeviceFingerprint device, IQuotaGate gate,
    MusicSettings settings, IMusicGenerator generator)
    : IRequestHandler<RequestGrooveCommand, Result<Guid>>
{
    public async Task<Result<Guid>> Handle(RequestGrooveCommand command, CancellationToken ct)
    {
        if (MusicRequests.OffFor(settings, generator) is { } off)
            return off;
        if (user.UserId is not { } userId)
            return LibraryErrors.NotFound;

        var feelText = MusicRequests.Trimmed(command.FeelText);
        if (command.Feel == MusicPresets.Custom)
        {
            if (feelText is null)
                return MusicRefusals.Invalid("Say what feel you want.");
            if (feelText.Length > MusicGroove.FeelTextMaxLength)
                return MusicRefusals.Invalid($"A feel is at most {MusicGroove.FeelTextMaxLength} characters.");
        }
        else if (MusicPresets.Groove(command.Feel) is null)
            return MusicRefusals.Invalid("Pick one of the feels.");
        else
            feelText = null;

        // Anyone else's sheet is as missing as none.
        var sheet = await db.Transcriptions.AsNoTracking().FirstOrDefaultAsync(t => t.Id == command.SheetId && t.UserId == userId, ct);
        if (sheet is null)
            return LibraryErrors.NotFound;
        if (sheet.TimeSignature is not ("4/4" or "3/4"))
            return MusicRefusals.GrooveMeter;
        // Playback as the sheet's own screens read it: Pro plays every sheet; otherwise the sheet's access says.
        var pro = await ProStatus.IsProAsync(db, clock, userId, ct);
        if (!pro && !SongView.OfSheet(sheet, await SongView.OwnerAsync(db, clock, sheet, ct)).PlaybackOpen)
            return MusicRefusals.GrooveLocked;

        // One groove in the making a sheet: asked again (a dropped answer, a reload), the one on its way is the answer, and
        // nothing more is written or counted. Read before the lease (a busy account is not refused for it) and under it.
        if (await InFlightAsync(userId, sheet.Id, ct) is { } making)
            return making;

        var fingerprint = device.Current;
        var (lease, refusal, trial) = await MusicRequests.EnterAsync(db, clock, gate, settings, userId, fingerprint, grooves: true, ct);
        if (lease is null)
            return refusal!;
        await using (lease)
        {
            if (await InFlightAsync(userId, sheet.Id, ct) is { } raced)
                return raced;
            var groove = MusicGroove.Queue(
                userId, sheet.Id, command.Feel, feelText, sheet.TempoBpm, sheet.TimeSignature, fingerprint, clock.UtcNow, trial);
            db.MusicGrooves.Add(groove);
            await db.SaveChangesAsync(ct);
            return groove.Id;
        }
    }

    /// <summary>The id of the sheet's groove still being made (neither done nor failed), or null.</summary>
    private async Task<Guid?> InFlightAsync(Guid userId, Guid sheetId, CancellationToken ct)
    {
        var id = await db.MusicGrooves.AsNoTracking()
            .Where(g => g.UserId == userId && g.TranscriptionId == sheetId && g.Status != MusicStatus.Done && g.Status != MusicStatus.Failed)
            .OrderByDescending(g => g.CreatedAtUtc)
            .Select(g => g.Id)
            .FirstOrDefaultAsync(ct);
        return id == Guid.Empty ? null : id;
    }
}
