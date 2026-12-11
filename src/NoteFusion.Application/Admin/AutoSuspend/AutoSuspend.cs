using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Admin.ConsoleAlerts;
using NoteFusion.Application.Admin.PaymentAlerts;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Admin.AutoSuspend;

/// <summary>The rules that suspend an account by themselves (<c>AutoSuspend__*</c>); each is off at 0 or false.</summary>
public sealed class AutoSuspendSettings
{
    /// <summary><c>AutoSuspend__Enabled=false</c> stops it all: the alerts still ring, nobody is suspended.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>A newer account on a phone or browser an older account used (a same-device flag).</summary>
    public bool SameDevice { get; set; } = true;

    /// <summary>A newer account on an inbox an older account has (gmail dots and +tags folded).</summary>
    public bool SameInbox { get; set; } = true;

    /// <summary>Transcriptions one account sends within <see cref="JobWindowMinutes"/> that suspend it.</summary>
    public int JobsPerAccount { get; set; } = 15;

    /// <summary>Transcriptions one phone or browser sends within <see cref="JobWindowMinutes"/> from two accounts or more.</summary>
    public int JobsPerDevice { get; set; } = 15;

    public int JobWindowMinutes { get; set; } = 10;

    /// <summary>How old a same-device flag or a new account may be and still be acted on, so a start never reaches back.</summary>
    public int LookBackHours { get; set; } = 24;
}

/// <summary>Why an account was suspended by itself (<see cref="AutoSuspension.Reason"/>).</summary>
public static class AutoSuspendReasons
{
    public const string SameDevice = "same-device";
    public const string SameInbox = "same-inbox";
    public const string JobsAccount = "jobs-account";
    public const string JobsDevice = "jobs-device";
}

/// <summary>An account one of the rules points at, with what it found.</summary>
/// <param name="Count">Transcriptions counted, for the two flood rules.</param>
/// <param name="Accounts">Accounts on the device, for <see cref="AutoSuspendReasons.JobsDevice"/>.</param>
public sealed record AutoSuspendCandidate(Guid UserId, string Reason, Guid? OtherUserId = null, int Count = 0, int Accounts = 0);

/// <param name="Suspended">Accounts suspended in this look (each told to the admins).</param>
/// <param name="Spared">Accounts a rule pointed at but which have paid, are Pro or sit in a choir: left to the admins' alerts.</param>
public sealed record AutoSuspendRun(int Suspended, int Spared)
{
    public static readonly AutoSuspendRun Nothing = new(0, 0);
}

/// <summary>
/// Suspends, by itself, an account that is making more accounts or farming transcriptions, and tells every admin's console
/// and phone at once (the account's page). The rules, each in <see cref="AutoSuspendSettings"/>: a newer account on a phone
/// or browser an older account used (<see cref="SharedDeviceFlag"/>, not the quiet ones a look back finds); a newer account on
/// an inbox an older one has; one account sending <see cref="AutoSuspendSettings.JobsPerAccount"/> transcriptions within
/// <see cref="AutoSuspendSettings.JobWindowMinutes"/>; one device sending <see cref="AutoSuspendSettings.JobsPerDevice"/> from
/// two accounts or more, which suspends every account on it but the oldest. The older account of a pair is left alone.
/// Never suspended: admins and team accounts (on either side of a pair), a closed or suspended account, and anyone who has
/// paid (a payment through, a Google Play purchase), is Pro now (a gift and a choir seat included) or is in a choir: their
/// alerts still ring and an admin decides. Suspending is the console's Suspend (sign-in refused, every refresh token revoked,
/// the API's memory of the account dropped so a token in hand is refused within seconds), recorded as an
/// <see cref="AutoSuspension"/> in the same save, so an account is suspended once for a reason and one an admin lets back in
/// stays in.
/// </summary>
public sealed record AutoSuspendCommand : IRequest<Result<AutoSuspendRun>>;

public sealed class AutoSuspendCommandHandler : IRequestHandler<AutoSuspendCommand, Result<AutoSuspendRun>>
{
    /// <summary>Suspensions told one by one in a look; more come as one summary.</summary>
    public const int OneByOne = 3;

    /// <summary>At most this many accounts are suspended in one look; the rest wait for the next.</summary>
    public const int PerLook = 50;

    private readonly IApplicationDbContext _db;
    private readonly IDateTimeProvider _clock;
    private readonly AutoSuspendSettings _settings;
    private readonly IWebPushSender? _push;
    private readonly IPushSender? _phones;
    private readonly IUserAccessReset? _access;

