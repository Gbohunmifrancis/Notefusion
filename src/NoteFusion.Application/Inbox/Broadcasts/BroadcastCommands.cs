using System.Globalization;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Inbox.Commands;
using NoteFusion.Application.Inbox.Templates;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Inbox.Broadcasts;

/// <summary>One "Send to everyone" and how far it has got.</summary>
/// <param name="DaysLeft">
/// About how many days the rest takes at the quota's room for optional mail (<paramref name="PerDay"/>), counting the
/// sends queued before it; null when nothing is left or the quota has no limit.
/// </param>
public sealed record BroadcastDto(
    Guid Id,
    string TemplateKey,
    string TemplateName,
    string? ImageKey,
    string? ImageUrl,
    string Subject,
    bool IncludeTeam,
    DateTime CreatedAtUtc,
    string CreatedByEmail,
    int Total,
    int Queued,
    int Sent,
    int Skipped,
    int Failed,
    DateTime? StoppedAtUtc,
    string? StoppedByEmail,
    int? DaysLeft,
    int? PerDay);

/// <param name="PerDay">The most optional mail a day the quota allows (the day's share, or the month's over 31 days).</param>
/// <param name="Sending">Whether the worker is on (<c>Broadcasts__Enabled</c>).</param>
public sealed record BroadcastsDto(IReadOnlyList<BroadcastDto> Items, bool PostalAddressSet, int? PerDay, bool Sending);

/// <summary>How many "Send to everyone" would reach now, and who is left out.</summary>
public sealed record BroadcastAudienceDto(int Count, int OptedOut, int Team);

/// <summary><c>GET /api/admin/mail/broadcasts</c>: every "Send to everyone", newest first, with its progress.</summary>
public sealed record GetBroadcastsQuery : IRequest<Result<BroadcastsDto>>;

/// <summary><c>GET /api/admin/mail/broadcasts/audience?includeTeam=</c>: the count before sending.</summary>
public sealed record GetBroadcastAudienceQuery(bool IncludeTeam) : IRequest<Result<BroadcastAudienceDto>>;

/// <summary>
/// <c>POST /api/admin/mail/broadcasts</c> (fresh unlock): queues a template from the email library for everyone in the
/// audience as it reads now (<see cref="BroadcastAudience"/>), one <see cref="EmailBroadcastRecipient"/> each, sent over the
/// following days by <c>EmailBroadcastWorker</c> as optional mail. Refused without the postal address
/// (<c>BROADCAST_POSTAL_ADDRESS_MISSING</c>), for a template or picture not in the library, for nobody
/// (<c>BROADCAST_NO_AUDIENCE</c>), and while the same template's last send is not 180 days old and was not stopped
/// (<c>BROADCAST_ALREADY_SENT</c>). In the audit log with the count.
/// </summary>
public sealed record CreateBroadcastCommand(
    string TemplateKey, string? ImageKey, string Subject, string Heading, string Body, bool IncludeTeam) : IRequest<Result<BroadcastDto>>;

/// <summary><c>POST /api/admin/mail/broadcasts/{id}/stop</c> (fresh unlock): what is still queued is skipped. In the audit log.</summary>
public sealed record StopBroadcastCommand(Guid Id) : IRequest<Result<BroadcastDto>>;

public static class BroadcastErrors
{
    public static readonly Error PostalAddressMissing = Error.Validation(
        "BROADCAST_POSTAL_ADDRESS_MISSING",
        "Emails to everyone must carry the company's postal address. Set Email__PostalAddress on the server, then send.");

    public static readonly Error NoAudience = Error.Validation("BROADCAST_NO_AUDIENCE", "Nobody would get this email.");

    public static Error AlreadySent(DateTime atUtc) => Error.Conflict(
        "BROADCAST_ALREADY_SENT",
        $"This template already went to everyone on {atUtc.ToString("d MMMM yyyy", CultureInfo.InvariantCulture)}. Stop that send first to send it again.");

    public static readonly Error NotFound = Error.NotFound("BROADCAST_NOT_FOUND", "That send to everyone doesn't exist.");
}

