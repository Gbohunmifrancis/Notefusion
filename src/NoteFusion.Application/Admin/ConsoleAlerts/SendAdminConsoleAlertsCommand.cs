using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Admin.Attention;
using NoteFusion.Application.Admin.PaymentAlerts;
using NoteFusion.Application.Assistant;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Entities.Billing;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Admin.ConsoleAlerts;

/// <summary>
/// The numbers behind the console's alerts (<c>AdminConsoleAlerts__*</c>). The defaults are "clearly more than a normal
/// day": a church sending a few takes after service is not a flood, a script making accounts in a loop is.
/// </summary>
public sealed class AdminConsoleAlertSettings
{
    public bool Enabled { get; init; } = true;

    /// <summary>New accounts within <see cref="SignupWindowMinutes"/> that make a wave.</summary>
    public int SignupBurst { get; init; } = 10;
    public int SignupWindowMinutes { get; init; } = 15;

    /// <summary>Accounts on one inbox (the canonical address, +tags and gmail dots folded) within an hour.</summary>
    public int InboxBurst { get; init; } = 3;

    /// <summary>Transcriptions one account or one phone sends within <see cref="JobWindowMinutes"/>.</summary>
    public int JobBurstPerSender { get; init; } = 15;

    /// <summary>Transcriptions from everyone together within <see cref="JobWindowMinutes"/>.</summary>
    public int JobBurstTotal { get; init; } = 60;
    public int JobWindowMinutes { get; init; } = 10;

    /// <summary>The same alert (the same account, phone, inbox or wave) at most this often.</summary>
    public int CooldownMinutes { get; init; } = 60;

    /// <summary>Sign-ups on one invite code within an hour that look like a script or a farm.</summary>
    public int ReferralBurst { get; init; } = 5;

    /// <summary>One code's invites of the last 7 days whose transcriptions came from a phone or browser another account used.</summary>
    public int ReferralSharedDevices { get; init; } = 3;

    /// <summary>
    /// One code's invites, 7 to 60 days old, that have not counted as real users (when at most one in five did): accounts
    /// made for the code that never behave like people.
    /// </summary>
    public int ReferralUncounted { get; init; } = 8;
}

/// <summary>What one run told the console: the keys it alerted on (the worker keeps them for the cooldown).</summary>
public sealed record AdminConsoleAlertRun(IReadOnlyList<string> Alerted, int FailedPayments)
{
    public static readonly AdminConsoleAlertRun Nothing = new([], 0);
}

/// <summary>
/// Pushes the admin consoles (web push, audience "console") what needs a look: payment attempts that failed in
/// (<paramref name="AfterUtc"/>, <paramref name="UntilUtc"/>], a wave of new accounts, several accounts on one inbox, and
/// one account, one phone or everyone together sending far more transcriptions than usual. <paramref name="LastAlerted"/>
/// is when each key last rang (the worker's memory): a key inside its cooldown stays quiet. Admins' and internal
/// accounts are left out of every count. Successful payments ring from <c>SendPaymentAlertsCommand</c>.
/// YouTube turning the worker's sign-in cookies down rings too, on the admins' phones as well, once a day until fresh
/// ones are in (<see cref="ITranscriptionApi.GetLinkHealthAsync"/>): linked songs fail from that moment. So does an account
/// Notes paused (<see cref="AssistantAbuse"/>: Claude declined <see cref="AssistantSettings.DeclinedPausesAt"/> of its requests
/// in 24 hours, counted since an admin last cleared its pause), once a day an account; one already blocked is left alone. Its
/// phone push keeps each phone's names-left-out, quiet hours and mute, as the activity alerts do.
/// </summary>
public sealed record SendAdminConsoleAlertsCommand(
    DateTime AfterUtc, DateTime UntilUtc, IReadOnlyDictionary<string, DateTime> LastAlerted)
    : IRequest<Result<AdminConsoleAlertRun>>;

