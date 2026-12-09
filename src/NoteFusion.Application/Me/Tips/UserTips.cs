using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Admin.Advisor;
using NoteFusion.Application.Billing;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Transcriptions;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.WhatsApp;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Me.Tips;

/// <summary>
/// Home's one suggestion for this account. <paramref name="Key"/> names what it is about (a job, a sheet, a week, a
/// month), so a client that was told "not this one" (×) can leave it out until the key changes.
/// </summary>
/// <param name="Target">
/// Where the action goes: "record", "sheet" (with <paramref name="SheetId"/>), "practice" or "library"; or, only to a
/// client that asked for it (<see cref="UserTipTargets"/>), "whatsapp" (with <paramref name="Url"/>, the chat to open).
/// </param>
public sealed record UserTipDto(string Key, string Title, string Body, string Action, string Target, Guid? SheetId = null, string? Url = null);

/// <summary>
/// Targets a client must say it can act on (<c>GET /api/me/tip?targets=whatsapp</c>) before a tip with one is chosen for
/// it: shipped apps draw no card for a target they do not know, and the tip would take the place of one they could show.
/// </summary>
public static class UserTipTargets
{
    public const string WhatsApp = "whatsapp";

    /// <summary>The targets named in <paramref name="query"/> (comma separated), the known ones only.</summary>
    public static IReadOnlyList<string> Parse(string? query)
        => (query ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(t => t.ToLowerInvariant()).Where(t => t == WhatsApp).Distinct().ToList();
}

/// <summary><c>GET /api/me/tip</c>: whether "Tips for you" is on, and the tip when there is one to give.</summary>
public sealed record UserTipStateDto(bool Enabled, UserTipDto? Tip);

/// <summary>
/// What the tip is chosen from: the account's own rows as they stand, nothing else. <paramref name="LastFailed"/> is the
/// newest job when it settled without a result in the last <see cref="UserTipRules.RescueDays"/> days.
/// <paramref name="WhatsAppChat"/> is the chat's link when the WhatsApp tip may be given (WhatsApp is set up and the
/// client opens it), else null; <paramref name="WhatsAppLinked"/>, whether a WhatsApp chat is linked to the account.
/// <paramref name="PayPerSong"/>: pay per song is on (<see cref="PricingSettings"/>), so the tips speak of the month's free
/// take (<paramref name="FreeTakeAvailable"/>, still to be had) and Unlock this song (<paramref name="SongPrice"/>, one
/// song's price in the account's own set, null when unknown), never of the trial or the week's free one.
/// </summary>
public sealed record TipFacts(
    DateTime Now,
    bool IsPro,
    bool EverSent,
    bool EverFinished,
    (string JobId, string? Code)? LastFailed,
    (Guid Id, string Title)? Waiting,
    int KeptSheets,
    bool HasParts,
    bool Shared,
    bool Practised,
    int TrialRemaining,
    int FreeRemaining,
    bool SentThisWeek,
    DateTime? LastSentUtc,
    string? WhatsAppChat = null,
    bool WhatsAppLinked = false,
    bool PayPerSong = false,
    bool FreeTakeAvailable = false,
    string? SongPrice = null);

/// <summary>
/// The rules, in code from the account's own rows: what happened last first (a failed take to rescue, a sheet waiting
/// to be opened), then the first take, then the week's free one (the month's, while pay per song is on), then WhatsApp (once a sheet has come back, until a
/// chat is linked), then the habits (four parts for Pro alone, whose
/// it is). The habits come in the order the
/// Advisor's measurement says goes with coming back (<see cref="AdvisorDriversReader"/>), and say so when it is sure.
/// </summary>
public static class UserTipRules
{
    public const int RescueDays = 3;

    /// <summary>The WhatsApp tip's key: one thing, once; put away, it stays away (the client stops asking for it).</summary>
    public const string WhatsAppKey = "whatsapp";
    public const int WaitingDays = 7;

    /// <summary>The week's free one (the month's, under pay per song) is offered to someone who transcribed within this many days.</summary>
    public const int WeekWithinDays = 35;

    /// <summary>A habit's measured line is said only for a lift of at least this.</summary>
    public const double SayFromLift = 1.5;

    /// <summary>The habits, each with the Advisor's behaviour it stands for, in the order used while nothing is measured.</summary>
    public static readonly IReadOnlyList<string> Habits = ["practised", "parts", "shared"];

    /// <summary>The first tip that applies, or null: Home shows one card at most.</summary>
    public static UserTipDto? Pick(TipFacts f, IReadOnlyDictionary<string, double>? comesBack = null)
        => Candidates(f, comesBack).FirstOrDefault();