    public AutoSuspendCommandHandler(
        IApplicationDbContext db, IDateTimeProvider clock, AutoSuspendSettings settings,
        IWebPushSender? push = null, IPushSender? phones = null, IUserAccessReset? access = null)
    {
        _db = db;
        _clock = clock;
        _settings = settings;
        _push = push;
        _phones = phones;
        _access = access;
    }

    public async Task<Result<AutoSuspendRun>> Handle(AutoSuspendCommand request, CancellationToken ct)
    {
        if (!_settings.Enabled)
            return Result.Success(AutoSuspendRun.Nothing);

        var now = _clock.UtcNow;
        var candidates = await CandidatesAsync(now, ct);
        if (candidates.Count == 0)
            return Result.Success(AutoSuspendRun.Nothing);

        // Once for a reason: an account suspended for it before (and perhaps let back in) is not looked at again for it.
        var ids = candidates.Select(c => c.UserId).Distinct().ToList();
        var done = (await _db.AutoSuspensions.AsNoTracking().Where(a => ids.Contains(a.UserId))
                .Select(a => new { a.UserId, a.Reason }).ToListAsync(ct))
            .Select(a => (a.UserId, a.Reason)).ToHashSet();
        candidates = candidates.Where(c => !done.Contains((c.UserId, c.Reason))).ToList();
        if (candidates.Count == 0)
            return Result.Success(AutoSuspendRun.Nothing);

        var suspended = new List<(AutoSuspendCandidate Why, string Name, string? OtherName)>();
        var spared = 0;
        foreach (var why in candidates.GroupBy(c => c.UserId).Select(g => g.First()).Take(PerLook))
        {
            var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == why.UserId, ct);
            if (user is null || !user.IsActive || user.ClosedAtUtc is not null || user.Role == UserRole.Admin || user.IsInternal)
                continue;
            if (await ProtectedAsync(user.Id, ct))
            {
                spared++;
                continue;
            }

            var otherName = why.OtherUserId is { } other
                ? await _db.Users.AsNoTracking().Where(u => u.Id == other).Select(u => u.FullName).FirstOrDefaultAsync(ct)
                : null;
            var tokens = await _db.RefreshTokens.Where(t => t.UserId == user.Id && !t.IsRevoked).ToListAsync(ct);
            user.Suspend();
            foreach (var token in tokens)
                token.Revoke(now);
            var record = AutoSuspension.Record(user.Id, why.Reason,
                AutoSuspendCopy.Evidence(why, otherName, _settings.JobWindowMinutes), why.OtherUserId, now);
            _db.AutoSuspensions.Add(record);
            try
            {
                await _db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException)
            {
                // Another look suspended it first: told there. Leave this context as it found the account.
                _db.AutoSuspensions.Entry(record).State = EntityState.Detached;
                foreach (var token in tokens)
                    _db.RefreshTokens.Entry(token).State = EntityState.Detached;
                _db.Users.Entry(user).State = EntityState.Detached;
                continue;
            }
            _access?.Forget(user.Id);
            suspended.Add((why, user.FullName, otherName));
        }