public sealed class SendAdminConsoleAlertsCommandHandler : IRequestHandler<SendAdminConsoleAlertsCommand, Result<AdminConsoleAlertRun>>
{
    /// <summary>Up to this many new pieces of feedback get a notification each; more are one summary.</summary>
    public const int EachUpTo = 3;

    /// <summary>The cookies alert rings again this long after it last did, for as long as YouTube rejects them.</summary>
    public static readonly TimeSpan CookiesCooldown = TimeSpan.FromHours(24);

    public const string CookiesKey = "youtube-cookies";

    /// <summary>An account Notes paused rings again this long after it last did, while it stays paused.</summary>
    public static readonly TimeSpan NotesPausedCooldown = TimeSpan.FromHours(24);

    public static string NotesPausedKey(Guid userId) => $"notes-paused:{userId}";

    /// <summary>The shared-phones and not-real referral alerts ring again for the same code at most this often.</summary>
    public static readonly TimeSpan ReferralCooldown = TimeSpan.FromHours(24);

    private readonly IApplicationDbContext _db;
    private readonly IWebPushSender _push;
    private readonly AdminConsoleAlertSettings _settings;
    private readonly ITranscriptionApi? _transcriber;
    private readonly IPushSender? _phones;
    private readonly AssistantSettings _assistant;

    public SendAdminConsoleAlertsCommandHandler(
        IApplicationDbContext db, IWebPushSender push, AdminConsoleAlertSettings? settings = null,
        ITranscriptionApi? transcriber = null, IPushSender? phones = null, AssistantSettings? assistant = null)
    {
        _db = db;
        _push = push;
        _settings = settings ?? new AdminConsoleAlertSettings();
        _transcriber = transcriber;
        _phones = phones;
        _assistant = assistant ?? new AssistantSettings();
    }