    /// <summary>Every tip the moment allows, highest first.</summary>
    public static IEnumerable<UserTipDto> Candidates(TipFacts f, IReadOnlyDictionary<string, double>? comesBack = null)
    {
        if (f.LastFailed is { } failed)
        {
            yield return failed.Code switch
            {
                JobFailures.LinkRefusedCode => new UserTipDto($"failed:{failed.JobId}", "That song link didn't come through",
                    "YouTube turns some songs away. Play the song and record it here, or upload the audio file: both work every time.",
                    "Record it", "record"),
                TranscriptionJob.LostCode => new UserTipDto($"failed:{failed.JobId}", "Your last one was lost on our side",
                    "That was our fault, not your recording, and it didn't count. Send it once more.",
                    "Try again", "record"),
                _ => new UserTipDto($"failed:{failed.JobId}", "Your last recording didn't come out",
                    "It didn't count. A quiet room, the phone close, and one clear voice or instrument give the best sheet.",
                    "Try again", "record"),
            };
        }

        if (f.Waiting is { } waiting)
            yield return new UserTipDto($"open:{waiting.Id:N}", $"“{Clip(waiting.Title, 32)}” is waiting for you",
                "Open it to read the solfa and the staff, and give it a name so it's kept in your library.",
                "Open it", "sheet", waiting.Id);

        if (!f.EverSent)
        {
            yield return new UserTipDto("first", "Hum the first line of a hymn you love",
                f.PayPerSong && !f.IsPro
                    ? $"Ten seconds is enough. This month's free take shows you its first {PayPerSong.FreeSeconds} seconds in tonic solfa and on the staff."
                    : !f.PayPerSong && f.TrialRemaining > 0
                    ? "Your first transcription has everything Pro has: playback, parts, a whole song of up to six minutes."
                    : "Ten seconds is enough. You'll get it back in tonic solfa and on the staff.",
                "Record now", "record");
            yield break;
        }

        // Pay per song: the month's free take, back on the 1st (UTC). Its push is the week's moment (TipPushRules.KindOf).
        if (f.PayPerSong && !f.IsPro && f.EverFinished && f.FreeTakeAvailable
            && f.LastSentUtc is { } lastTake && f.Now - lastTake <= TimeSpan.FromDays(WeekWithinDays))
            yield return new UserTipDto($"month:{FreeTier.MonthStart(f.Now):yyyyMM}", "This month's free take is ready",
                $"Its first {PayPerSong.FreeSeconds} seconds are free to read. Unlock this song"
                + (f.SongPrice is { } price ? $" for {price}" : "") + " to read the rest.",
                "Record now", "record");

        if (!f.PayPerSong && !f.IsPro && f.EverFinished && !f.SentThisWeek && f.FreeRemaining > 0 && f.TrialRemaining == 0
            && f.LastSentUtc is { } last && f.Now - last <= TimeSpan.FromDays(WeekWithinDays))
            yield return new UserTipDto($"week:{FreeTier.WeekStart(f.Now):yyyyMMdd}", "This week's free transcription is ready",
                "It comes back every Friday. Hum, sing or record a tune of up to a minute.",
                "Record now", "record");

        if (!f.EverFinished)
            yield break;

        if (f.WhatsAppChat is { } chat && !f.WhatsAppLinked)
            yield return new UserTipDto(WhatsAppKey, "Get your solfa on WhatsApp",
                "Send a voice note to NoteFusion on WhatsApp and the solfa comes back in the chat.",
                "Open WhatsApp", UserTipTargets.WhatsApp, Url: chat);

        var month = f.Now.ToString("yyyy-MM");
        foreach (var habit in InMeasuredOrder(comesBack))
        {
            var measured = comesBack is not null && comesBack.TryGetValue(habit, out var lift) && lift >= SayFromLift
                ? $" People who do come back {Times(lift)} as often."
                : "";
            if (habit == "practised" && !f.Practised)
                yield return new UserTipDto($"practise:{month}", "Two minutes of practice a day",
                    "Sing a short drill and see each note marked, in tune or not." + measured,
                    "Start practising", "practice");
            else if (habit == "parts" && f.IsPro && f.KeptSheets >= 1 && !f.HasParts)
                yield return new UserTipDto($"parts:{month}", "Hear your tune in four parts",
                    "Open a saved sheet and choose Four parts: alto, tenor and bass are written under your tune." + measured,
                    "Open my library", "library");
            else if (habit == "shared" && f.KeptSheets >= 2 && !f.Shared)
                yield return new UserTipDto($"share:{month}", "Send a sheet to your choir",
                    "Share its link: they read the solfa on any phone, with no account needed." + measured,
                    "Open my library", "library");
        }
    }

