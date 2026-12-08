using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Admin.Advisor;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Practice;
using NoteFusion.Application.WhatsApp;
using NoteFusion.Core.Entities;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Me.Tips;

/// <summary>The tip notifications' settings (section <c>TipPushes</c>).</summary>
public sealed class TipPushSettings
{
    public bool Enabled { get; init; } = true;

    public int IntervalMinutes { get; init; } = 15;

    /// <summary>The most accounts one run reads and may push to.</summary>
    public int BatchSize { get; init; } = 100;
}

/// <summary>
/// When a tip may go to someone's phone as a notification, and which. The tip itself is <see cref="UserTipRules"/>'s,
/// the same one Home shows; these are the limits around sending it.
/// </summary>
public static class TipPushRules
{
    /// <summary>Sent only between these hours on the person's own clock (<c>users.TimeZone</c>, Lagos when unknown).</summary>
    public const int EarliestHour = 9;
    public const int LatestHour = 20;

    /// <summary>One a day: at least this long after the last one sent.</summary>
    public static readonly TimeSpan Gap = TimeSpan.FromHours(20);

    /// <summary>At most this many sent in any seven days.</summary>
    public const int PerWeek = 3;

    /// <summary>"No first take yet" goes a day after signing up, and not once the account is a week old.</summary>
    public static readonly TimeSpan FirstAfter = TimeSpan.FromHours(24);
    public const int FirstWithinDays = 7;

    /// <summary>"A sheet is waiting" goes once the sheet has waited this long, and at most once in <see cref="OpenEveryDays"/>.</summary>
    public static readonly TimeSpan WaitingAfter = TimeSpan.FromHours(20);
    public const int OpenEveryDays = 7;

    /// <summary>A habit is suggested to someone seen within this many days who joined at least <see cref="HabitAfterDays"/> ago, once in <see cref="HabitEveryDays"/>.</summary>
    public const int HabitSeenWithinDays = 14;
    public const int HabitAfterDays = 3;
    public const int HabitEveryDays = 14;

    /// <summary>WhatsApp is told once ever, to someone seen within this many days whose account no chat is linked to.</summary>
    public const int WhatsAppSeenWithinDays = 30;

    /// <summary>Not within this long of a founder's note or a practice reminder: one voice at a time.</summary>
    public static readonly TimeSpan AfterOutreach = TimeSpan.FromDays(2);
    public static readonly TimeSpan AfterReminder = TimeSpan.FromHours(3);

    /// <summary>The phone's Android channel for them (mobile <c>lib/tipChannel</c>), so they can be muted apart from the rest.</summary>
    public const string Channel = "tips";

    /// <summary>
    /// What kind of moment a tip's key is, or null for one that is never pushed (a failed take has its own notification).
    /// The month's free take (pay per song, <c>month:</c>) is the week's moment, so phones read the same kind.
    /// </summary>
    public static string? KindOf(string key)
        => key == "first" ? TipPush.First
            : key == UserTipRules.WhatsAppKey ? TipPush.WhatsApp
            : key.StartsWith("open:", StringComparison.Ordinal) ? TipPush.Open
            : key.StartsWith("week:", StringComparison.Ordinal) || key.StartsWith("month:", StringComparison.Ordinal) ? TipPush.Week
            : key.StartsWith("practise:", StringComparison.Ordinal) || key.StartsWith("parts:", StringComparison.Ordinal)
              || key.StartsWith("share:", StringComparison.Ordinal) ? TipPush.Habit
            : null;

    /// <summary>Whether <paramref name="localNow"/> is inside the hours a tip may arrive.</summary>
    public static bool GoodHour(DateTime localNow) => localNow.Hour >= EarliestHour && localNow.Hour < LatestHour;

    /// <summary>
    /// The tip to push to someone who came up for <paramref name="cameUpFor"/>, or null. Of the tips Home would show, the
    /// first that is a moment worth a notification, was not pushed before, and keeps to its own pace: "no first take",
    /// "a sheet is waiting" and WhatsApp only to someone who came up for exactly that (they carry a wait, or a phone that
    /// can open it, the tip itself does not), a practice suggestion never to someone who already gets practice reminders.
    /// </summary>
    /// <param name="already">The account's tip rows of the last weeks: (kind, key, when).</param>
    public static UserTipDto? Pick(
        TipFacts facts, IReadOnlyDictionary<string, double>? comesBack, string cameUpFor,
        IReadOnlyCollection<(string Kind, string Key, DateTime AtUtc)> already, bool getsPracticeReminders)
    {
        foreach (var tip in UserTipRules.Candidates(facts, comesBack))
        {
            var kind = KindOf(tip.Key);
            if (kind is null || already.Any(a => a.Key == tip.Key))
                continue;
            if (kind is TipPush.First or TipPush.Open or TipPush.WhatsApp && kind != cameUpFor)
                continue;
            if (kind == TipPush.Open && already.Any(a => a.Kind == TipPush.Open && facts.Now - a.AtUtc < TimeSpan.FromDays(OpenEveryDays)))
                continue;
            if (kind == TipPush.Habit)
            {
                if (already.Any(a => a.Kind == TipPush.Habit && facts.Now - a.AtUtc < TimeSpan.FromDays(HabitEveryDays)))
                    continue;
                if (getsPracticeReminders && tip.Key.StartsWith("practise:", StringComparison.Ordinal))
                    continue;
            }
            return tip;
        }
        return null;
    }