    public async Task<Result<AdminConsoleAlertRun>> Handle(SendAdminConsoleAlertsCommand request, CancellationToken ct)
    {
        var (after, until) = (request.AfterUtc, request.UntilUtc);
        var cooldown = TimeSpan.FromMinutes(_settings.CooldownMinutes);
        bool Quiet(string key) => request.LastAlerted.TryGetValue(key, out var at) && until - at < cooldown;

        var real = _db.Users.Where(u => u.Role != UserRole.Admin && !u.IsInternal);
        var alerts = new List<(string Key, WebPushNotification Push)>();

        // Payment attempts the provider turned down.
        var failed = await _db.PaymentTransactions.AsNoTracking()
            .Where(t => t.Status == PaymentStatus.Failed && t.ClosedByAdminAtUtc == null && t.UpdatedAtUtc > after && t.UpdatedAtUtc <= until
                        && t.Provider != PaymentProvider.GooglePlay && real.Any(u => u.Id == t.UserId))
            .OrderBy(t => t.UpdatedAtUtc)
            .Select(t => new FailedPayment(
                t.Id, t.AmountMinor, t.Currency,
                _db.Plans.Where(p => p.Id == t.PlanId).Select(p => p.Name).FirstOrDefault(),
                _db.Users.Where(u => u.Id == t.UserId).Select(u => u.FullName).FirstOrDefault()))
            .Take(50)
            .ToListAsync(ct);
        if (failed.Count > 0)
            alerts.Add(($"payment-failed:{failed[0].Id}", AdminConsoleAlertCopy.FailedPayments(failed)));

        // A wave of new accounts.
        var signupsSince = until.AddMinutes(-_settings.SignupWindowMinutes);
        var signups = await real.CountAsync(u => u.CreatedAt > signupsSince && u.CreatedAt <= until, ct);
        if (signups >= _settings.SignupBurst && !Quiet("signups"))
            alerts.Add(("signups", AdminConsoleAlertCopy.SignupWave(signups, _settings.SignupWindowMinutes)));

        // Several accounts on one inbox within the hour.
        var hourAgo = until.AddHours(-1);
        var inboxes = await real
            .Where(u => u.CreatedAt > hourAgo && u.CreatedAt <= until && u.CanonicalEmail != null)
            .GroupBy(u => u.CanonicalEmail!)
            .Select(g => new { Inbox = g.Key, Count = g.Count() })
            .Where(g => g.Count >= _settings.InboxBurst)
            .ToListAsync(ct);
        foreach (var inbox in inboxes.Where(i => !Quiet($"inbox:{i.Inbox}")))
            alerts.Add(($"inbox:{inbox.Inbox}", AdminConsoleAlertCopy.SameInbox(inbox.Count, inbox.Inbox)));

        // Transcriptions far past a normal pace: one account, one phone, or everyone.
        var jobsSince = until.AddMinutes(-_settings.JobWindowMinutes);
        var jobs = await _db.TranscriptionJobs.AsNoTracking()
            .Where(j => j.CreatedAtUtc > jobsSince && j.CreatedAtUtc <= until && real.Any(u => u.Id == j.UserId))
            .Select(j => new { j.UserId, j.DeviceFingerprint })
            .ToListAsync(ct);
        foreach (var sender in jobs.GroupBy(j => j.UserId).Where(g => g.Count() >= _settings.JobBurstPerSender))
        {
            if (Quiet($"jobs:user:{sender.Key}"))
                continue;
            var name = await _db.Users.Where(u => u.Id == sender.Key).Select(u => u.FullName).FirstOrDefaultAsync(ct);
            alerts.Add(($"jobs:user:{sender.Key}", AdminConsoleAlertCopy.AccountFlood(name, sender.Count(), _settings.JobWindowMinutes, sender.Key)));
        }
        foreach (var phone in jobs.Where(j => j.DeviceFingerprint != null).GroupBy(j => j.DeviceFingerprint!)
                     .Where(g => g.Count() >= _settings.JobBurstPerSender && g.Select(j => j.UserId).Distinct().Count() > 1))
        {
            // One phone across several accounts: each account may be under the line, the phone is not.
            if (!Quiet($"jobs:device:{phone.Key}"))
                alerts.Add(($"jobs:device:{phone.Key}", AdminConsoleAlertCopy.PhoneFlood(phone.Count(), phone.Select(j => j.UserId).Distinct().Count(), _settings.JobWindowMinutes)));
        }
        if (jobs.Count >= _settings.JobBurstTotal && !Quiet("jobs:all"))
            alerts.Add(("jobs:all", AdminConsoleAlertCopy.EveryoneFlood(jobs.Count, _settings.JobWindowMinutes)));

        // Feedback that wants an answer: each of the first few, more as one.
        var feedback = await _db.UserFeedback.AsNoTracking()
            .Where(AdminAttentionRules.NeedsAnswer)
            .Where(f => f.CreatedAtUtc > after && f.CreatedAtUtc <= until && real.Any(u => u.Id == f.UserId))
            .OrderBy(f => f.CreatedAtUtc)
            .Select(f => new NewFeedback(f.Id, f.Kind, f.Category, f.Rating, f.Message, f.Platform ?? f.Client,
                _db.Users.Where(u => u.Id == f.UserId).Select(u => u.FullName).FirstOrDefault()))
            .Take(50)
            .ToListAsync(ct);
        if (feedback.Count is > 0 and <= EachUpTo)
            alerts.AddRange(feedback.Select(f => ($"feedback:{f.Id}", AdminConsoleAlertCopy.Feedback(f))));
        else if (feedback.Count > EachUpTo)
            alerts.Add(($"feedback:{feedback[0].Id}", AdminConsoleAlertCopy.Feedback(feedback)));

        // Videos waiting for a person: made ready on the Social page, or a TikTok draft that reached TikTok's inbox.
        var ready = await _db.SocialPosts.AsNoTracking()
            .Where(p => p.CreatedAtUtc > after && p.CreatedAtUtc <= until
                        && p.CancelledAtUtc == null && p.MediaDeletedAtUtc == null && !p.Targets.Any())
            .Select(p => new { p.Id, p.Caption })
            .ToListAsync(ct);
        foreach (var post in ready)
            alerts.Add(($"social-ready:{post.Id}", AdminConsoleAlertCopy.VideoReady(post.Id, post.Caption)));
        var drafts = await _db.SocialPosts.AsNoTracking()
            .Where(p => p.Targets.Any(t => t.Platform == SocialPlatform.TikTok && t.Status == SocialTargetStatus.InInbox
                                           && t.DoneAtUtc > after && t.DoneAtUtc <= until))
            .Select(p => new { p.Id, p.Caption })
            .ToListAsync(ct);
        foreach (var post in drafts)
            alerts.Add(($"tiktok-inbox:{post.Id}", AdminConsoleAlertCopy.TikTokDraft(post.Id, post.Caption)));

        // The alerts the admins should hear of away from the console too: their phones, as the security alerts go.
        var forPhones = new List<(WebPushNotification Push, string Kind)>();
        // Accounts Notes paused, for the phones as the activity alerts go: each phone's names, quiet hours and mute.
        var notesForPhones = new List<(string? Name, int Declined, Guid UserId)>();

        // Referral farming: one invite code taking a burst of sign-ups, its invites sharing phones, or most of them never
        // becoming real users (Referrals/ReferralChecks). Each opens the inviter's account, where the console shows every
        // invite's checks and can freeze the code. On the admins' phones too. A frozen code is left alone.
        bool QuietFor(string key, TimeSpan span) => request.LastAlerted.TryGetValue(key, out var at) && until - at < span;
        async Task<string?> NameOf(Guid id) => await _db.Users.Where(u => u.Id == id).Select(u => u.FullName).FirstOrDefaultAsync(ct);
        var unfrozen = _db.Users.Where(r => r.ReferralFrozenAtUtc == null);

        var referralBursts = await real
            .Where(u => u.ReferredByUserId != null && u.CreatedAt > hourAgo && u.CreatedAt <= until)
            .GroupBy(u => u.ReferredByUserId!.Value)
            .Select(g => new { ReferrerId = g.Key, Count = g.Count() })
            .Where(g => g.Count >= _settings.ReferralBurst)
            .ToListAsync(ct);
        foreach (var burst in referralBursts.Where(b => !Quiet($"referral-burst:{b.ReferrerId}")))
        {
            var push = AdminConsoleAlertCopy.ReferralBurst(await NameOf(burst.ReferrerId), burst.Count, burst.ReferrerId);
            alerts.Add(($"referral-burst:{burst.ReferrerId}", push));
            forPhones.Add((push, "signups"));
        }

        var weekAgo = until.AddDays(-7);
        var inviteDevices = await (
                from j in _db.TranscriptionJobs.AsNoTracking()
                join u in real on j.UserId equals u.Id
                where u.ReferredByUserId != null && u.CreatedAt > weekAgo && u.CreatedAt <= until && j.DeviceFingerprint != null
                      && unfrozen.Any(r => r.Id == u.ReferredByUserId)
                select new { ReferrerId = u.ReferredByUserId!.Value, UserId = u.Id, Device = j.DeviceFingerprint! })
            .Distinct()
            .Take(2000)
            .ToListAsync(ct);
        if (inviteDevices.Count > 0)
        {
            var devices = inviteDevices.Select(d => d.Device).Distinct().ToList();
            var sharedDevices = (await _db.TranscriptionJobs.AsNoTracking()
                    .Where(j => j.DeviceFingerprint != null && devices.Contains(j.DeviceFingerprint))
                    .Select(j => new { Device = j.DeviceFingerprint!, j.UserId })
                    .Distinct()
                    .ToListAsync(ct))
                .GroupBy(d => d.Device)
                .Where(g => g.Count() > 1)
                .Select(g => g.Key)
                .ToHashSet(StringComparer.Ordinal);
            foreach (var code in inviteDevices.Where(d => sharedDevices.Contains(d.Device)).GroupBy(d => d.ReferrerId))
            {
                var accounts = code.Select(d => d.UserId).Distinct().Count();
                var key = $"referral-devices:{code.Key}";
                if (accounts < _settings.ReferralSharedDevices || QuietFor(key, ReferralCooldown))
                    continue;
                var push = AdminConsoleAlertCopy.ReferralSharedDevices(await NameOf(code.Key), accounts, code.Key);
                alerts.Add((key, push));
                forPhones.Add((push, "signups"));
            }
        }

        var giveUpBefore = until.AddDays(-Referrals.ReferralChecks.GiveUpAfterDays);
        var notReal = await real
            .Where(u => u.ReferredByUserId != null && u.CreatedAt <= weekAgo && u.CreatedAt > giveUpBefore
                        && unfrozen.Any(r => r.Id == u.ReferredByUserId))
            .GroupBy(u => u.ReferredByUserId!.Value)
            .Select(g => new { ReferrerId = g.Key, Total = g.Count(), Counted = g.Count(u => u.ReferralCountedAtUtc != null) })
            .Where(g => g.Total - g.Counted >= _settings.ReferralUncounted && g.Counted * 5 <= g.Total)
            .ToListAsync(ct);
        foreach (var code in notReal)
        {
            var key = $"referral-not-real:{code.ReferrerId}";
            if (QuietFor(key, ReferralCooldown))
                continue;
            var push = AdminConsoleAlertCopy.ReferralNotReal(await NameOf(code.ReferrerId), code.Total - code.Counted, code.Total, code.ReferrerId);
            alerts.Add((key, push));
            forPhones.Add((push, "signups"));
        }

        // YouTube turned the worker's sign-in cookies down: linked songs are failing until fresh ones are in.
        var rangCookiesAt = request.LastAlerted.TryGetValue(CookiesKey, out var rang) ? rang : (DateTime?)null;
        if (_transcriber is not null && (rangCookiesAt is null || until - rangCookiesAt >= CookiesCooldown)
            && await _transcriber.GetLinkHealthAsync(ct) is { IsSuccess: true, Value.Rejected: true })
        {
            var cookies = AdminConsoleAlertCopy.YouTubeCookies();
            alerts.Add((CookiesKey, cookies));
            forPhones.Add((cookies, "health"));
        }

        // Accounts Notes paused: as many declined requests in 24 hours as pause one, counted after an admin's clear.
        if (_assistant.DeclinedPausesAt > 0)
        {
            var dayAgo = until - AssistantAbuse.PauseWindow;
            var paused = await _db.AssistantTurns.AsNoTracking()
                // Failed first, so the (Status, CreatedAtUtc) index serves it: a declined turn is always a failed one.
                .Where(t => t.Status == AssistantTurnStatus.Failed && t.ErrorCode == AssistantTurn.DeclinedCode
                            && t.CreatedAtUtc > dayAgo && t.CreatedAtUtc <= until
                            && real.Any(u => u.Id == t.UserId)
                            && !_db.AssistantRestrictions.Any(r => r.UserId == t.UserId
                                                                   && (r.Blocked || r.ClearedDeclinesAtUtc >= t.CreatedAtUtc)))
                .GroupBy(t => t.UserId)
                .Select(g => new { UserId = g.Key, Count = g.Count() })
                .Where(g => g.Count >= _assistant.DeclinedPausesAt)
                .ToListAsync(ct);
            foreach (var account in paused)
            {
                var key = NotesPausedKey(account.UserId);
                if (request.LastAlerted.TryGetValue(key, out var at) && until - at < NotesPausedCooldown)
                    continue;
                var name = await _db.Users.Where(u => u.Id == account.UserId).Select(u => u.FullName).FirstOrDefaultAsync(ct);
                alerts.Add((key, AdminConsoleAlertCopy.NotesPaused(name, account.Count, account.UserId)));
                notesForPhones.Add((name, account.Count, account.UserId));
            }
        }

        if (alerts.Count == 0)
            return AdminConsoleAlertRun.Nothing;

        foreach (var (_, push) in alerts)
            await AdminConsolePush.SendToAdminsAsync(_db, _push, push, ct);
        if ((forPhones.Count > 0 || notesForPhones.Count > 0) && _phones is not null)
        {
            var phones = await AdminAlertDevices.ReadAsync(AdminAlertDevices.Query(_db), _db, ct);
            if (phones.Count > 0)
            {
                foreach (var (push, kind) in forPhones)
                    await _phones.SendToDevicesAsync(phones.Select(p => p.Token).ToList(), new PushMessage(
                        push.Title, push.Body, new Dictionary<string, string> { ["kind"] = kind },
                        Sound: "default", ChannelId: "admin-activity", TimeToLiveSeconds: 3600), ct);
                if (notesForPhones.Count > 0)
                    await SendNotesToPhonesAsync(_phones, phones, notesForPhones, until, ct);
            }
        }
        return new AdminConsoleAlertRun(alerts.Select(a => a.Key).ToList(), failed.Count);
    }

