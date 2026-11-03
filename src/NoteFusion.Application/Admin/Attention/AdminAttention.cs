using System.Text.Json;
using System.Collections.Concurrent;
using System.Linq.Expressions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Admin.Attention;

/// <summary>
/// What waits for an admin, as the console's nav badges show it: videos ready for someone to post (on the Social page, or
/// a TikTok draft in TikTok's inbox), feedback that needs an answer since they last opened Feedback, and mail since they
/// last opened Mail. (Support's own badge is <c>GET /api/admin/support/unread</c>.)
/// </summary>
public sealed record AdminAttentionDto(int SocialReady, int FeedbackNew, int MailNew, int AdvisorNew = 0, AdvisorDigestDto? Advisor = null);

/// <summary>
/// The Advisor's latest brief while this admin has not opened the Advisor since it was written (and it is under
/// <see cref="AdminAttentionRules.BriefFresh"/> old): what the console's entry card and the notification say.
/// </summary>
public sealed record AdvisorDigestDto(
    DateTime BriefAtUtc,
    string Headline,
    string Summary,
    IReadOnlyList<Advisor.AdvisorActionDto> Actions,
    int FollowUpCount,
    IReadOnlyList<string> FollowUpNames);

/// <summary>Which feedback wants an answer from a person, and the window the badges look back over.</summary>
public static class AdminAttentionRules
{
    /// <summary>
    /// A message, or a rating of three stars or fewer and a transcription called off or close that came with words: something
    /// someone wrote that wants a reply. A star with no words, "not now" and "where did you hear about us" never do.
    /// </summary>
    public static readonly Expression<Func<UserFeedback, bool>> NeedsAnswer = f =>
        f.Kind == UserFeedback.FeedbackKind
        || ((f.Kind == UserFeedback.RatingKind || f.Kind == UserFeedback.TranscriptionKind)
            && f.Rating != null && f.Rating <= 3 && f.Message != null && f.Message != "");

    /// <summary><see cref="NeedsAnswer"/> for a row in hand.</summary>
    public static readonly Func<UserFeedback, bool> WantsAnswer = NeedsAnswer.Compile();

    /// <summary>An admin who has never opened the page is shown what came in this long ago and since.</summary>
    public static readonly TimeSpan FirstLook = TimeSpan.FromDays(7);

    /// <summary>A TikTok draft still in TikTok's inbox counts for this long; older ones were left there on purpose.</summary>
    public static readonly TimeSpan InboxDraftFor = TimeSpan.FromDays(7);

    /// <summary>The console's live notice when one of the badges' counts changes (beside "support" and "inbox").</summary>
    public const string FeedEvent = "attention";

    /// <summary>A brief older than this is no longer news: the card and badge leave it for the page.</summary>
    public static readonly TimeSpan BriefFresh = TimeSpan.FromDays(2);

    /// <summary>The actions the entry card lists.</summary>
    public const int DigestActions = 3;

    /// <summary>Videos waiting for a person: made ready on the Social page, or a TikTok draft sent to TikTok's inbox lately.</summary>
    public static Task<int> SocialReadyAsync(IApplicationDbContext db, DateTime now, CancellationToken ct)
    {
        var since = now - InboxDraftFor;
        return db.SocialPosts.CountAsync(p => p.RemovedAtUtc == null && (
            (p.CancelledAtUtc == null && p.MediaDeletedAtUtc == null && !p.Targets.Any())
            || p.Targets.Any(t => t.Platform == SocialPlatform.TikTok && t.Status == SocialTargetStatus.InInbox && t.DoneAtUtc > since)), ct);
    }
}

/// <summary>
/// The newest inbound emails the inbox watch has seen (it reads Resend every minute), kept in memory so the Mail badge
/// asks Resend nothing. Empty until the first look after a start.
/// </summary>
public interface IAdminInboxNewest
{
    void Note(IEnumerable<(Guid Id, DateTime ReceivedAt)> emails);

    int CountAfter(DateTime utc);
}

/// <summary>The in-memory <see cref="IAdminInboxNewest"/>: the newest <see cref="Keep"/> emails by when they arrived.</summary>
public sealed class InMemoryAdminInboxNewest : IAdminInboxNewest
{
    public const int Keep = 100;

    private readonly ConcurrentDictionary<Guid, DateTime> _emails = new();

    public void Note(IEnumerable<(Guid Id, DateTime ReceivedAt)> emails)
    {
        foreach (var (id, at) in emails)
            _emails[id] = at;
        if (_emails.Count > Keep)
            foreach (var old in _emails.OrderByDescending(e => e.Value).Skip(Keep).Select(e => e.Key).ToList())
                _emails.TryRemove(old, out _);
    }

    public int CountAfter(DateTime utc) => _emails.Values.Count(at => at > utc);
}

/// <summary><c>GET /api/admin/attention</c>: the caller's badges.</summary>
public sealed record GetAdminAttentionQuery : IRequest<Result<AdminAttentionDto>>;