public static class BroadcastRules
{
    /// <summary>The same template goes to everyone at most once in this long (a second press, or two admins at once).</summary>
    public static readonly TimeSpan Repeat = TimeSpan.FromDays(180);

    /// <summary>
    /// The most optional mail the quota lets through in a day: each capped window's optional share, the week's over 7 days
    /// and the month's over 31. Null with no limit. A broadcast is marketing mail, so only the promotional stream's
    /// windows count while the streams are split (<see cref="EmailStreams"/>).
    /// </summary>
    public static int? PerDay(IReadOnlyList<EmailWindowUsage> usage)
    {
        int? least = null;
        foreach (var w in usage.Where(w => w.Limit > 0 && w.Stream is null or EmailStreams.Promotional))
        {
            var days = w.Window switch { "week" => 7, "month" => 31, _ => 1 };
            var perDay = Math.Max(1, w.OptionalCeiling / days);
            least = least is null ? perDay : Math.Min(least.Value, perDay);
        }
        return least;
    }

    public static async Task<IReadOnlyList<BroadcastDto>> DescribeAsync(
        IApplicationDbContext db, IReadOnlyList<EmailBroadcast> broadcasts, BroadcastSettings settings, int? perDay, CancellationToken ct)
    {
        var ids = broadcasts.Select(b => b.Id).ToList();
        var counts = (await db.EmailBroadcastRecipients.AsNoTracking()
                .Where(r => ids.Contains(r.BroadcastId))
                .GroupBy(r => new { r.BroadcastId, r.Status })
                .Select(g => new { g.Key.BroadcastId, g.Key.Status, Count = g.Count() })
                .ToListAsync(ct))
            .ToLookup(c => c.BroadcastId);

        int Count(Guid id, BroadcastRecipientStatus status) => counts[id].Where(c => c.Status == status).Sum(c => c.Count);

        // The worker goes oldest first, so a send's wait includes what was queued before it.
        var ahead = 0;
        var daysLeft = new Dictionary<Guid, int?>();
        foreach (var b in broadcasts.OrderBy(b => b.CreatedAtUtc))
        {
            var queued = Count(b.Id, BroadcastRecipientStatus.Queued);
            ahead += queued;
            daysLeft[b.Id] = queued == 0 || perDay is not { } day ? null : (int)Math.Ceiling(ahead / (double)day);
        }

        return broadcasts.Select(b =>
        {
            var template = EmailTemplates.Find(b.TemplateKey);
            var image = EmailTemplates.Image(b.ImageKey);
            return new BroadcastDto(
                b.Id, b.TemplateKey, template?.Name ?? b.TemplateKey, b.ImageKey,
                image is null ? null : EmailTemplates.ImageUrl(settings.AssetBaseUrl, image),
                b.Subject, b.IncludeTeam, b.CreatedAtUtc, b.CreatedByEmail, b.Total,
                Count(b.Id, BroadcastRecipientStatus.Queued), Count(b.Id, BroadcastRecipientStatus.Sent),
                Count(b.Id, BroadcastRecipientStatus.Skipped), Count(b.Id, BroadcastRecipientStatus.Failed),
                b.StoppedAtUtc, b.StoppedByEmail, daysLeft[b.Id], perDay);
        }).ToList();
    }

    public static async Task<int?> PerDayAsync(IEmailQuota quota, CancellationToken ct)
    {
        try
        {
            return PerDay(await quota.ReadUsageAsync(ct));
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return null; // the estimate is a nicety; the page still shows the counts
        }
    }
}

public sealed class CreateBroadcastCommandValidator : AbstractValidator<CreateBroadcastCommand>
{
    public CreateBroadcastCommandValidator()
    {
        RuleFor(x => x.TemplateKey).NotEmpty();
        RuleFor(x => x.Subject).NotEmpty().MaximumLength(EmailBroadcast.SubjectMaxLength).Must(ComposeEmailRules.IsOneLine)
            .WithMessage("The subject is one line.");
        RuleFor(x => x.Heading).NotEmpty().MaximumLength(EmailBroadcast.HeadingMaxLength).Must(ComposeEmailRules.IsOneLine)
            .WithMessage("The heading is one line.");
        RuleFor(x => x.Body).NotEmpty().MaximumLength(EmailBroadcast.BodyMaxLength);
    }
}