    /// <summary>
    /// The Notes-paused alerts to the admins' phones, grouped as <c>SendAdminActivityAlertsCommand</c> groups them: silent on
    /// the quiet channel while a phone is muted or in its quiet hours, and "Notes paused for an account" to a phone that
    /// asked for names left out.
    /// </summary>
    private static async Task SendNotesToPhonesAsync(
        IPushSender sender, IReadOnlyList<AdminAlertDevice> phones, IReadOnlyList<(string? Name, int Declined, Guid UserId)> notes,
        DateTime now, CancellationToken ct)
    {
        foreach (var group in phones
                     .Select(d => (Device: d, Quiet: PaymentAlertChannels.QuietFor(d.ChannelVersion), Hushed: PaymentAlertChannels.For(
                         d.Sound, d.Vibrate, d.QuietAtNight, d.MutedUntilUtc, d.TimeZone, now, d.ChannelVersion).Channel
                         == PaymentAlertChannels.QuietFor(d.ChannelVersion)))
                     .GroupBy(x => (x.Hushed, x.Quiet, x.Device.HideNames)))
        {
            var tokens = group.Select(x => x.Device.Token).ToList();
            foreach (var (name, declined, userId) in notes)
            {
                var push = AdminConsoleAlertCopy.NotesPaused(group.Key.HideNames ? null : name, declined, userId);
                await sender.SendToDevicesAsync(tokens, new PushMessage(
                    push.Title, push.Body, new Dictionary<string, string> { ["kind"] = "notes" },
                    Sound: group.Key.Hushed ? null : "default",
                    ChannelId: group.Key.Hushed ? group.Key.Quiet : "admin-activity",
                    TimeToLiveSeconds: 3600), ct);
            }
        }
    }
}

