using System.Globalization;
using System.Text;
using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Admin.ConsoleAlerts;
using NoteFusion.Application.Admin.PaymentAlerts;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Admin.SharedDevices;

/// <summary>The numbers behind the same-device alerts (<c>SharedDeviceAlerts__*</c>).</summary>
public sealed class SharedDeviceSettings
{
    /// <summary><c>SharedDeviceAlerts__Enabled=false</c> stops the watch (and so the flags and the alerts).</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>A newer account younger than this is pushed to the admins; an older one found later is flagged quietly.</summary>
    public int AlertWithinHours { get; set; } = 24;

    /// <summary>How far back the first look after a start reads, so the accounts made before it are flagged too.</summary>
    public int LookBackDays { get; set; } = 90;

    /// <summary>Devices read in one look; more wait for the next.</summary>
    public int MaxDevicesPerRun { get; set; } = 2000;
}

/// <summary>Writes down the device an account signed up or signed in on (<see cref="AccountDevice"/>).</summary>
public static class AccountDeviceLog
{
    /// <summary>
    /// Adds the row unless the account already has this device. Synchronous, as the sign-in's token issue is; saved with
    /// the sign-in. A null hash (no <c>X-Device-Id</c>, or junk) writes nothing.
    /// </summary>
    public static void Note(IApplicationDbContext db, Guid userId, string? deviceHash, DateTime utcNow)
    {
        if (string.IsNullOrWhiteSpace(deviceHash))
            return;
        if (db.AccountDevices.Local.Any(d => d.UserId == userId && d.DeviceHash == deviceHash)
            || db.AccountDevices.Any(d => d.UserId == userId && d.DeviceHash == deviceHash))
            return;
        db.AccountDevices.Add(AccountDevice.Record(userId, deviceHash, utcNow));
    }
}

/// <summary>Whether two accounts carry the same name: the same words in any order, case and accents aside.</summary>
public static class SharedDeviceRules
{
    public static bool SameName(string? a, string? b)
    {
        var x = NameKey(a);
        return x.Length > 0 && x == NameKey(b);
    }

    private static string NameKey(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return string.Empty;
        var plain = new StringBuilder();
        foreach (var c in name.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
                continue;
            plain.Append(char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : ' ');
        }
        return string.Join(' ', plain.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries).Order(StringComparer.Ordinal));
    }
}

/// <param name="Flagged">Pairs of accounts newly found on one device.</param>
/// <param name="Alerted">New accounts the admins were told of.</param>
/// <param name="Devices">Devices looked at.</param>
public sealed record SharedDeviceRun(int Flagged, int Alerted, int Devices)
{
    public static readonly SharedDeviceRun Nothing = new(0, 0, 0);
}

/// <summary>
/// Looks for accounts on a phone or browser another account used, from <paramref name="Since"/>: every device seen since
/// then (a sign-up or sign-in, a transcription, the phone's events, the website's signed-in events) is matched against
/// every account that ever used it, from all four. Each pair is flagged once (<see cref="SharedDeviceFlag"/>, the newer
/// account against the older), and a newer account made within <see cref="SharedDeviceSettings.AlertWithinHours"/> is told
/// to every admin's console and phone at once. Admins and team accounts are left out on either side.
/// </summary>
public sealed record CheckSharedDevicesCommand(DateTime Since) : IRequest<Result<SharedDeviceRun>>;

public sealed class CheckSharedDevicesCommandHandler : IRequestHandler<CheckSharedDevicesCommand, Result<SharedDeviceRun>>
{
    /// <summary>Older accounts a newer one is paired with on one device, nearest in time first: enough to see a farm.</summary>
    public const int OlderPerAccount = 10;

    /// <summary>New accounts told one by one in a run; more come as one summary.</summary>
    public const int OneByOne = 3;

    private const int Chunk = 500;

    private readonly IApplicationDbContext _db;
    private readonly IDateTimeProvider _clock;
    private readonly SharedDeviceSettings _settings;
    private readonly IWebPushSender? _push;
    private readonly IPushSender? _phones;

    public CheckSharedDevicesCommandHandler(
        IApplicationDbContext db, IDateTimeProvider clock, SharedDeviceSettings settings,
        IWebPushSender? push = null, IPushSender? phones = null)
    {
        _db = db;
        _clock = clock;
        _settings = settings;
        _push = push;
        _phones = phones;
    }