    /// <summary>The habits the measurement is sure go with coming back, strongest first, then the rest in their usual order.</summary>
    private static IEnumerable<string> InMeasuredOrder(IReadOnlyDictionary<string, double>? comesBack)
        => comesBack is null ? Habits : Habits.OrderByDescending(h => comesBack.GetValueOrDefault(h));

    /// <summary>"about twice", "about 3 times": a lift in words, rounded so it claims no more than it knows.</summary>
    public static string Times(double lift)
    {
        var whole = (int)Math.Min(5, Math.Floor(lift + 0.25));
        return lift < 1.75 ? "about one and a half times" : whole == 2 ? "about twice" : $"about {whole} times";
    }

    /// <summary>
    /// What the Advisor's measurement is sure of, for the tips: each behaviour whose doers came back more often
    /// (<c>clear</c> or <c>likely</c>), with its lift. Empty when it has measured nothing yet or is not sure.
    /// </summary>
    public static IReadOnlyDictionary<string, double> SureOf(AdvisorDriversDto? drivers)
        => drivers?.Outcomes.FirstOrDefault(o => o.Key == AdvisorDriverMath.Stayed)?.Drivers
               .Where(d => d.Strength is "clear" or "likely" && d.Direction == "more" && d.Lift is not null)
               .ToDictionary(d => d.Key, d => d.Lift!.Value)
           ?? [];

    private static string Clip(string s, int max) => s.Length <= max ? s : s[..(max - 1)].TrimEnd() + "…";
}

/// <summary>
/// Reads <see cref="TipFacts"/> for one account: its newest job, its sheets, whether it ever practised, and for a free
/// account what it may still transcribe. <paramref name="device"/> is the phone asking (null from a worker, where only
/// the account and its inbox are counted, and the trial, which wants a device, reads as none left).
/// <paramref name="whatsAppChat"/>: the chat's link when the WhatsApp tip may be offered at all, else null (and the
/// contacts are not read).
/// </summary>
public static class UserTipFacts
{
    private const int SheetsRead = 500;

    public static async Task<TipFacts> ReadAsync(
        IApplicationDbContext db, IDateTimeProvider clock, Guid userId, string? country, string? device, CancellationToken ct,
        string? whatsAppChat = null, bool payPerSong = false)
    {
        var now = clock.UtcNow;
        // A written song's reading (MusicSongId) is not a take they sent: its failure has no recording tips.
        var last = await db.TranscriptionJobs.AsNoTracking().Where(j => j.UserId == userId && j.MusicSongId == null)
            .OrderByDescending(j => j.CreatedAtUtc)
            .Select(j => new { j.JobId, j.CreatedAtUtc, j.FailureCode, Failed = j.SettledAtUtc != null && j.ResultJson == null })
            .FirstOrDefaultAsync(ct);
        var everFinished = last is not null && await db.TranscriptionJobs.AnyAsync(j => j.UserId == userId && j.ResultJson != null, ct);
        var waitingSince = now.AddDays(-UserTipRules.WaitingDays);
        var waiting = await db.Transcriptions.AsNoTracking()
            .Where(t => t.UserId == userId && t.SavedAutomatically && t.OpenedAtUtc == null && t.CreatedAtUtc > waitingSince)
            .OrderByDescending(t => t.CreatedAtUtc).Select(t => new { t.Id, t.Title }).FirstOrDefaultAsync(ct);
        var sheets = await db.Transcriptions.AsNoTracking().Where(t => t.UserId == userId)
            .OrderByDescending(t => t.CreatedAtUtc).Take(SheetsRead)
            .Select(t => new
            {
                Kept = !t.SavedAutomatically || t.OpenedAtUtc != null,
                Parts = t.PartsMusicXml != null,
                Shared = t.ShareToken != null || t.ChoirId != null,
            })
            .ToListAsync(ct);
        var shared = sheets.Any(s => s.Shared) || await db.FolderShares.AnyAsync(f => f.UserId == userId, ct);
        var practised = await db.PracticeSessions.AnyAsync(p => p.UserId == userId, ct);
        var isPro = await ProStatus.IsProAsync(db, clock, userId, ct);
        var allowance = isPro ? null : await TrialUsage.ReadAsync(db, userId, device, country, now, ct);
        var freeTake = payPerSong && !isPro ? await TrialUsage.ReadFreeTakeAsync(db, userId, device, now, ct) : null;
        var songPrice = freeTake is null ? null : (await AccountPrices.ReadAsync(db, userId, ct)).Song;
        var weekStart = FreeTier.WeekStart(now);
        var whatsAppLinked = whatsAppChat is not null && await db.WhatsAppContacts.AnyAsync(c => c.UserId == userId, ct);

        return new TipFacts(
            now,
            isPro,
            EverSent: last is not null,
            EverFinished: everFinished,
            LastFailed: last is { Failed: true } && now - last.CreatedAtUtc <= TimeSpan.FromDays(UserTipRules.RescueDays)
                ? (last.JobId, last.FailureCode)
                : null,
            Waiting: waiting is null ? null : (waiting.Id, waiting.Title),
            KeptSheets: sheets.Count(s => s.Kept),
            HasParts: sheets.Any(s => s.Parts),
            Shared: shared,
            Practised: practised,
            TrialRemaining: allowance?.TrialRemaining ?? 0,
            FreeRemaining: allowance?.FreeRemaining ?? 0,
            SentThisWeek: last is not null && last.CreatedAtUtc >= weekStart,
            LastSentUtc: last?.CreatedAtUtc,
            WhatsAppChat: whatsAppChat,
            WhatsAppLinked: whatsAppLinked,
            PayPerSong: payPerSong,
            FreeTakeAvailable: freeTake?.Available ?? false,
            SongPrice: songPrice);
    }