public sealed record FailedPayment(Guid Id, long AmountMinor, string Currency, string? Plan, string? Name);

public sealed record NewFeedback(Guid Id, string Kind, string? Category, int? Rating, string? Message, string? Platform, string? Name);

/// <summary>Sends one notification to every active admin's console browsers.</summary>
public static class AdminConsolePush
{
    public static async Task SendToAdminsAsync(IApplicationDbContext db, IWebPushSender push, WebPushNotification notification, CancellationToken ct)
    {
        var admins = await db.Users
            .Where(u => u.Role == UserRole.Admin && u.IsActive
                        && db.WebPushSubscriptions.Any(s => s.UserId == u.Id && s.Audience == WebPushSubscription.ConsoleAudience))
            .Select(u => u.Id)
            .ToListAsync(ct);
        foreach (var admin in admins)
            await push.SendAsync(admin, notification, ct, WebPushSubscription.ConsoleAudience);
    }
}

/// <summary>
/// The console alerts' words: a title that says what happened and a line on what to look at. Each opens the console
/// page that answers it (<see cref="WebPushNotification.Url"/>, a console path) and replaces the last of its kind (tag).
/// </summary>
public static class AdminConsoleAlertCopy
{
    public static WebPushNotification Payment(IReadOnlyList<PaymentAlertFacts> paid)
    {
        var words = PaymentPushCopy.Summary(paid, hideNames: false);
        var url = paid.Count == 1 ? $"/payments/{paid[0].PaymentId}" : "/payments";
        return new WebPushNotification(words.Title, words.Body, $"nf-paid-{paid[0].PaymentId}", url, "payment");
    }