    /// <summary>
    /// The notification: the tip's own words; a tap opens where its action goes (<c>screen</c> is the phone's allow-list,
    /// <c>jobId</c> the waiting sheet's own result, <c>url</c> WhatsApp's chat for the "WhatsApp" screen, which only code
    /// that said <see cref="DeviceToken.TipWhatsApp"/> knows). Held for an offline phone only until the evening ends.
    /// </summary>
    public static PushMessage Message(UserTipDto tip, string kind, string? sheetJobId, DateTime localNow)
    {
        var data = new Dictionary<string, string> { ["tip"] = kind };
        if (tip.Target == "sheet" && sheetJobId is not null)
            data["jobId"] = sheetJobId;
        else if (tip.Target == UserTipTargets.WhatsApp && tip.Url is not null)
        {
            data["screen"] = "WhatsApp";
            data["url"] = tip.Url;
        }
        else
            data["screen"] = tip.Target switch { "practice" => "Practice", "library" or "sheet" => "Library", _ => "Record" };
        var untilEvening = localNow.Date.AddHours(LatestHour + 1) - localNow;
        return new PushMessage(tip.Title, tip.Body, data, Sound: "default", ChannelId: Channel,
            TimeToLiveSeconds: (int)Math.Clamp(untilEvening.TotalSeconds, 600, 4 * 3600));
    }
}

/// <summary>What one run did.</summary>
public sealed record TipPushRun(int Looked, int Sent)
{
    public static readonly TipPushRun Nothing = new(0, 0);
}

/// <summary>
/// One run (<c>TipPushWorker</c>, every 15 minutes): finds the accounts a tip is worth notifying now (a first take not
/// made, a sheet waiting, the week's free one back (the month's free take under pay per song), WhatsApp not yet linked, a habit not begun), reads each one's tip
/// with the rules Home uses, and sends it to their phones within the limits. Only phones whose app code said it takes
/// them (<see cref="DeviceToken.TipPushes"/>; the WhatsApp tip only those that also open it,
/// <see cref="DeviceToken.TipWhatsApp"/>), never to an account with "Tips for you" off.
/// </summary>
public sealed record SendTipPushesCommand : IRequest<Result<TipPushRun>>;

public sealed class SendTipPushesCommandHandler : IRequestHandler<SendTipPushesCommand, Result<TipPushRun>>
{
    /// <summary>Each kind's query brings up to this many, before the hour and the batch cut them down.</summary>
    private const int Fetched = 300;

    private readonly IApplicationDbContext _db;
    private readonly IDateTimeProvider _clock;
    private readonly IPushSender _push;
    private readonly TipPushSettings _settings;
    private readonly AdvisorDriversCache _drivers;
    private readonly WhatsAppSettings _whatsApp;
    private readonly ILogger<SendTipPushesCommandHandler> _logger;
    private readonly bool _payPerSong;

    public SendTipPushesCommandHandler(
        IApplicationDbContext db, IDateTimeProvider clock, IPushSender push, TipPushSettings settings, AdvisorDriversCache drivers,
        WhatsAppSettings whatsApp, ILogger<SendTipPushesCommandHandler> logger, PricingSettings? pricing = null)
    {
        _payPerSong = (pricing ?? new PricingSettings()).PayPerSong;
        _db = db;
        _clock = clock;
        _push = push;
        _settings = settings;
        _drivers = drivers;
        _whatsApp = whatsApp;
        _logger = logger;
    }

    private sealed record Candidate(Guid Id, string? TimeZone, string? Country, bool HasTrack, string Kind);