        if (suspended.Count > 0)
            await TellAsync(suspended, ct);
        return Result.Success(new AutoSuspendRun(suspended.Count, spared));
    }

    private async Task<List<AutoSuspendCandidate>> CandidatesAsync(DateTime now, CancellationToken ct)
    {
        var list = new List<AutoSuspendCandidate>();
        var since = now.AddHours(-Math.Max(1, _settings.LookBackHours));
        var real = _db.Users.Where(u => u.Role != UserRole.Admin && !u.IsInternal);

        if (_settings.SameDevice)
            list.AddRange((await _db.SharedDeviceFlags.AsNoTracking()
                    .Where(f => !f.Quiet && f.DetectedAtUtc >= since)
                    .OrderBy(f => f.DetectedAtUtc)
                    .Select(f => new { f.UserId, f.OtherUserId })
                    .Take(500)
                    .ToListAsync(ct))
                .Select(f => new AutoSuspendCandidate(f.UserId, AutoSuspendReasons.SameDevice, f.OtherUserId)));

        if (_settings.SameInbox)
            list.AddRange((await real
                    .Where(u => u.CreatedAt >= since && u.CanonicalEmail != null)
                    .Select(u => new
                    {
                        u.Id,
                        Older = real.Where(o => o.Id != u.Id && o.CanonicalEmail == u.CanonicalEmail && o.CreatedAt < u.CreatedAt)
                            .OrderBy(o => o.CreatedAt).Select(o => (Guid?)o.Id).FirstOrDefault(),
                    })
                    .Where(x => x.Older != null)
                    .Take(500)
                    .ToListAsync(ct))
                .Select(x => new AutoSuspendCandidate(x.Id, AutoSuspendReasons.SameInbox, x.Older)));

        if (_settings.JobsPerAccount > 0 || _settings.JobsPerDevice > 0)
        {
            var jobsSince = now.AddMinutes(-Math.Max(1, _settings.JobWindowMinutes));
            var jobs = await _db.TranscriptionJobs.AsNoTracking()
                .Where(j => j.CreatedAtUtc > jobsSince && j.CreatedAtUtc <= now && real.Any(u => u.Id == j.UserId))
                .Select(j => new { j.UserId, j.DeviceFingerprint })
                .ToListAsync(ct);

            if (_settings.JobsPerAccount > 0)
                list.AddRange(jobs.GroupBy(j => j.UserId).Where(g => g.Count() >= _settings.JobsPerAccount)
                    .Select(g => new AutoSuspendCandidate(g.Key, AutoSuspendReasons.JobsAccount, Count: g.Count())));

            if (_settings.JobsPerDevice > 0)
                foreach (var device in jobs.Where(j => j.DeviceFingerprint != null).GroupBy(j => j.DeviceFingerprint!)
                             .Where(g => g.Count() >= _settings.JobsPerDevice && g.Select(j => j.UserId).Distinct().Count() > 1))
                {
                    var accounts = device.Select(j => j.UserId).Distinct().ToList();
                    var byAge = await _db.Users.AsNoTracking().Where(u => accounts.Contains(u.Id))
                        .OrderBy(u => u.CreatedAt).ThenBy(u => u.Id).Select(u => u.Id).ToListAsync(ct);
                    var oldest = byAge.FirstOrDefault();
                    list.AddRange(byAge.Skip(1).Select(id => new AutoSuspendCandidate(
                        id, AutoSuspendReasons.JobsDevice, oldest, device.Count(), accounts.Count)));
                }
        }
        return list;
    }

    /// <summary>Has paid, is Pro now (its own, a gift or a choir seat) or is in a choir: an admin decides, never the rules.</summary>
    private async Task<bool> ProtectedAsync(Guid userId, CancellationToken ct)
        => await _db.PaymentTransactions.AnyAsync(t => t.UserId == userId
               && (t.Status == PaymentStatus.Completed || t.Status == PaymentStatus.Verified), ct)
           || await _db.GooglePlayPurchases.AnyAsync(p => p.UserId == userId, ct)
           || await _db.ChoirMembers.AnyAsync(m => m.UserId == userId, ct)
           || await _db.Choirs.AnyAsync(c => c.OwnerId == userId, ct)
           || await ProStatus.IsProAsync(_db, _clock, userId, ct);

    private async Task TellAsync(List<(AutoSuspendCandidate Why, string Name, string? OtherName)> suspended, CancellationToken ct)
    {
        WebPushNotification[] For(bool hideNames)
            => suspended.Count <= OneByOne
                ? suspended.Select(s => AutoSuspendCopy.Suspended(s.Why, s.Name, s.OtherName, _settings.JobWindowMinutes, hideNames)).ToArray()
                : [AutoSuspendCopy.Several(suspended.Count)];

        if (_push is not null)
            foreach (var push in For(hideNames: false))
                await AdminConsolePush.SendToAdminsAsync(_db, _push, push, ct);

        if (_phones is null)
            return;
        var phones = await AdminAlertDevices.ReadAsync(AdminAlertDevices.Query(_db), _db, ct);
        foreach (var group in phones.GroupBy(p => p.HideNames))
        {
            var tokens = group.Select(p => p.Token).ToList();
            var pushes = For(group.Key);
            for (var i = 0; i < pushes.Length; i++)
            {
                var data = new Dictionary<string, string> { ["kind"] = "security" };
                if (suspended.Count <= OneByOne)
                {
                    data["screen"] = "AdminUser";
                    data["userId"] = suspended[i].Why.UserId.ToString();
                }
                else
                    data["screen"] = "AdminUsers";
                await _phones.SendToDevicesAsync(tokens, new PushMessage(
                    pushes[i].Title, pushes[i].Body, data,
                    Sound: "default", ChannelId: "admin-activity", TimeToLiveSeconds: 3600), ct);
            }
        }
    }
}