    public static WebPushNotification FailedPayments(IReadOnlyList<FailedPayment> failed)
    {
        if (failed.Count == 1)
        {
            var f = failed[0];
            var who = string.IsNullOrWhiteSpace(f.Name) ? "A customer" : f.Name!.Trim();
            return new WebPushNotification(
                $"Payment failed · {PaymentPushCopy.Money(f.AmountMinor, f.Currency)}",
                $"{who}’s {PaymentPushCopy.ShortPlan(f.Plan)} payment didn’t go through. They may need a hand.",
                $"nf-payment-failed-{f.Id}", $"/payments/{f.Id}", "payment-failed");
        }
        var names = failed.Select(f => string.IsNullOrWhiteSpace(f.Name) ? null : f.Name!.Trim().Split(' ')[0])
            .OfType<string>().Distinct().Take(3).ToList();
        return new WebPushNotification(
            $"{failed.Count} payments failed",
            names.Count == 0 ? "Open Payments to see who." : $"{string.Join(", ", names)}{(failed.Count > names.Count ? " and others" : "")}: open Payments to see why.",
            "nf-payments-failed", "/payments", "payment-failed");
    }

    /// <summary>"Feedback · Ada Obi" / "Bug, Android app: Crashed on save".</summary>
    public static WebPushNotification Feedback(NewFeedback f)
    {
        var who = string.IsNullOrWhiteSpace(f.Name) ? "a customer" : f.Name!.Trim();
        var what = f.Kind switch
        {
            UserFeedback.RatingKind => $"{f.Rating} star{(f.Rating == 1 ? "" : "s")}",
            UserFeedback.TranscriptionKind => f.Rating == 1 ? "Transcription off" : "Transcription close",
            _ => f.Category is { Length: > 0 } c ? char.ToUpperInvariant(c[0]) + c[1..] : "Message",
        };
        var line = $"{what}{(string.IsNullOrWhiteSpace(f.Platform) ? "" : $", {f.Platform}")}: {Clip(f.Message ?? "", 100)}";
        return new WebPushNotification($"Feedback · {who}", line, $"nf-feedback-{f.Id}", "/feedback", "feedback");
    }