    public async Task<Result<TipPushRun>> Handle(SendTipPushesCommand request, CancellationToken ct)
    {
        if (!_settings.Enabled)
            return TipPushRun.Nothing;
        var now = _clock.UtcNow;
        var batch = (await CandidatesAsync(now, ct))
            .Where(c => TipPushRules.GoodHour(Local(now, c.TimeZone)))
            .DistinctBy(c => c.Id)
            .Take(Math.Max(1, _settings.BatchSize))
            .ToList();
        if (batch.Count == 0)
            return TipPushRun.Nothing;

        var sure = UserTipRules.SureOf(_drivers.Get(now));
        var sent = 0;
        foreach (var c in batch)
        {
            // The WhatsApp tip is read only for someone who came up for it: their phone said it opens it.
            var chat = c.Kind == TipPush.WhatsApp && _whatsApp.Ready ? _whatsApp.ChatUrl : null;
            var facts = await UserTipFacts.ReadAsync(_db, _clock, c.Id, c.Country, device: null, ct, chat, _payPerSong);
            var since = now.AddDays(-40);
            var already = (await _db.TipPushes.AsNoTracking().Where(p => p.UserId == c.Id && p.CreatedAtUtc > since)
                    .Select(p => new { p.Kind, p.Key, p.CreatedAtUtc }).ToListAsync(ct))
                .Select(p => (p.Kind, p.Key, p.CreatedAtUtc)).ToList();
            var tip = TipPushRules.Pick(facts, sure, c.Kind, already, c.HasTrack);
            if (tip is null)
            {
                // Nothing to say after all (Pro has no free week, every habit is begun): an unsent row of the kind they
                // came up for keeps them out of that kind's query for as long as a sent one would, so the same account
                // is not read again every fifteen minutes.
                await ClaimAsync(TipPush.Claim(c.Id, c.Kind, $"checked-{c.Kind}:{now:yyyyMMdd}", now), ct);
                continue;
            }

            var kind = TipPushRules.KindOf(tip.Key)!;
            var claim = TipPush.Claim(c.Id, kind, tip.Key, now);
            if (!await ClaimAsync(claim, ct))
                continue;
            var whatsApp = kind == TipPush.WhatsApp;
            var tokens = await _db.DeviceTokens.Where(t => t.UserId == c.Id && t.TipPushes && (!whatsApp || t.TipWhatsApp))
                .Select(t => t.Token).ToListAsync(ct);
            var jobId = tip.SheetId is { } sheet
                ? await _db.Transcriptions.Where(t => t.Id == sheet && t.UserId == c.Id).Select(t => t.SourceJobId).FirstOrDefaultAsync(ct)
                : null;
            var delivery = tokens.Count == 0
                ? new PushDelivery(0, 0, "No phone takes tips.")
                : await _push.SendToDevicesAsync(tokens, TipPushRules.Message(tip, kind, jobId, Local(now, c.TimeZone)), ct);
            if (delivery.NotAttempted)
            {
                // The push service is refusing everything: the claim is handed back, and the run stops for now.
                _db.TipPushes.Remove(claim);
                await _db.SaveChangesAsync(ct);
                _logger.LogWarning("Tip pushes stopped for this run: the push service is not taking sends.");
                break;
            }
            if (delivery.Delivered)
            {
                claim.MarkSent(tokens.Count, now);
                sent++;
            }
            else
                claim.MarkNotSent(tokens.Count, delivery.Error);
            await _db.SaveChangesAsync(ct);
        }
        return new TipPushRun(batch.Count, sent);
    }

    /// <summary>Writes the claim; false when another run already holds this account's tip of that key.</summary>
    private async Task<bool> ClaimAsync(TipPush claim, CancellationToken ct)
    {
        _db.TipPushes.Add(claim);
        try
        {
            await _db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException)
        {
            _db.TipPushes.Remove(claim);
            return false;
        }
    }