public sealed class GetBroadcastsQueryHandler : IRequestHandler<GetBroadcastsQuery, Result<BroadcastsDto>>
{
    private readonly IApplicationDbContext _db;
    private readonly ICurrentUser _caller;
    private readonly BroadcastSettings _settings;
    private readonly IEmailQuota _quota;

    public GetBroadcastsQueryHandler(IApplicationDbContext db, ICurrentUser caller, BroadcastSettings settings, IEmailQuota quota)
    {
        _db = db;
        _caller = caller;
        _settings = settings;
        _quota = quota;
    }

    public async Task<Result<BroadcastsDto>> Handle(GetBroadcastsQuery request, CancellationToken ct)
    {
        if (_caller.UserId is null || _caller.Role != UserRole.Admin)
            return AdminErrors.NotAuthenticated;
        var broadcasts = await _db.EmailBroadcasts.AsNoTracking().OrderByDescending(b => b.CreatedAtUtc).Take(50).ToListAsync(ct);
        var perDay = await BroadcastRules.PerDayAsync(_quota, ct);
        var items = await BroadcastRules.DescribeAsync(_db, broadcasts, _settings, perDay, ct);
        return new BroadcastsDto(items, _settings.PostalAddressSet, perDay, _settings.Enabled);
    }
}

public sealed class GetBroadcastAudienceQueryHandler : IRequestHandler<GetBroadcastAudienceQuery, Result<BroadcastAudienceDto>>
{
    private readonly IApplicationDbContext _db;
    private readonly ICurrentUser _caller;

    public GetBroadcastAudienceQueryHandler(IApplicationDbContext db, ICurrentUser caller)
    {
        _db = db;
        _caller = caller;
    }

    public async Task<Result<BroadcastAudienceDto>> Handle(GetBroadcastAudienceQuery request, CancellationToken ct)
    {
        if (_caller.UserId is null || _caller.Role != UserRole.Admin)
            return AdminErrors.NotAuthenticated;
        var audience = await BroadcastAudience.ReadAsync(_db, request.IncludeTeam, ct);
        return new BroadcastAudienceDto(audience.UserIds.Count, audience.OptedOut, audience.Team);
    }
}

public sealed class CreateBroadcastCommandHandler : IRequestHandler<CreateBroadcastCommand, Result<BroadcastDto>>
{
    private readonly IApplicationDbContext _db;
    private readonly ICurrentUser _caller;
    private readonly IAuditLogger _audit;
    private readonly IDateTimeProvider _clock;
    private readonly BroadcastSettings _settings;
    private readonly IEmailQuota _quota;

    public CreateBroadcastCommandHandler(
        IApplicationDbContext db, ICurrentUser caller, IAuditLogger audit, IDateTimeProvider clock, BroadcastSettings settings, IEmailQuota quota)
    {
        _db = db;
        _caller = caller;
        _audit = audit;
        _clock = clock;
        _settings = settings;
        _quota = quota;
    }