    public async Task<Result<SharedDeviceRun>> Handle(CheckSharedDevicesCommand request, CancellationToken ct)
    {
        var now = _clock.UtcNow;
        var devices = await RecentDevicesAsync(request.Since, ct);
        var flagged = devices.Count == 0 ? 0 : await FlagAsync(devices, now, ct);
        var alerted = await AlertAsync(now, ct);
        return Result.Success(new SharedDeviceRun(flagged, alerted, devices.Count));
    }

    /// <summary>Every device hash used by a signed-in account since <paramref name="since"/>.</summary>
    private async Task<List<string>> RecentDevicesAsync(DateTime since, CancellationToken ct)
    {
        var cap = Math.Max(1, _settings.MaxDevicesPerRun);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        seen.UnionWith(await _db.AccountDevices.AsNoTracking()
            .Where(d => d.FirstSeenAtUtc >= since).Select(d => d.DeviceHash).Distinct().Take(cap).ToListAsync(ct));
        seen.UnionWith(await _db.TranscriptionJobs.AsNoTracking()
            .Where(j => j.CreatedAtUtc >= since && j.DeviceFingerprint != null)
            .Select(j => j.DeviceFingerprint!).Distinct().Take(cap).ToListAsync(ct));
        seen.UnionWith(await _db.AppEvents.AsNoTracking()
            .Where(e => e.OccurredAtUtc >= since && e.DeviceHash != null) // indexed; a sign-in's own row covers the rest
            .Select(e => e.DeviceHash!).Distinct().Take(cap).ToListAsync(ct));
        seen.UnionWith(await _db.WebEvents.AsNoTracking()
            .Where(e => e.OccurredAtUtc >= since && e.UserId != null && e.DeviceHash != null)
            .Select(e => e.DeviceHash!).Distinct().Take(cap).ToListAsync(ct));
        return seen.Take(cap).ToList();
    }