/// <summary>The words: the evidence kept on the account (the console's) and the alert (title ≤ 40, line ≤ 90).</summary>
public static class AutoSuspendCopy
{
    public const string Title = "Account suspended automatically";

    public static string Evidence(AutoSuspendCandidate why, string? otherName, int windowMinutes)
    {
        var other = string.IsNullOrWhiteSpace(otherName) ? "another account" : otherName.Trim();
        return why.Reason switch
        {
            AutoSuspendReasons.SameDevice => $"Signed up on a phone or browser that {other} already uses.",
            AutoSuspendReasons.SameInbox => $"Made on the same email inbox as {other}.",
            AutoSuspendReasons.JobsAccount => $"Sent {why.Count} transcriptions in {windowMinutes} minutes.",
            AutoSuspendReasons.JobsDevice =>
                $"One phone or browser sent {why.Count} transcriptions in {windowMinutes} minutes from {why.Accounts} accounts; {other} made the first of them.",
            _ => "Suspended by the server's rules.",
        };
    }

    public static WebPushNotification Suspended(
        AutoSuspendCandidate why, string? name, string? otherName, int windowMinutes, bool hideNames)
    {
        var who = hideNames ? "An account" : Clip(name, "An account");
        var other = hideNames ? "another account" : Clip(otherName, "another account");
        var what = why.Reason switch
        {
            AutoSuspendReasons.SameDevice => $"a second account on a device {other} uses.",
            AutoSuspendReasons.SameInbox => $"a second account on {other}’s inbox.",
            AutoSuspendReasons.JobsAccount => $"{why.Count} transcriptions in {windowMinutes} minutes.",
            AutoSuspendReasons.JobsDevice => $"{why.Count} transcriptions from one device, {why.Accounts} accounts.",
            _ => "suspended by the server's rules.",
        };
        return new WebPushNotification(Title, Fit($"{who}: {what}", 90), $"nf-auto-suspend-{why.UserId}",
            $"/users/{why.UserId}", "signups");
    }

    public static WebPushNotification Several(int count)
        => new($"{count} accounts suspended automatically",
            "Same device, same inbox or too many transcriptions. Tap to check them.",
            "nf-auto-suspend", "/users", "signups");

    private static string Clip(string? name, string fallback)
    {
        if (string.IsNullOrWhiteSpace(name))
            return fallback;
        var trimmed = name.Trim();
        return trimmed.Length <= 24 ? trimmed : trimmed[..23] + "…";
    }

    private static string Fit(string line, int max) => line.Length <= max ? line : line[..(max - 1)] + "…";
}

/// <summary>Why the server suspended an account by itself, for its page in the console.</summary>
public sealed record AdminAutoSuspensionDto(
    string Reason, string Evidence, Guid? OtherUserId, string? OtherName, DateTime SuspendedAtUtc);

public sealed record GetAutoSuspensionsQuery(Guid UserId) : IRequest<Result<IReadOnlyList<AdminAutoSuspensionDto>>>;

public sealed class GetAutoSuspensionsQueryHandler
    : IRequestHandler<GetAutoSuspensionsQuery, Result<IReadOnlyList<AdminAutoSuspensionDto>>>
{
    private readonly IApplicationDbContext _db;

    public GetAutoSuspensionsQueryHandler(IApplicationDbContext db) => _db = db;

    public async Task<Result<IReadOnlyList<AdminAutoSuspensionDto>>> Handle(GetAutoSuspensionsQuery request, CancellationToken ct)
    {
        var rows = await _db.AutoSuspensions.AsNoTracking()
            .Where(a => a.UserId == request.UserId)
            .Select(a => new
            {
                a.Reason, a.Evidence, a.OtherUserId, a.SuspendedAtUtc,
                OtherName = _db.Users.Where(u => u.Id == a.OtherUserId).Select(u => u.FullName).FirstOrDefault(),
            })
            .ToListAsync(ct);
        IReadOnlyList<AdminAutoSuspensionDto> list = rows
            .OrderByDescending(a => a.SuspendedAtUtc)
            .Select(a => new AdminAutoSuspensionDto(a.Reason, a.Evidence, a.OtherUserId, a.OtherName, a.SuspendedAtUtc))
            .ToList();
        return Result.Success(list);
    }
}