    public async Task<Result<BroadcastDto>> Handle(CreateBroadcastCommand request, CancellationToken ct)
    {
        if (_caller.UserId is not { } adminId || _caller.Role != UserRole.Admin)
            return AdminErrors.NotAuthenticated;
        if (!_settings.PostalAddressSet)
            return BroadcastErrors.PostalAddressMissing;
        var checkedTemplate = EmailTemplateErrors.Check(request.TemplateKey, request.ImageKey);
        if (checkedTemplate.IsFailure)
            return checkedTemplate.Error;
        var template = checkedTemplate.Value;

        var now = _clock.UtcNow;
        var since = now - BroadcastRules.Repeat;
        var last = await _db.EmailBroadcasts.AsNoTracking()
            .Where(b => b.TemplateKey == template.Key && b.StoppedAtUtc == null && b.CreatedAtUtc > since)
            .OrderByDescending(b => b.CreatedAtUtc)
            .FirstOrDefaultAsync(ct);
        if (last is not null)
            return BroadcastErrors.AlreadySent(last.CreatedAtUtc);

        var audience = await BroadcastAudience.ReadAsync(_db, request.IncludeTeam, ct);
        if (audience.UserIds.Count == 0)
            return BroadcastErrors.NoAudience;

        var adminEmail = _caller.Email
                         ?? await _db.Users.AsNoTracking().Where(u => u.Id == adminId).Select(u => u.Email).FirstOrDefaultAsync(ct)
                         ?? string.Empty;
        var image = string.IsNullOrWhiteSpace(request.ImageKey) ? null : request.ImageKey.Trim();
        var broadcast = EmailBroadcast.Create(
            template.Key, image, request.Subject, request.Heading, request.Body, request.IncludeTeam, audience.UserIds.Count, adminEmail, now);
        _db.EmailBroadcasts.Add(broadcast);
        _db.EmailBroadcastRecipients.AddRange(audience.UserIds.Select(id => EmailBroadcastRecipient.Queue(broadcast.Id, id, now)));
        _audit.Record(AdminAuditAction.SendBroadcast, null,
            $"Sent \"{template.Name}\" (\"{broadcast.Subject}\") to everyone: {audience.UserIds.Count.ToString("N0", CultureInfo.InvariantCulture)} "
            + $"{(audience.UserIds.Count == 1 ? "person" : "people")}{(request.IncludeTeam ? ", the team included" : string.Empty)}.");
        await _db.SaveChangesAsync(ct);

        var perDay = await BroadcastRules.PerDayAsync(_quota, ct);
        var queuedBefore = await _db.EmailBroadcasts.AsNoTracking().Where(b => b.StoppedAtUtc == null).ToListAsync(ct);
        return (await BroadcastRules.DescribeAsync(_db, queuedBefore, _settings, perDay, ct)).Single(b => b.Id == broadcast.Id);
    }
}

public sealed class StopBroadcastCommandHandler : IRequestHandler<StopBroadcastCommand, Result<BroadcastDto>>
{
    private readonly IApplicationDbContext _db;
    private readonly ICurrentUser _caller;
    private readonly IAuditLogger _audit;
    private readonly IDateTimeProvider _clock;
    private readonly BroadcastSettings _settings;

    public StopBroadcastCommandHandler(
        IApplicationDbContext db, ICurrentUser caller, IAuditLogger audit, IDateTimeProvider clock, BroadcastSettings settings)
    {
        _db = db;
        _caller = caller;
        _audit = audit;
        _clock = clock;
        _settings = settings;
    }

    public async Task<Result<BroadcastDto>> Handle(StopBroadcastCommand request, CancellationToken ct)
    {
        if (_caller.UserId is not { } adminId || _caller.Role != UserRole.Admin)
            return AdminErrors.NotAuthenticated;
        if (await _db.EmailBroadcasts.FirstOrDefaultAsync(b => b.Id == request.Id, ct) is not { } broadcast)
            return BroadcastErrors.NotFound;

        var adminEmail = _caller.Email
                         ?? await _db.Users.AsNoTracking().Where(u => u.Id == adminId).Select(u => u.Email).FirstOrDefaultAsync(ct)
                         ?? string.Empty;
        var queued = await _db.EmailBroadcastRecipients
            .Where(r => r.BroadcastId == broadcast.Id && r.Status == BroadcastRecipientStatus.Queued)
            .ToListAsync(ct);
        foreach (var row in queued)
            row.Skip(BroadcastSkipReason.Stopped);
        broadcast.Stop(adminEmail, _clock.UtcNow);
        _audit.Record(AdminAuditAction.StopBroadcast, null,
            $"Stopped \"{broadcast.Subject}\": {queued.Count.ToString("N0", CultureInfo.InvariantCulture)} still queued were not sent.");
        await _db.SaveChangesAsync(ct);

        return (await BroadcastRules.DescribeAsync(_db, [broadcast], _settings, null, ct))[0];
    }
}