    public static WebPushNotification Feedback(IReadOnlyList<NewFeedback> all)
    {
        var names = all.Select(f => string.IsNullOrWhiteSpace(f.Name) ? null : f.Name!.Trim().Split(' ')[0])
            .OfType<string>().Distinct().Take(3).ToList();
        return new WebPushNotification(
            $"{all.Count} new feedback to answer",
            names.Count == 0 ? "Open Feedback to read them." : $"From {string.Join(", ", names)}{(all.Count > names.Count ? " and others" : "")}.",
            "nf-feedback", "/feedback", "feedback");
    }

    /// <summary>A video the scheduled run made ready on the Social page: send it or dismiss it there.</summary>
    public static WebPushNotification VideoReady(Guid postId, string caption)
        => new("A video is ready to post",
            caption.Length > 0 ? Clip(caption, 110) : "Open Social to send it to TikTok or Instagram.",
            $"nf-social-{postId}", "/social", "social");

    /// <summary>A TikTok draft in TikTok's inbox: finished in the TikTok app.</summary>
    public static WebPushNotification TikTokDraft(Guid postId, string caption)
        => new("A TikTok draft is ready",
            $"It's in TikTok's inbox: open TikTok to post it.{(caption.Length > 0 ? " " + Clip(caption, 70) : "")}",
            $"nf-tiktok-{postId}", "/social", "social");

    private static string Clip(string text, int max)
    {
        var line = string.Join(' ', text.Split((char[])['\n', '\r'], StringSplitOptions.RemoveEmptyEntries)).Trim();
        return line.Length <= max ? line : line[..(max - 1)] + "…";
    }

    public static WebPushNotification SignupWave(int count, int minutes)
        => new($"{count} new accounts in {minutes} minutes",
            "Far more than usual. Check they’re real people and not a script.", "nf-signups", "/users", "signups");