    private async Task<int> FlagAsync(List<string> devices, DateTime now, CancellationToken ct)
    {
        // Every account that ever used each device, from all four places a device is kept.
        var users = new Dictionary<string, HashSet<Guid>>(StringComparer.Ordinal);
        void Add(string hash, Guid user)
        {
            if (!users.TryGetValue(hash, out var set))
                users[hash] = set = [];
            set.Add(user);
        }
        foreach (var chunk in devices.Chunk(Chunk))
        {
            var list = chunk.ToList();
            foreach (var r in await _db.AccountDevices.AsNoTracking().Where(d => list.Contains(d.DeviceHash))
                         .Select(d => new { Hash = d.DeviceHash, d.UserId }).Distinct().ToListAsync(ct))
                Add(r.Hash, r.UserId);
            foreach (var r in await _db.TranscriptionJobs.AsNoTracking()
                         .Where(j => j.DeviceFingerprint != null && list.Contains(j.DeviceFingerprint))
                         .Select(j => new { Hash = j.DeviceFingerprint!, j.UserId }).Distinct().ToListAsync(ct))
                Add(r.Hash, r.UserId);
            foreach (var r in await _db.AppEvents.AsNoTracking()
                         .Where(e => e.DeviceHash != null && list.Contains(e.DeviceHash))
                         .Select(e => new { Hash = e.DeviceHash!, e.UserId }).Distinct().ToListAsync(ct))
                Add(r.Hash, r.UserId);
            foreach (var r in await _db.WebEvents.AsNoTracking()
                         .Where(e => e.UserId != null && e.DeviceHash != null && list.Contains(e.DeviceHash))
                         .Select(e => new { Hash = e.DeviceHash!, UserId = e.UserId!.Value }).Distinct().ToListAsync(ct))
                Add(r.Hash, r.UserId);
        }

        var shared = users.Values.Where(s => s.Count > 1).ToList();
        if (shared.Count == 0)
            return 0;

        var ids = shared.SelectMany(s => s).Distinct().ToList();
        var people = new Dictionary<Guid, (string Name, DateTime CreatedAt)>();
        foreach (var chunk in ids.Chunk(Chunk))
        {
            var list = chunk.ToList();
            foreach (var u in await _db.Users.AsNoTracking()
                         .Where(u => list.Contains(u.Id) && u.Role != UserRole.Admin && !u.IsInternal)
                         .Select(u => new { u.Id, u.FullName, u.CreatedAt }).ToListAsync(ct))
                people[u.Id] = (u.FullName, u.CreatedAt);
        }

        var pairs = new HashSet<(Guid Newer, Guid Older)>();
        foreach (var set in shared)
        {
            var accounts = set.Where(people.ContainsKey).OrderBy(id => people[id].CreatedAt).ThenBy(id => id).ToList();
            for (var i = 1; i < accounts.Count; i++)
                for (var j = i - 1; j >= Math.Max(0, i - OlderPerAccount); j--)
                    pairs.Add((accounts[i], accounts[j]));
        }
        if (pairs.Count == 0)
            return 0;

        var newer = pairs.Select(p => p.Newer).Distinct().ToList();
        var known = new HashSet<(Guid, Guid)>();
        foreach (var chunk in newer.Chunk(Chunk))
        {
            var list = chunk.ToList();
            foreach (var f in await _db.SharedDeviceFlags.AsNoTracking().Where(f => list.Contains(f.UserId))
                         .Select(f => new { f.UserId, f.OtherUserId }).ToListAsync(ct))
                known.Add((f.UserId, f.OtherUserId));
        }

        var alertSince = now.AddHours(-Math.Max(0, _settings.AlertWithinHours));
        var added = new List<SharedDeviceFlag>();
        foreach (var (n, o) in pairs.Where(p => !known.Contains(p)))
            added.Add(SharedDeviceFlag.Raise(n, o, SharedDeviceRules.SameName(people[n].Name, people[o].Name),
                quiet: people[n].CreatedAt < alertSince, now));
        if (added.Count == 0)
            return 0;

        _db.SharedDeviceFlags.AddRange(added);
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Another look saved some of these first: they are flagged either way. Leave the rest for the next look.
            foreach (var f in added)
                _db.SharedDeviceFlags.Entry(f).State = EntityState.Detached;
            return 0;
        }
        return added.Count;
    }

    /// <summary>Claims each flag before telling anyone, so a flag is told once even if two looks overlap.</summary>
    private async Task<int> AlertAsync(DateTime now, CancellationToken ct)
    {
        var waiting = await _db.SharedDeviceFlags.AsNoTracking()
            .Where(f => f.NotifiedAtUtc == null && !f.Quiet)
            .OrderBy(f => f.DetectedAtUtc).Take(50)
            .Select(f => new { f.Id, f.UserId, f.OtherUserId, f.SameName })
            .ToListAsync(ct);
        if (waiting.Count == 0)
            return 0;

        var claimed = new List<(Guid UserId, Guid OtherUserId, bool SameName)>();
        foreach (var f in waiting)
        {
            var won = await _db.SharedDeviceFlags
                .Where(x => x.Id == f.Id && x.NotifiedAtUtc == null)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.NotifiedAtUtc, now), ct);
            if (won == 1)
                claimed.Add((f.UserId, f.OtherUserId, f.SameName));
        }
        if (claimed.Count == 0)
            return 0;

        var ids = claimed.SelectMany(c => new[] { c.UserId, c.OtherUserId }).Distinct().ToList();
        var names = await _db.Users.AsNoTracking().Where(u => ids.Contains(u.Id))
            .Select(u => new { u.Id, u.FullName }).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);

        var accounts = claimed.GroupBy(c => c.UserId)
            .Select(g => new SameDeviceAccount(
                g.Key,
                names.GetValueOrDefault(g.Key),
                names.GetValueOrDefault(g.First().OtherUserId),
                g.Count(),
                g.Any(c => c.SameName)))
            .ToList();

        var forConsole = accounts.Count <= OneByOne
            ? accounts.Select(a => SharedDeviceAlertCopy.NewAccount(a, hideNames: false)).ToList()
            : [SharedDeviceAlertCopy.Several(accounts.Count, accounts.Count(a => a.SameName))];

        if (_push is not null)
            foreach (var push in forConsole)
                await AdminConsolePush.SendToAdminsAsync(_db, _push, push, ct);

        if (_phones is not null)
        {
            var phones = await AdminAlertDevices.ReadAsync(AdminAlertDevices.Query(_db), _db, ct);
            foreach (var group in phones.GroupBy(p => p.HideNames))
            {
                var tokens = group.Select(p => p.Token).ToList();
                var pushes = accounts.Count <= OneByOne
                    ? accounts.Select(a => SharedDeviceAlertCopy.NewAccount(a, group.Key)).ToList()
                    : [SharedDeviceAlertCopy.Several(accounts.Count, accounts.Count(a => a.SameName))];
                foreach (var push in pushes)
                    await _phones.SendToDevicesAsync(tokens, new PushMessage(
                        push.Title, push.Body, new Dictionary<string, string> { ["kind"] = "signups" },
                        Sound: "default", ChannelId: "admin-activity", TimeToLiveSeconds: 3600), ct);
            }
        }
        return accounts.Count;
    }
}

/// <summary>A new account and the other accounts on its device, as the alert names them.</summary>
public sealed record SameDeviceAccount(Guid UserId, string? Name, string? OtherName, int Others, bool SameName);