public sealed class GetAdminAttentionQueryHandler : IRequestHandler<GetAdminAttentionQuery, Result<AdminAttentionDto>>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly IApplicationDbContext _db;
    private readonly ICurrentUser _caller;
    private readonly IDateTimeProvider _clock;
    private readonly IAdminInboxNewest _mail;

    public GetAdminAttentionQueryHandler(IApplicationDbContext db, ICurrentUser caller, IDateTimeProvider clock, IAdminInboxNewest mail)
    {
        _db = db;
        _caller = caller;
        _clock = clock;
        _mail = mail;
    }

    public async Task<Result<AdminAttentionDto>> Handle(GetAdminAttentionQuery request, CancellationToken ct)
    {
        if (_caller.UserId is not { } adminId)
            return AdminErrors.NotAuthenticated;
        var now = _clock.UtcNow;
        var seen = await _db.AdminSeen.AsNoTracking().Where(s => s.AdminId == adminId)
            .ToDictionaryAsync(s => s.Area, s => s.SeenAtUtc, ct);
        var firstLook = now - AdminAttentionRules.FirstLook;
        var feedbackSince = seen.TryGetValue(AdminSeen.Feedback, out var f) ? f : firstLook;
        var mailSince = seen.TryGetValue(AdminSeen.Mail, out var m) ? m : firstLook;

        // Someone's own words to us: never an admin's or the team's own testing.
        var real = _db.Users.Where(u => u.Role != UserRole.Admin && !u.IsInternal).Select(u => u.Id);
        var feedback = await _db.UserFeedback.Where(AdminAttentionRules.NeedsAnswer)
            .CountAsync(x => x.CreatedAtUtc > feedbackSince && real.Contains(x.UserId), ct);

        // The Advisor's newest brief, unread while this admin has not opened the Advisor since it was written.
        var briefSince = seen.TryGetValue(AdminSeen.Advisor, out var a) && a > now - AdminAttentionRules.BriefFresh
            ? a
            : now - AdminAttentionRules.BriefFresh;
        var brief = await _db.AdvisorNotes.AsNoTracking()
            .Where(n => n.Kind == AdvisorNoteKind.Brief && n.CreatedAtUtc > briefSince)
            .OrderByDescending(n => n.CreatedAtUtc).Select(n => new { n.Json, n.CreatedAtUtc }).FirstOrDefaultAsync(ct);
        AdvisorDigestDto? digest = null;
        if (brief is not null)
        {
            try
            {
                if (JsonSerializer.Deserialize<Advisor.AdvisorBriefDto>(brief.Json, Json) is { } b)
                    digest = new AdvisorDigestDto(brief.CreatedAtUtc, b.Headline, b.Summary,
                        b.Actions.Take(AdminAttentionRules.DigestActions).ToList(), b.FollowUpCount ?? 0, b.FollowUpNames ?? []);
            }
            catch (JsonException)
            {
                // A brief that cannot be read is no news; the page says what it can.
            }
        }

        return new AdminAttentionDto(await AdminAttentionRules.SocialReadyAsync(_db, now, ct), feedback, _mail.CountAfter(mailSince),
            digest is null ? 0 : Math.Max(1, digest.FollowUpCount), digest);
    }
}

/// <summary><c>POST /api/admin/attention/{area}/seen</c>: the caller opened Feedback, Mail or the Advisor, so its badge clears.</summary>
public sealed record MarkAdminSeenCommand(string Area) : IRequest<Result>;

public sealed class MarkAdminSeenCommandHandler : IRequestHandler<MarkAdminSeenCommand, Result>
{
    private readonly IApplicationDbContext _db;
    private readonly ICurrentUser _caller;
    private readonly IDateTimeProvider _clock;

    public MarkAdminSeenCommandHandler(IApplicationDbContext db, ICurrentUser caller, IDateTimeProvider clock)
    {
        _db = db;
        _caller = caller;
        _clock = clock;
    }

    public async Task<Result> Handle(MarkAdminSeenCommand request, CancellationToken ct)
    {
        if (_caller.UserId is not { } adminId)
            return AdminErrors.NotAuthenticated;
        var area = (request.Area ?? "").Trim().ToLowerInvariant();
        if (!AdminSeen.Areas.Contains(area))
            return Error.Validation("ADMIN_SEEN_AREA", "That page has no unread badge.");
        var now = _clock.UtcNow;
        var row = await _db.AdminSeen.FirstOrDefaultAsync(s => s.AdminId == adminId && s.Area == area, ct);
        if (row is null)
            _db.AdminSeen.Add(AdminSeen.For(adminId, area, now));
        else
            row.Saw(now);
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException) when (row is null)
        {
            // Two tabs marked it at once: the other one's row stands, a moment apart.
        }
        return Result.Success();
    }
}
