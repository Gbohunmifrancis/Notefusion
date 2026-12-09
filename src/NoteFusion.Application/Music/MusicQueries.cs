using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Transcriptions;
using NoteFusion.Core.Entities;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Music;

// Write a song's and Practice grooves' reads. Every one but the home answers MUSIC_OFF while the switch is off (the key's absence does not lock a person out), and each reads only what the caller owns: anything else is as missing as nothing.

/// <summary>A recording or groove's file, and whether it was asked for as a download.</summary>
public sealed record MusicAudio(byte[] Mp3, bool Download);

/// <summary><c>GET /api/music</c>, anonymous: whether it is on, what is offered and, for a signed-in caller, their allowance.</summary>
public sealed record GetMusicHomeQuery : IRequest<Result<MusicHomeDto>>;

public sealed class GetMusicHomeQueryHandler(
    IApplicationDbContext db, ICurrentUser user, IDateTimeProvider clock, IDeviceFingerprint device, MusicSettings settings,
    IMusicGenerator generator)
    : IRequestHandler<GetMusicHomeQuery, Result<MusicHomeDto>>
{
    public async Task<Result<MusicHomeDto>> Handle(GetMusicHomeQuery request, CancellationToken ct)
    {
        // Open only while a request could be taken (the switch on and ElevenLabs set up), so the clients say Coming soon
        // rather than show a form Send would refuse; what was made still plays through the read routes (ReadOff).
        var enabled = MusicRequests.OffFor(settings, generator) is null;
        var pro = false;
        MusicBalance? balance = null;
        if (enabled && user.UserId is { } userId)
        {
            pro = await ProStatus.IsProAsync(db, clock, userId, ct);
            balance = await MusicAllowance.ReadAsync(db, clock, settings, userId, device.Current, pro, ct);
        }

        return new MusicHomeDto(
            enabled,
            user.IsAuthenticated,
            pro,
            balance?.SongsLeft,
            settings.ProSongsPerMonth,
            balance?.GroovesLeft,
            settings.ProGroovesPerMonth,
            balance?.TrialSong,
            balance?.TrialGroove,
            balance?.ResetsAtUtc,
            [.. MusicPresets.SongStyles.Select(p => new MusicOptionDto(p.Id, p.Name))],
            [.. MusicPresets.GrooveFeels.Select(p => new MusicOptionDto(p.Id, p.Name))],
            [.. MusicPresets.Languages.Select(l => new MusicOptionDto(l.Id, l.Name))],
            settings.AllowDownload);
    }
}

/// <summary><c>GET /api/music/songs/{id}</c>: one of the caller's songs.</summary>
public sealed record GetMusicSongQuery(Guid Id) : IRequest<Result<MusicSongDto>>;

public sealed class GetMusicSongQueryHandler(
    IApplicationDbContext db, ICurrentUser user, MusicSettings settings)
    : IRequestHandler<GetMusicSongQuery, Result<MusicSongDto>>
{
    public async Task<Result<MusicSongDto>> Handle(GetMusicSongQuery request, CancellationToken ct)
    {
        if (MusicRequests.ReadOff(settings) is { } off)
            return off;
        if (user.UserId is not { } userId)
            return MusicRefusals.NotFound;
        var song = await db.MusicSongs.AsNoTracking().FirstOrDefaultAsync(s => s.Id == request.Id && s.UserId == userId, ct);
        return song is null ? MusicRefusals.NotFound : MusicSongDto.Of(song);
    }
}

/// <summary><c>GET /api/music/grooves/{id}</c>: one of the caller's grooves, while it is made and after.</summary>
public sealed record GetMusicGrooveQuery(Guid Id) : IRequest<Result<MusicGrooveDto>>;

public sealed class GetMusicGrooveQueryHandler(
    IApplicationDbContext db, ICurrentUser user, MusicSettings settings)
    : IRequestHandler<GetMusicGrooveQuery, Result<MusicGrooveDto>>
{
    public async Task<Result<MusicGrooveDto>> Handle(GetMusicGrooveQuery request, CancellationToken ct)
    {
        if (MusicRequests.ReadOff(settings) is { } off)
            return off;
        if (user.UserId is not { } userId)
            return MusicRefusals.NotFound;
        var groove = await db.MusicGrooves.AsNoTracking().FirstOrDefaultAsync(g => g.Id == request.Id && g.UserId == userId, ct);
        return groove is null ? MusicRefusals.NotFound : MusicGrooveDto.Of(groove);
    }
}

