using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Activity.Dtos;
using NoteFusion.Application.Activity;
using NoteFusion.Application.Analytics.Dtos;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Activity.Queries;

/// <summary>
/// The full user activity feed behind the overview's "Recent activity" panel, newest first and paged:
/// sign-ups, every sign-in, every transcription asked for, saved sheets, payments, what accounts did as the server saw
/// it (<see cref="UserActivity"/>: renames, deletes, folders, choirs, checkouts, practice, settings), what they did in
/// the phone app (<see cref="AppEvent"/>) and on the website. <paramref name="Kind"/> narrows it to one of <see cref="Kinds"/>;
/// <paramref name="Search"/> to accounts whose name or email holds it (or <paramref name="UserId"/> to one), the window to
/// <paramref name="FromUtc"/>..<paramref name="ToUtc"/>, and <paramref name="Client"/> ("phone" or "web") to what was done there.
/// </summary>
/// <remarks>
/// The sources are separate tables, so each is read newest-first up to the end of the requested page
/// and the merge is paged in memory. That is exact for the order and bounded by <see cref="MaxDepth"/>
/// rows per source, far past how deep anyone pages a feed.
/// </remarks>
public sealed record GetActivityFeedQuery(
    int Page = 1, int PageSize = 30, string? Kind = null, string? Search = null, Guid? UserId = null,
    DateTime? FromUtc = null, DateTime? ToUtc = null, string? Client = null)
    : IRequest<Result<PagedResultDto<FeedItemDto>>>
{
    public const int MaxPageSize = 100;
    public const int MaxDepth = 3000;
    public static readonly string[] Kinds = ["signup", "login", "transcription", "saved", "payment", "activity", "app", "action"];
}

public sealed class GetActivityFeedQueryHandler : IRequestHandler<GetActivityFeedQuery, Result<PagedResultDto<FeedItemDto>>>
{
    private readonly IApplicationDbContext _db;

    public GetActivityFeedQueryHandler(IApplicationDbContext db) => _db = db;