    /// <summary>The chat's link when WhatsApp is set up and the asker can open it, else null.</summary>
    public static string? WhatsAppChatFor(WhatsAppSettings settings, IReadOnlyCollection<string>? targets)
        => settings.Ready && targets is not null && targets.Contains(UserTipTargets.WhatsApp) ? settings.ChatUrl : null;
}

/// <param name="Targets">The targets beyond the first four this client can act on (<see cref="UserTipTargets"/>).</param>
public sealed record GetMyTipQuery(IReadOnlyList<string>? Targets = null) : IRequest<Result<UserTipStateDto>>;

/// <summary><c>PUT /api/me/tip</c>: turns "Tips for you" on or off for the account, everywhere it signs in.</summary>
/// <param name="Targets">As <see cref="GetMyTipQuery.Targets"/>, for the tip the answer carries.</param>
public sealed record SetMyTipsCommand(bool Enabled, IReadOnlyList<string>? Targets = null) : IRequest<Result<UserTipStateDto>>;

public sealed class UserTipHandlers :
    IRequestHandler<GetMyTipQuery, Result<UserTipStateDto>>,
    IRequestHandler<SetMyTipsCommand, Result<UserTipStateDto>>
{
    private readonly IApplicationDbContext _db;
    private readonly ICurrentUser _user;
    private readonly IDateTimeProvider _clock;
    private readonly IDeviceFingerprint _device;
    private readonly AdvisorDriversCache _drivers;
    private readonly WhatsAppSettings _whatsApp;
    private readonly bool _payPerSong;

    public UserTipHandlers(
        IApplicationDbContext db, ICurrentUser user, IDateTimeProvider clock, IDeviceFingerprint device, AdvisorDriversCache drivers,
        WhatsAppSettings whatsApp, PricingSettings? pricing = null)
    {
        _payPerSong = (pricing ?? new PricingSettings()).PayPerSong;
        _db = db;
        _user = user;
        _clock = clock;
        _device = device;
        _drivers = drivers;
        _whatsApp = whatsApp;
    }

    public async Task<Result<UserTipStateDto>> Handle(GetMyTipQuery request, CancellationToken ct)
    {
        if (_user.UserId is not { } userId)
            return UserErrors.NotFound;
        var account = await _db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => new { u.TipsOff, u.Country }).FirstOrDefaultAsync(ct);
        if (account is null)
            return UserErrors.NotFound;
        if (account.TipsOff)
            return new UserTipStateDto(false, null);

        var now = _clock.UtcNow;
        var facts = await UserTipFacts.ReadAsync(_db, _clock, userId, account.Country, _device.Current, ct,
            UserTipFacts.WhatsAppChatFor(_whatsApp, request.Targets), _payPerSong);
        // What is already measured, never a fresh read: a person's Home does not wait on the Advisor's three months of rows.
        return new UserTipStateDto(true, UserTipRules.Pick(facts, UserTipRules.SureOf(_drivers.Get(now))));
    }

    public async Task<Result<UserTipStateDto>> Handle(SetMyTipsCommand request, CancellationToken ct)
    {
        if (_user.UserId is not { } userId || await _db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct) is not { } user)
            return UserErrors.NotFound;
        user.SetTips(request.Enabled);
        await _db.SaveChangesAsync(ct);
        return request.Enabled ? await Handle(new GetMyTipQuery(request.Targets), ct) : new UserTipStateDto(false, null);
    }
}
