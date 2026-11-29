using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Preview;
using NoteFusion.Core.Entities;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.WhatsApp;

/// <summary>
/// What keeps WhatsApp from being a way round a plan's allowance. The allowance itself is the app's: a transcription is
/// sent with the same commands as a client's, under the same quota gate and charge rules, counted on the device
/// "whatsapp:" + the contact's Meta id (<see cref="ProcessWhatsAppInboxCommandHandler.DeviceOf"/>) whatever account the
/// number is linked to, so moving a number between accounts never brings back a trial, the week's free one or the link
/// preview. A WhatsApp submit has no network address (no request is in flight), so the address rules
/// (<c>FreeTrial.PerAddress</c>, <see cref="PreviewLimits.PerAddressPerDay"/>, <see cref="PreviewLimits.MaxInFlightPerAddress"/>)
/// do not apply to it; these WhatsApp rules stand in for them, each read off rows already kept:
/// <list type="bullet">
/// <item>one transcription running per contact at a time (<see cref="StillWritingAsync"/>);</item>
/// <item>unlinked numbers' previews: <see cref="WhatsAppSettings.PreviewsPerDay"/> a rolling day and
/// <see cref="PreviewsInFlight"/> at once, all numbers together (<see cref="PreviewsBusyAsync"/>);</item>
/// <item>at most <see cref="WhatsAppSettings.MaxNumbersPerAccount"/> numbers linked to an account (at 1, a new one replaces
/// the old: <see cref="WhatsAppLinks"/>), and a number moving
/// to one other account at most within <see cref="WhatsAppSettings.RelinkCooldownDays"/> (<see cref="LinkRefusalAsync"/>);</item>
/// <item>part tracks, playbacks and chat replies counted across every number linked to the account as well as per number.</item>
/// </list>
/// Every refusal is a plain line in the chat, nothing is charged, and its code is kept on the message row (never a word
/// of it) for the console's WhatsApp page.
/// </summary>
public static class WhatsAppLimits
{
    /// <summary>A second recording, page or link while the contact's last one is still being written out.</summary>
    public const string StillWritingCode = "WA_STILL_WRITING";

    /// <summary>An unlinked number's preview refused because WhatsApp's previews are spent for the day or busy.</summary>
    public const string PreviewsBusyCode = "WA_PREVIEWS_BUSY";

    /// <summary>A part track refused by the account's day, its numbers together.</summary>
    public const string PartTracksAccountCode = "PART_TRACKS_ACCOUNT_DAY_USED";

    /// <summary>A part track refused by the number's own day.</summary>
    public const string PartTracksContactCode = "PART_TRACKS_DAY_USED";

    /// <summary>A playback refused by the account's day, its numbers together (<see cref="WhatsAppSettings.PlaybacksPerDay"/>).</summary>
    public const string PlaybacksAccountCode = "PLAYBACKS_ACCOUNT_DAY_USED";

    /// <summary>A playback refused by the number's own day.</summary>
    public const string PlaybacksContactCode = "PLAYBACKS_DAY_USED";

    /// <summary>The outgoing row's kind when a link from the chat was refused on the website.</summary>
    public const string LinkRefusedKind = "link_refused";

    /// <summary>Unlinked numbers' previews waiting or running at once: half the website's visitors' places, so a stack of numbers never fills them.</summary>
    public const int PreviewsInFlight = PreviewLimits.MaxInFlight / 2;

    /// <summary>Whether the contact has a transcription still being written out (a waiting row not yet given up).</summary>
    public static Task<bool> StillWritingAsync(IApplicationDbContext db, WhatsAppContact contact, Guid exceptRowId, DateTime utcNow, CancellationToken ct)
    {
        var since = utcNow - FollowWhatsAppJobsCommandHandler.GiveUpAfter;
        return db.WhatsAppMessages.AnyAsync(
            m => m.ContactId == contact.Id && m.Id != exceptRowId && m.Direction == WhatsAppDirection.In
                 && m.Status == WhatsAppMessageStatus.Waiting && m.JobId != null && m.CreatedAtUtc >= since, ct);
    }