/// <summary><c>GET /api/music/songs</c>: the caller's last 30 songs, newest first.</summary>
public sealed record ListMusicSongsQuery : IRequest<Result<IReadOnlyList<MusicSongDto>>>
{
    public const int Listed = 30;
}

public sealed class ListMusicSongsQueryHandler(
    IApplicationDbContext db, ICurrentUser user, MusicSettings settings)
    : IRequestHandler<ListMusicSongsQuery, Result<IReadOnlyList<MusicSongDto>>>
{
    public async Task<Result<IReadOnlyList<MusicSongDto>>> Handle(ListMusicSongsQuery request, CancellationToken ct)
    {
        if (MusicRequests.ReadOff(settings) is { } off)
            return off;
        if (user.UserId is not { } userId)
            return MusicRefusals.NotFound;
        var songs = await db.MusicSongs.AsNoTracking()
            .Where(s => s.UserId == userId)
            .OrderByDescending(s => s.CreatedAtUtc)
            .Take(ListMusicSongsQuery.Listed)
            .ToListAsync(ct);
        return Result.Success<IReadOnlyList<MusicSongDto>>([.. songs.Select(MusicSongDto.Of)]);
    }
}

/// <summary>
/// <c>GET /api/music/songs/{id}/audio</c>: the written song's recording for its owner, to play in the app.
/// <paramref name="Download"/> (<c>?download=1</c>) is refused unless <see cref="MusicSettings.AllowDownload"/>.
/// </summary>
public sealed record GetMusicAudioQuery(Guid Id, bool Download) : IRequest<Result<MusicAudio>>;

public sealed class GetMusicAudioQueryHandler(
    IApplicationDbContext db, ICurrentUser user, IBackingStorage storage, MusicSettings settings)
    : IRequestHandler<GetMusicAudioQuery, Result<MusicAudio>>
{
    public async Task<Result<MusicAudio>> Handle(GetMusicAudioQuery request, CancellationToken ct)
    {
        if (MusicRequests.ReadOff(settings) is { } off)
            return off;
        if (user.UserId is not { } userId)
            return MusicRefusals.NotFound;
        if (request.Download && !settings.AllowDownload)
            return MusicRefusals.DownloadOff;
        var key = await db.MusicSongs.AsNoTracking()
            .Where(s => s.Id == request.Id && s.UserId == userId)
            .Select(s => s.AudioKey)
            .FirstOrDefaultAsync(ct);
        if (key is null)
            return MusicRefusals.NotFound;
        var mp3 = await storage.ReadAsync(key, ct);
        return mp3.IsFailure ? MusicRefusals.NotFound : new MusicAudio(mp3.Value, request.Download);
    }
}

/// <summary>
/// <c>GET /api/library/{id}/groove</c>: the practice groove kept with the caller's own sheet, to play in the app; the same download
/// rule as a song's recording.
/// </summary>
public sealed record GetSheetGrooveQuery(Guid Id, bool Download) : IRequest<Result<MusicAudio>>;

public sealed class GetSheetGrooveQueryHandler(
    IApplicationDbContext db, ICurrentUser user, IDateTimeProvider clock, IBackingStorage storage, MusicSettings settings)
    : IRequestHandler<GetSheetGrooveQuery, Result<MusicAudio>>
{
    public async Task<Result<MusicAudio>> Handle(GetSheetGrooveQuery request, CancellationToken ct)
    {
        if (MusicRequests.ReadOff(settings) is { } off)
            return off;
        if (user.UserId is not { } userId)
            return LibraryErrors.NotFound;
        if (request.Download && !settings.AllowDownload)
            return MusicRefusals.DownloadOff;
        var sheet = await db.Transcriptions.AsNoTracking().FirstOrDefaultAsync(t => t.Id == request.Id && t.UserId == userId, ct);
        if (sheet?.GrooveKey is not { } key)
            return MusicRefusals.GrooveNotFound;
        // Kept playing only while the sheet's playback is open (the rule a request is held to): a lapsed member's locked sheet is not.
        if (!await ProStatus.IsProAsync(db, clock, userId, ct)
            && !SongView.OfSheet(sheet, await SongView.OwnerAsync(db, clock, sheet, ct)).PlaybackOpen)
            return MusicRefusals.GrooveLocked;
        var mp3 = await storage.ReadAsync(key, ct);
        return mp3.IsFailure ? MusicRefusals.GrooveNotFound : new MusicAudio(mp3.Value, request.Download);
    }
}