    public static WebPushNotification SameInbox(int count, string inbox)
        => new($"{count} accounts on one inbox in an hour",
            $"All on {Mask(inbox)}. Someone may be making accounts for more free transcriptions.", $"nf-inbox-{inbox}", "/users", "signups");

    /// <summary>"6 sign-ups on one invite code" / "All in an hour, with Ada's code. Check they're real, and freeze it if not."</summary>
    public static WebPushNotification ReferralBurst(string? name, int count, Guid referrerId)
        => new($"{count} sign-ups on one invite code",
            $"All in an hour, with {Whose(name)} code. Check they’re real people, and freeze the code if not.",
            $"nf-referral-burst-{referrerId}", $"/users/{referrerId}", "signups");

    /// <summary>"3 invites on shared phones" / "Ada's invites use phones other accounts use. They won't count. Freeze the code if it's farming."</summary>
    public static WebPushNotification ReferralSharedDevices(string? name, int count, Guid referrerId)
        => new($"{count} invites on shared phones",
            $"{Capital(Whose(name))} invites from this week use phones other accounts use. They won’t count. Freeze the code if it’s farming.",
            $"nf-referral-devices-{referrerId}", $"/users/{referrerId}", "signups");

    /// <summary>"9 invites never became real users" / "9 of Ada's 10 invites haven't counted. It may be farming."</summary>
    public static WebPushNotification ReferralNotReal(string? name, int uncounted, int total, Guid referrerId)
        => new($"{uncounted} invites never became real users",
            $"{uncounted} of {Whose(name)} {total} invites from the last two months haven’t counted. It may be farming.",
            $"nf-referral-not-real-{referrerId}", $"/users/{referrerId}", "signups");

    private static string Whose(string? name)
        => string.IsNullOrWhiteSpace(name) ? "one account’s" : $"{name!.Trim().Split(' ')[0]}’s";

    private static string Capital(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    public static WebPushNotification AccountFlood(string? name, int count, int minutes, Guid userId)
        => new($"{count} transcriptions in {minutes} minutes",
            $"{(string.IsNullOrWhiteSpace(name) ? "One account" : name!.Trim())} is sending far more than anyone usually does.",
            $"nf-flood-{userId}", $"/users/{userId}", "transcriptions");

    public static WebPushNotification PhoneFlood(int count, int accounts, int minutes)
        => new($"{count} transcriptions from one phone",
            $"{accounts} accounts on the same phone in {minutes} minutes. It may be one person working around the limits.",
            "nf-flood-phone", "/transcriptions", "transcriptions");

    public static WebPushNotification EveryoneFlood(int count, int minutes)
        => new($"{count} transcriptions in {minutes} minutes",
            "The worker is busier than usual. Check the queue and System Health.", "nf-flood-all", "/health", "transcriptions");

    /// <summary>
    /// "Notes paused for Ada" / "3 requests declined today. Open Notes to look." (title ≤ 40, line ≤ 90): the console's Notes
    /// page, where the admin reads what was declined and clears the pause or blocks the account.
    /// </summary>
    public static WebPushNotification NotesPaused(string? name, int declined, Guid userId)
    {
        var first = string.IsNullOrWhiteSpace(name) ? "an account" : Clip(name!.Trim().Split(' ')[0], 22);
        return new WebPushNotification(
            $"Notes paused for {first}",
            $"{declined} request{(declined == 1 ? "" : "s")} declined today. Open Notes to look.",
            $"nf-notes-{userId}", "/notes", "notes");
    }

    /// <summary>YouTube rejected the worker's sign-in cookies (title ≤ 40, line ≤ 90, as a phone shows them).</summary>
    public static WebPushNotification YouTubeCookies()
        => new("YouTube links are failing",
            "YouTube rejected the sign-in cookies. Put fresh ones in YTDLP_COOKIES and redeploy.",
            "nf-youtube-cookies", "/health", "health");

    /// <summary>"fr•••@gmail.com", as the phone admin masks addresses.</summary>
    private static string Mask(string email) => PhoneLock.AdminPhoneLockRules.MaskEmail(email);
}