/// <summary>The same-device alerts' words (title ≤ 40, line ≤ 90, as a phone shows them); each opens the account.</summary>
public static class SharedDeviceAlertCopy
{
    public static WebPushNotification NewAccount(SameDeviceAccount a, bool hideNames)
    {
        var title = a.SameName ? "Same name, same device: new account" : "New account on a used device";
        string body;
        if (hideNames)
            body = a.Others == 1
                ? "A new account signed up on a phone or browser another account uses."
                : $"A new account signed up on a phone or browser {a.Others} other accounts use.";
        else
        {
            var who = Clip(a.Name, "A new account");
            body = a.Others == 1
                ? $"{who} signed up on a device {Clip(a.OtherName, "another account")} already uses."
                : $"{who} signed up on a device {a.Others} other accounts already use.";
        }
        return new WebPushNotification(title, Fit(body, 90), $"nf-same-device-{a.UserId}", $"/users/{a.UserId}", "signups");
    }

    public static WebPushNotification Several(int count, int sameName)
        => new($"{count} new accounts on used devices",
            sameName > 0
                ? $"Each signed up on a phone or browser another account uses; {sameName} with the same name."
                : "Each signed up on a phone or browser another account uses. Check they’re real people.",
            "nf-same-device", "/users", "signups");

    private static string Clip(string? name, string fallback)
    {
        if (string.IsNullOrWhiteSpace(name))
            return fallback;
        var trimmed = name.Trim();
        return trimmed.Length <= 24 ? trimmed : trimmed[..23] + "…";
    }

    private static string Fit(string line, int max) => line.Length <= max ? line : line[..(max - 1)] + "…";
}

/// <summary>Another account on this account's phone or browser, for the console's account page.</summary>
/// <param name="Status">"active", "suspended" or "closed", so the console offers Suspend only where it would do something.</param>
public sealed record AdminSameDeviceAccountDto(
    Guid UserId, string FullName, string Email, DateTime JoinedAtUtc, bool SameName, bool Newer, DateTime DetectedAtUtc,
    string Status);

/// <summary>The accounts flagged on the same device as <paramref name="UserId"/>, either side of the pair.</summary>
public sealed record GetSameDeviceAccountsQuery(Guid UserId) : IRequest<Result<IReadOnlyList<AdminSameDeviceAccountDto>>>;

public sealed class GetSameDeviceAccountsQueryHandler
    : IRequestHandler<GetSameDeviceAccountsQuery, Result<IReadOnlyList<AdminSameDeviceAccountDto>>>
{
    private readonly IApplicationDbContext _db;

    public GetSameDeviceAccountsQueryHandler(IApplicationDbContext db) => _db = db;

    public async Task<Result<IReadOnlyList<AdminSameDeviceAccountDto>>> Handle(GetSameDeviceAccountsQuery request, CancellationToken ct)
    {
        var flags = await _db.SharedDeviceFlags.AsNoTracking()
            .Where(f => f.UserId == request.UserId || f.OtherUserId == request.UserId)
            .OrderByDescending(f => f.DetectedAtUtc).Take(100)
            .Select(f => new { f.UserId, f.OtherUserId, f.SameName, f.DetectedAtUtc })
            .ToListAsync(ct);
        var others = flags.Select(f => f.UserId == request.UserId ? f.OtherUserId : f.UserId).Distinct().ToList();
        var users = await _db.Users.AsNoTracking().Where(u => others.Contains(u.Id))
            .Select(u => new { u.Id, u.FullName, u.Email, u.CreatedAt, u.IsActive, u.ClosedAtUtc })
            .ToDictionaryAsync(u => u.Id, ct);

        IReadOnlyList<AdminSameDeviceAccountDto> list = flags
            .Select(f => (Flag: f, Other: f.UserId == request.UserId ? f.OtherUserId : f.UserId))
            .Where(x => users.ContainsKey(x.Other))
            .GroupBy(x => x.Other)
            .Select(g => g.First())
            .Select(x => new AdminSameDeviceAccountDto(
                x.Other, users[x.Other].FullName, users[x.Other].Email, users[x.Other].CreatedAt,
                x.Flag.SameName, x.Flag.OtherUserId == request.UserId, x.Flag.DetectedAtUtc,
                users[x.Other].ClosedAtUtc is not null ? "closed" : users[x.Other].IsActive ? "active" : "suspended"))
            .OrderByDescending(d => d.JoinedAtUtc)
            .ToList();
        return Result.Success(list);
    }
}