    /// <summary>
    /// Who is worth reading now, the urgent first: each kind's own query, all of them only accounts that take tips, have a
    /// phone that does, are under the limits, and were not just written to by something else.
    /// </summary>
    private async Task<List<Candidate>> CandidatesAsync(DateTime now, CancellationToken ct)
    {
        var gapSince = now - TipPushRules.Gap;
        var weekSince = now.AddDays(-7);
        var outreachSince = now - TipPushRules.AfterOutreach;
        var reminderSince = now - TipPushRules.AfterReminder;
        var able = _db.Users.AsNoTracking().Where(u => u.IsActive && !u.TipsOff
            && _db.DeviceTokens.Any(d => d.UserId == u.Id && d.TipPushes)
            && !_db.TipPushes.Any(p => p.UserId == u.Id && p.SentAtUtc != null && p.SentAtUtc > gapSince)
            && _db.TipPushes.Count(p => p.UserId == u.Id && p.SentAtUtc != null && p.SentAtUtc > weekSince) < TipPushRules.PerWeek
            && !_db.OutreachMessages.Any(o => o.UserId == u.Id && o.SentAtUtc != null && o.SentAtUtc > outreachSince)
            && !_db.PracticeReminders.Any(r => r.UserId == u.Id && r.SentAtUtc != null && r.SentAtUtc > reminderSince));

        var firstBefore = now - TipPushRules.FirstAfter;
        var firstAfter = now.AddDays(-TipPushRules.FirstWithinDays);
        var first = await able
            .Where(u => u.CreatedAt <= firstBefore && u.CreatedAt > firstAfter
                        && !_db.TranscriptionJobs.Any(j => j.UserId == u.Id)
                        && !_db.TipPushes.Any(p => p.UserId == u.Id && p.Kind == TipPush.First))
            .OrderBy(u => u.CreatedAt).Take(Fetched)
            .Select(u => new Candidate(u.Id, u.TimeZone, u.Country, u.PracticeTrack != null, TipPush.First)).ToListAsync(ct);

        var waitedSince = now.AddDays(-UserTipRules.WaitingDays);
        var waitedBefore = now - TipPushRules.WaitingAfter;
        var openSince = now.AddDays(-TipPushRules.OpenEveryDays);
        var open = await able
            .Where(u => _db.Transcriptions.Any(t => t.UserId == u.Id && t.SavedAutomatically && t.OpenedAtUtc == null
                                                    && t.CreatedAtUtc > waitedSince && t.CreatedAtUtc <= waitedBefore)
                        && !_db.TipPushes.Any(p => p.UserId == u.Id && p.Kind == TipPush.Open && p.CreatedAtUtc > openSince))
            .Take(Fetched)
            .Select(u => new Candidate(u.Id, u.TimeZone, u.Country, u.PracticeTrack != null, TipPush.Open)).ToListAsync(ct);

        // Pay per song: the month's free take comes back on the 1st, so the moment is the month's.
        var weekStart = _payPerSong ? FreeTier.MonthStart(now) : FreeTier.WeekStart(now);
        var usedSince = now.AddDays(-UserTipRules.WeekWithinDays);
        var week = await able
            .Where(u => _db.TranscriptionJobs.Any(j => j.UserId == u.Id && j.ResultJson != null && j.CreatedAtUtc > usedSince)
                        && !_db.TranscriptionJobs.Any(j => j.UserId == u.Id && j.CreatedAtUtc >= weekStart)
                        && !_db.TipPushes.Any(p => p.UserId == u.Id && p.Kind == TipPush.Week && p.CreatedAtUtc >= weekStart))
            .Take(Fetched)
            .Select(u => new Candidate(u.Id, u.TimeZone, u.Country, u.PracticeTrack != null, TipPush.Week)).ToListAsync(ct);

        var chatSeenSince = now.AddDays(-TipPushRules.WhatsAppSeenWithinDays);
        List<Candidate> whatsApp = !_whatsApp.Ready
            ? []
            : await able
                .Where(u => u.LastSeenAtUtc != null && u.LastSeenAtUtc > chatSeenSince
                            && _db.DeviceTokens.Any(d => d.UserId == u.Id && d.TipPushes && d.TipWhatsApp)
                            && _db.TranscriptionJobs.Any(j => j.UserId == u.Id && j.ResultJson != null)
                            && !_db.WhatsAppContacts.Any(w => w.UserId == u.Id)
                            && !_db.TipPushes.Any(p => p.UserId == u.Id && p.Kind == TipPush.WhatsApp))
                .OrderByDescending(u => u.LastSeenAtUtc).Take(Fetched)
                .Select(u => new Candidate(u.Id, u.TimeZone, u.Country, u.PracticeTrack != null, TipPush.WhatsApp)).ToListAsync(ct);

        var seenSince = now.AddDays(-TipPushRules.HabitSeenWithinDays);
        var joinedBefore = now.AddDays(-TipPushRules.HabitAfterDays);
        var habitSince = now.AddDays(-TipPushRules.HabitEveryDays);
        var habit = await able
            .Where(u => u.CreatedAt <= joinedBefore && u.LastSeenAtUtc != null && u.LastSeenAtUtc > seenSince
                        && _db.TranscriptionJobs.Any(j => j.UserId == u.Id && j.ResultJson != null)
                        && !_db.TipPushes.Any(p => p.UserId == u.Id && p.Kind == TipPush.Habit && p.CreatedAtUtc > habitSince))
            .OrderByDescending(u => u.LastSeenAtUtc).Take(Fetched)
            .Select(u => new Candidate(u.Id, u.TimeZone, u.Country, u.PracticeTrack != null, TipPush.Habit)).ToListAsync(ct);

        return [.. first, .. open, .. week, .. whatsApp, .. habit];
    }

    private static DateTime Local(DateTime utcNow, string? timeZone)
        => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utcNow, DateTimeKind.Utc), PracticeTime.Resolve(timeZone));
}
