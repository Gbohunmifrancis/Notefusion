using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Music;

/// <summary>
/// One account's songs and grooves left. Pro: <see cref="MusicSettings.ProSongsPerMonth"/> and
/// <see cref="MusicSettings.ProGroovesPerMonth"/> a UTC month, back on <see cref="ResetsAtUtc"/>. Free: one song and one groove, ever
/// (<paramref name="SongsPerMonth"/> and <paramref name="GroovesPerMonth"/> are 0, the try is <paramref name="TrialSong"/> and
/// <paramref name="TrialGroove"/>, still to be had while true), and <paramref name="ResetsAtUtc"/> null.
/// </summary>
public sealed record MusicBalance(
    int SongsLeft, int SongsPerMonth, int GroovesLeft, int GroovesPerMonth, bool TrialSong, bool TrialGroove, DateTime? ResetsAtUtc);

/// <summary>The refusals a request can meet beyond <see cref="MusicErrors"/>.</summary>
public static class MusicRefusals
{
    public static readonly Error ProOnly = Error.Forbidden(
        "MUSIC_PRO_ONLY", "Your free try is used. Writing more songs and grooves is part of Pro.");

    public static readonly Error MonthUsed = Error.Forbidden(
        "MUSIC_MONTH_USED", "You've used this month's songs and grooves. They come back on the 1st.");

    public static readonly Error DeviceRequired = Error.Validation(
        "MUSIC_DEVICE_REQUIRED", "Please update the app to use your free try.");

    public static readonly Error NotFound = Error.NotFound("MUSIC_NOT_FOUND", "We couldn't find that.");

    public static readonly Error GrooveNotFound = Error.NotFound("MUSIC_GROOVE_NOT_FOUND", "This sheet has no groove yet.");

    public static readonly Error DownloadOff = Error.Forbidden("MUSIC_DOWNLOAD_OFF", "This can be played in the app, not downloaded.");

    public static readonly Error GrooveLocked = Error.Forbidden(
        "MUSIC_GROOVE_LOCKED", "A groove goes with a sheet you can play. Unlock this sheet, or go Pro.");

    public static readonly Error GrooveMeter = Error.Validation(
        "MUSIC_GROOVE_METER", "Grooves are made for 4/4 and 3/4 sheets.");

    /// <summary>The code a refused request body has always answered with (the API's validation failures).</summary>
    public const string ValidationCode = "Validation.Failed";

    public static Error Invalid(string message) => Error.Validation(ValidationCode, message);
}

/// <summary>
/// The keys a request holds on the quota gate while the allowance is read and the row saved: the account's, and for a free account
/// its phone's and inbox's (a free account's one try is shared across them), and one for the day's count across all accounts. Music's
/// own, never the transcription's. A song and a groove take the same keys, so the two-in-flight count cannot be passed by one of each.
/// </summary>
public static class MusicGate
{
    public const string DayKey = "music-day";

    public static string UserKey(Guid userId) => $"music-user:{userId}";

    public static string? DeviceKey(string? fingerprint) => fingerprint is null ? null : $"music-device:{fingerprint}";

    public static string? MailboxKey(string? canonicalEmail) => canonicalEmail is null ? null : $"music-mailbox:{canonicalEmail}";
}

/// <summary>
/// Songs and grooves left, counted from the <c>MusicSong</c> and <c>MusicGroove</c> rows alone (as Notes' credits are counted from
/// turn rows), never joined to a sheet: a groove row outlives its sheet, so deleting the sheet gives nothing back. A row counts from
/// the moment it is asked, in flight included, and a <see cref="MusicStatus.Failed"/> one never does, so a song or groove that
/// fails at any stage costs nothing; the day cap and the two-in-flight limit bound what failures can spend.
/// </summary>
public static class MusicAllowance
{
    public static async Task<MusicBalance> ReadAsync(
        IApplicationDbContext db, IDateTimeProvider clock, MusicSettings settings, Guid userId, string? deviceFingerprint, bool isPro,
        CancellationToken ct)
    {
        var songs = db.MusicSongs.Where(s => s.Status != MusicStatus.Failed);
        var grooves = db.MusicGrooves.Where(g => g.Status != MusicStatus.Failed);

        if (isPro)
        {
            var now = clock.UtcNow;
            var month = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc);
            var next = month.AddMonths(1);
            var songsUsed = await songs.CountAsync(s => s.UserId == userId && s.CreatedAtUtc >= month && s.CreatedAtUtc < next, ct);
            var groovesUsed = await grooves.CountAsync(g => g.UserId == userId && g.CreatedAtUtc >= month && g.CreatedAtUtc < next, ct);
            return new MusicBalance(
                Math.Max(0, settings.ProSongsPerMonth - songsUsed), settings.ProSongsPerMonth,
                Math.Max(0, settings.ProGroovesPerMonth - groovesUsed), settings.ProGroovesPerMonth,
                TrialSong: false, TrialGroove: false, next);
        }

        // Free: any row ever on this account, any account on its inbox, or the phone under any account.
        var accounts = await TrialUsage.MailboxAccountsAsync(db, userId, ct);
        var songTried = deviceFingerprint is null
            ? await songs.AnyAsync(s => accounts.Contains(s.UserId), ct)
            : await songs.AnyAsync(s => accounts.Contains(s.UserId) || s.DeviceFingerprint == deviceFingerprint, ct);
        var grooveTried = deviceFingerprint is null
            ? await grooves.AnyAsync(g => accounts.Contains(g.UserId), ct)
            : await grooves.AnyAsync(g => accounts.Contains(g.UserId) || g.DeviceFingerprint == deviceFingerprint, ct);
        return new MusicBalance(
            songTried ? 0 : 1, 0, grooveTried ? 0 : 1, 0, TrialSong: !songTried, TrialGroove: !grooveTried, ResetsAtUtc: null);
    }

    /// <summary>
    /// Whether a new request may be taken now: <see cref="MusicErrors.Busy"/> while the account has
    /// <see cref="MusicSettings.InFlightPerAccount"/> songs and grooves unfinished, or the UTC day has had
    /// <see cref="MusicSettings.SongsPerDay"/> asked (failed ones too). Null when it may.
    /// </summary>
    public static async Task<Error?> BusyAsync(
        IApplicationDbContext db, IDateTimeProvider clock, MusicSettings settings, Guid userId, CancellationToken ct)
    {
        var inFlight =
            await db.MusicSongs.CountAsync(s => s.UserId == userId && s.Status != MusicStatus.Done && s.Status != MusicStatus.Failed, ct)
            + await db.MusicGrooves.CountAsync(g => g.UserId == userId && g.Status != MusicStatus.Done && g.Status != MusicStatus.Failed, ct);
        if (inFlight >= MusicSettings.InFlightPerAccount)
            return MusicErrors.Busy;

        if (settings.SongsPerDay > 0)
        {
            var day = clock.UtcNow.Date;
            var tomorrow = day.AddDays(1);
            var today = await db.MusicSongs.CountAsync(s => s.CreatedAtUtc >= day && s.CreatedAtUtc < tomorrow, ct)
                + await db.MusicGrooves.CountAsync(g => g.CreatedAtUtc >= day && g.CreatedAtUtc < tomorrow, ct);
            if (today >= settings.SongsPerDay)
                return MusicErrors.Busy;
        }
        return null;
    }
}