    public async Task<Result<PagedResultDto<FeedItemDto>>> Handle(GetActivityFeedQuery request, CancellationToken ct)
    {
        var pageSize = Math.Clamp(request.PageSize, 1, GetActivityFeedQuery.MaxPageSize);
        var page = Math.Clamp(request.Page, 1, Math.Max(1, GetActivityFeedQuery.MaxDepth / pageSize));
        var depth = page * pageSize;
        bool Wants(string kind) => string.IsNullOrWhiteSpace(request.Kind) || request.Kind == kind;

        // Filters, each applied to every source that knows it. `who`: the accounts searched for; null, everyone.
        IQueryable<Guid>? who = null;
        if (request.UserId is { } oneUser)
            who = _db.RealUsers().Where(u => u.Id == oneUser).Select(u => u.Id);
        else if (request.Search?.Trim().ToLowerInvariant() is { Length: > 0 } search)
            who = _db.RealUsers()
                .Where(u => u.Email.ToLower().Contains(search) || u.FullName.ToLower().Contains(search))
                .Select(u => u.Id);
        var from = request.FromUtc ?? DateTime.MinValue;
        var to = request.ToUtc ?? DateTime.MaxValue;
        var client = request.Client?.Trim().ToLowerInvariant() switch { "phone" => "phone", "web" => "web", _ => null };

        var rows = new List<(DateTime At, string Kind, Guid? UserId, string Title, string? Detail, string Tone)>();
        var total = 0;

        if (Wants("signup"))
        {
            var signups = _db.RealUsers().Where(u => u.CreatedAt >= from && u.CreatedAt < to);
            if (who is not null) signups = signups.Where(u => who.Contains(u.Id));
            if (client is not null) signups = signups.Where(u => u.SignupSource == (client == "phone" ? "mobile" : "web"));
            total += await signups.CountAsync(ct);
            rows.AddRange((await signups.AsNoTracking().OrderByDescending(u => u.CreatedAt).Take(depth)
                    .Select(u => new { u.CreatedAt, u.Id, u.SignupSource }).ToListAsync(ct))
                .Select(u => (u.CreatedAt, "signup", (Guid?)u.Id, "Signed up",
                    u.SignupSource == null ? null : $"from the {u.SignupSource}", "ok")));
        }

        if (Wants("login"))
        {
            // Every sign-in, as the server recorded it (a token refresh is not one).
            var signIns = Filter(_db.RealActivities().Where(a => a.Name == UserActivity.SignIn));
            total += await signIns.CountAsync(ct);
            rows.AddRange((await signIns.AsNoTracking().OrderByDescending(a => a.OccurredAtUtc).Take(depth)
                    .Select(a => new { a.OccurredAtUtc, a.UserId, a.Detail, a.Client }).ToListAsync(ct))
                .Select(a => (a.OccurredAtUtc, "login", (Guid?)a.UserId, "Signed in", ActivityNames.DetailLine(a.Detail, a.Client), "ok")));
        }

        if (Wants("transcription"))
        {
            var logs = _db.RealLogs().Where(l => l.CreatedAtUtc >= from && l.CreatedAtUtc < to);
            if (who is not null) logs = logs.Where(l => l.UserId != null && who.Contains(l.UserId.Value));
            if (client is not null) logs = logs.Where(l => l.Client == (client == "phone" ? "app" : "web"));
            total += await logs.CountAsync(ct);
            rows.AddRange((await logs.AsNoTracking().OrderByDescending(l => l.CreatedAtUtc).Take(depth).ToListAsync(ct))
                .Select(l => (l.CreatedAtUtc, "transcription", l.UserId,
                    (l.Origin == TranscriptionLog.PreviewOrigin ? "Free preview: " : "Transcribed ")
                        + (l.Kind == "link" ? l.SongTitle ?? l.LinkUrl ?? "a song link" : l.FileName ?? "a recording"),
                    (string?)(l.Status switch
                    {
                        TranscriptionLog.Done => l.DetectedKey is null ? "done" : $"done · {l.DetectedKey}, {l.DetectedTempo} BPM",
                        TranscriptionLog.Failed => $"failed · {l.FailureReason}",
                        TranscriptionLog.Refused => $"refused · {l.FailureReason}",
                        _ => "in progress"
                    }),
                    l.Status is TranscriptionLog.Failed or TranscriptionLog.Refused ? "error" : l.UsedStorePreview ? "warn" : "ok")));
        }

        // A saved sheet does not say where it was saved, so a client filter leaves sheets out.
        if (Wants("saved") && client is null)
        {
            var sheets = _db.RealSheets().Where(t => t.CreatedAtUtc >= from && t.CreatedAtUtc < to);
            if (who is not null) sheets = sheets.Where(t => who.Contains(t.UserId));
            total += await sheets.CountAsync(ct);
            rows.AddRange((await sheets.AsNoTracking().OrderByDescending(t => t.CreatedAtUtc).Take(depth)
                    .Select(t => new { t.CreatedAtUtc, t.UserId, t.Title }).ToListAsync(ct))
                .Select(t => (t.CreatedAtUtc, "saved", (Guid?)t.UserId, $"Saved “{t.Title}”", (string?)null, "ok")));
        }

        if (Wants("payment"))
        {
            var payments = _db.RealPayments().Where(p => (p.Status == PaymentStatus.Completed || p.Status == PaymentStatus.Failed)
                                                        && p.UpdatedAtUtc >= from && p.UpdatedAtUtc < to);
            if (who is not null) payments = payments.Where(p => who.Contains(p.UserId));
            if (client is not null) payments = payments.Where(p => p.Client == (client == "phone" ? CheckoutClient.Phone : CheckoutClient.Web));
            total += await payments.CountAsync(ct);
            rows.AddRange((await payments.AsNoTracking().OrderByDescending(p => p.UpdatedAtUtc).Take(depth)
                    .Select(p => new { p.UpdatedAtUtc, p.UserId, p.Status, p.AmountMinor, p.Currency, p.Provider, p.FailureReason }).ToListAsync(ct))
                .Select(p => (p.UpdatedAtUtc, "payment", (Guid?)p.UserId,
                    p.Status == PaymentStatus.Completed ? "Payment received" : "Payment failed",
                    (string?)($"{p.Currency} {p.AmountMinor / 100m:#,0.00} via {p.Provider}"
                        + (p.FailureReason is null ? "" : $" · {p.FailureReason}")),
                    p.Status == PaymentStatus.Completed ? "ok" : "error")));
        }

        if (Wants("activity"))
        {
            // What accounts did as the server saw it, sign-ups and sign-ins aside (their own kinds above).
            var done = Filter(_db.RealActivities().Where(a => a.Name != UserActivity.SignIn && a.Name != UserActivity.SignUp));
            total += await done.CountAsync(ct);
            rows.AddRange((await done.AsNoTracking().OrderByDescending(a => a.OccurredAtUtc).Take(depth)
                    .Select(a => new { a.OccurredAtUtc, a.UserId, a.Name, a.Detail, a.Client }).ToListAsync(ct))
                .Select(a => (a.OccurredAtUtc, "activity", (Guid?)a.UserId, ActivityNames.TitleOrName(a.Name),
                    ActivityNames.DetailLine(a.Detail, a.Client), ActivityTone(a.Name))));
        }

        if (Wants("app") && client != "web")
        {
            // What they did in the phone app, from its own events (every screen, take, play, save, share, export…).
            // The server's own row stands for an action it records too, so it is not listed twice.
            var twins = ActivityNames.ServerTwinAppEvents;
            var events = _db.RealAppEvents().Where(e => !twins.Contains(e.Name) && e.OccurredAtUtc >= from && e.OccurredAtUtc < to);
            if (who is not null) events = events.Where(e => who.Contains(e.UserId));
            total += await events.CountAsync(ct);
            rows.AddRange((await events.AsNoTracking().OrderByDescending(e => e.OccurredAtUtc).Take(depth)
                    .Select(e => new { e.OccurredAtUtc, e.UserId, e.Name, e.Detail }).ToListAsync(ct))
                .Select(e => (e.OccurredAtUtc, "app", (Guid?)e.UserId, ActivityNames.TitleOrName(e.Name),
                    ActivityNames.DetailLine(e.Detail, "phone"), JourneyTone(e.Name))));
        }

        if (Wants("action") && client != "phone")
        {
            var actions = _db.RealWebEvents().Where(e => e.Kind == WebEvent.Action && e.UserId != null
                                                         && e.OccurredAtUtc >= from && e.OccurredAtUtc < to);
            if (who is not null) actions = actions.Where(e => who.Contains(e.UserId!.Value));
            total += await actions.CountAsync(ct);
            rows.AddRange((await actions.AsNoTracking().OrderByDescending(e => e.OccurredAtUtc).Take(depth)
                    .Select(e => new { e.OccurredAtUtc, e.UserId, e.Name, e.Detail, e.Path }).ToListAsync(ct))
                .Select(e => (e.OccurredAtUtc, "action", e.UserId, e.Name ?? "Action",
                    e.Detail is null ? $"on {e.Path}" : $"{e.Detail} · on {e.Path}", JourneyTone(e.Name))));
        }

        var pageRows = rows.OrderByDescending(r => r.At).Skip((page - 1) * pageSize).Take(pageSize).ToList();

        var userIds = pageRows.Select(r => r.UserId).OfType<Guid>().Distinct().ToList();
        var users = await _db.RealUsers().AsNoTracking().Where(u => userIds.Contains(u.Id))
            .Select(u => new { u.Id, u.FullName, u.Email, u.Country }).ToDictionaryAsync(u => u.Id, ct);

        var items = pageRows.Select(r =>
        {
            var u = r.UserId is { } id ? users.GetValueOrDefault(id) : null;
            return new FeedItemDto(r.At, r.Kind, r.Title, r.Detail, r.Tone, r.UserId, u?.FullName, u?.Email, u?.Country);
        }).ToList();

        return new PagedResultDto<FeedItemDto>(items, page, pageSize, Math.Min(total, GetActivityFeedQuery.MaxDepth));

        IQueryable<UserActivity> Filter(IQueryable<UserActivity> source)
        {
            source = source.Where(a => a.OccurredAtUtc >= from && a.OccurredAtUtc < to);
            if (who is not null) source = source.Where(a => who.Contains(a.UserId));
            if (client is not null) source = source.Where(a => a.Client == client);
            return source;
        }
    }

    private static string JourneyTone(string? name) => GetJourneyQueryHandler.ToneOf(name?.Replace('_', ' '));

    private static string ActivityTone(string name) => name switch
    {
        UserActivity.AccountDeleted or UserActivity.AccountClosed or "billing.cancel" or "choirs.leave" => "warn",
        _ => "ok",
    };
}