    /// <summary>Whether WhatsApp's previews for unlinked numbers are spent for the rolling day, or as many are running as may.</summary>
    public static async Task<bool> PreviewsBusyAsync(IApplicationDbContext db, WhatsAppSettings settings, DateTime utcNow, CancellationToken ct)
    {
        var perDay = Math.Max(0, settings.PreviewsPerDay);
        if (perDay == 0)
            return true;
        var dayAgo = utcNow.AddDays(-1);
        var previews = db.WhatsAppMessages.Where(
            m => m.Direction == WhatsAppDirection.In && m.IsPreview && m.JobId != null && m.CreatedAtUtc >= dayAgo);
        if (await previews.CountAsync(ct) >= perDay)
            return true;
        var inFlightSince = utcNow - PreviewLimits.InFlightFor;
        return await previews.CountAsync(m => m.Status == WhatsAppMessageStatus.Waiting && m.CreatedAtUtc >= inFlightSince, ct)
               >= PreviewsInFlight;
    }

    /// <summary>
    /// Whether the number has sent <see cref="WhatsAppSettings.SendsPerMinute"/> messages in the last minute, everyone's
    /// together: the inbox, the sheets and the reminders then wait for the next run (nothing is dropped), so a flood never
    /// pushes our number past Meta's throughput or into a quality flag. Security codes are not held by it.
    /// </summary>
    public static async Task<bool> OutboundBusyAsync(IApplicationDbContext db, WhatsAppSettings settings, DateTime utcNow, CancellationToken ct)
    {
        if (settings.SendsPerMinute <= 0)
            return false;
        var since = utcNow.AddMinutes(-1);
        return await db.WhatsAppMessages.CountAsync(
                   m => m.Status == WhatsAppMessageStatus.Replied && m.Direction == WhatsAppDirection.Out && m.CreatedAtUtc >= since, ct)
               >= settings.SendsPerMinute;
    }

    /// <summary>The contacts linked to <paramref name="userId"/>: what the account's caps add up.</summary>
    public static IQueryable<Guid> ContactsOf(IApplicationDbContext db, Guid userId)
        => db.WhatsAppContacts.Where(c => c.UserId == userId).Select(c => c.Id);

    /// <summary>
    /// Why <paramref name="contact"/> may not be linked to <paramref name="userId"/>, or null when it may: the account has
    /// its numbers already (only when more than one is allowed; at one the new number replaces the old), or the number has worked for two other accounts within the cooldown (its first move is free).
    /// A contact already linked to the account is never refused.
    /// </summary>
    public static async Task<Error?> LinkRefusalAsync(
        IApplicationDbContext db, WhatsAppSettings settings, WhatsAppContact contact, Guid userId, DateTime utcNow, CancellationToken ct)
    {
        if (contact.UserId == userId)
            return null;

        // One number an account (the default): the new number takes the old one's place (WhatsAppLinks.LinkAsync).
        if (!WhatsAppLinks.Replaces(settings))
        {
            var max = Math.Max(1, settings.MaxNumbersPerAccount);
            var others = await db.WhatsAppContacts.CountAsync(c => c.UserId == userId && c.Id != contact.Id, ct);
            if (others >= max)
                return WhatsAppErrors.LinkTooMany(max);
        }

        if (settings.RelinkCooldownDays > 0)
        {
            var since = utcNow.AddDays(-settings.RelinkCooldownDays);
            var jobIds = db.WhatsAppMessages
                .Where(m => m.ContactId == contact.Id && m.Direction == WhatsAppDirection.In && !m.IsPreview
                            && m.JobId != null && m.CreatedAtUtc >= since)
                .Select(m => m.JobId!);
            var accounts = await db.TranscriptionJobs
                .Where(j => jobIds.Contains(j.JobId) && j.UserId != userId)
                .Select(j => j.UserId)
                .Distinct()
                .CountAsync(ct);
            if (accounts >= 2)
                return WhatsAppErrors.RelinkTooSoon(settings.RelinkCooldownDays);
        }
        return null;
    }
}
