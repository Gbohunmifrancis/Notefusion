using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Ads;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Web.Commands;

/// <summary>One event as the browser's tracker sends it. Every field is optional on the wire; the entity decides what is kept.</summary>
public sealed record WebEventInput(
    string? Kind,
    string? Name,
    string? Path,
    string? Target,
    string? Referrer,
    string? Device,
    /// <summary>Milliseconds the event waited in the browser's queue before this batch was sent; it is subtracted from "now".</summary>
    int? AgeMs,
    /// <summary>What else an action carries (an error code, a provider); ignored for page views and clicks.</summary>
    string? Detail = null,
    /// <summary>The browser's own id for the event: a batch sent twice is stored once (<see cref="ClientEventIds"/>).</summary>
    string? Id = null,
    // The campaign tags and ?ref= of the link the visit came in on; the tracker sends them on a page load's first page view.
    string? UtmSource = null,
    string? UtmMedium = null,
    string? UtmCampaign = null,
    string? UtmTerm = null,
    string? UtmContent = null,
    string? Ref = null,
    /// <summary>Meta's click id when the visit came from a Meta ad (<c>?fbclid=</c>): kept only as a <see cref="MetaAdClick"/>, never on the event.</summary>
    string? Fbclid = null);

/// <summary>
/// A batch of page views, clicks and app actions from one browser. Anonymous: a visitor is counted
/// without an account, and the account is attached only when the request carries a valid token.
/// </summary>
/// <remarks>
/// Nothing here is refused. A malformed event is dropped and the rest are kept, an unknown kind is
/// dropped, an oversized batch is cut at <see cref="MaxBatch"/>, and an empty batch is a no-op.
/// The tracker fires on page unload with no one to read an error, so the only useful outcome is
/// "keep what is well-formed".
/// </remarks>
public sealed record RecordWebEventsCommand(
    string? VisitorId,
    string? SessionId,
    IReadOnlyList<WebEventInput> Events,
    /// <summary>The browser's device id, already hashed by the Api layer; null when it sent none.</summary>
    string? DeviceHash = null,
    /// <summary>The account a page-leave beacon's token named (a beacon carries no header); null uses the request's own.</summary>
    Guid? UserId = null,
    /// <summary>The request's User-Agent: read for the browser and system families, never stored; a bot's batch is dropped.</summary>
    string? UserAgent = null) : IRequest<Result<int>>;

public sealed class RecordWebEventsCommandHandler : IRequestHandler<RecordWebEventsCommand, Result<int>>
{
    /// <summary>A browser flushes every few seconds, so a batch this size is already abnormal.</summary>
    public const int MaxBatch = 50;

    /// <summary>
    /// The browser keeps what it could not send and sends it on the next visit, with how long it waited: up to a week is
    /// believed, and an event older than that is stamped at the cap.
    /// </summary>
    private const int MaxAgeMs = 7 * 24 * 60 * 60 * 1000;

    private readonly IApplicationDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly IDateTimeProvider _clock;
    private readonly ICountryResolver? _country;
    private readonly MetaConversionsSettings? _meta;

    public RecordWebEventsCommandHandler(IApplicationDbContext db, ICurrentUser currentUser, IDateTimeProvider clock,
        ICountryResolver? country = null, MetaConversionsSettings? meta = null)
    {
        _db = db;
        _currentUser = currentUser;
        _clock = clock;
        _country = country;
        _meta = meta;
    }

    public async Task<Result<int>> Handle(RecordWebEventsCommand request, CancellationToken cancellationToken)
    {
        var agent = UserAgentFamily.Read(request.UserAgent);
        // A crawler that runs scripts (Google's renderer, a headless browser, Lighthouse) is not a visitor.
        if (agent.IsBot)
            return 0;
        var now = _clock.UtcNow;
        var userId = request.UserId ?? _currentUser.UserId;
        var batch = request.Events.Take(MaxBatch).ToList();
        // A batch the browser was not sure arrived comes again: what this visitor already sent (by the browser's own id)
        // is not stored twice.
        var ids = batch.Select(e => ClientEventIds.Clean(e.Id)).OfType<string>().Distinct().ToList();
        var seen = ids.Count == 0 || string.IsNullOrWhiteSpace(request.VisitorId)
            ? new HashSet<string>()
            : (await _db.WebEvents.Where(e => e.VisitorId == request.VisitorId && e.ClientId != null && ids.Contains(e.ClientId))
                .Select(e => e.ClientId!).ToListAsync(cancellationToken)).ToHashSet();
        var kept = new List<(WebEvent Event, WebEventInput Input)>();

        foreach (var input in batch)
        {
            if (ClientEventIds.Clean(input.Id) is { } id && !seen.Add(id))
                continue;
            var age = Math.Clamp(input.AgeMs ?? 0, 0, MaxAgeMs);
            var evt = WebEvent.TryCreate(
                input.Kind, input.Name, input.Path, input.Target, input.Referrer,
                request.VisitorId, request.SessionId, userId, input.Device, now.AddMilliseconds(-age),
                input.Detail, request.DeviceHash, input.Id);
            if (evt is null)
                continue;
            kept.Add((evt, input));
        }

        if (kept.Count == 0)
            return 0;

        // One country per batch (the lookup is cached per address), and only for a batch worth keeping.
        var country = _country is null ? null : await _country.ResolveAsync(cancellationToken);
        foreach (var (evt, input) in kept)
        {
            var campaign = WebCampaign.From(input.UtmSource, input.UtmMedium, input.UtmCampaign, input.UtmTerm, input.UtmContent, input.Ref);
            _db.WebEvents.Add(evt.WithVisit(campaign, country, agent.Browser, agent.Os));
        }
        if (_meta is { Enabled: true })
            await KeepMetaClicksAsync(request, kept, userId, now, cancellationToken);
        await _db.SaveChangesAsync(cancellationToken);
        return kept.Count;
    }

    /// <summary>
    /// A visit from a Meta ad is kept as a <see cref="MetaAdClick"/> (its click id and this browser's User-Agent), and once the
    /// browser is signed in its clicks within Meta's click window are tied to the account: the Conversions API's only inputs.
    /// </summary>
    private async Task KeepMetaClicksAsync(
        RecordWebEventsCommand request, List<(WebEvent Event, WebEventInput Input)> kept, Guid? userId, DateTime now, CancellationToken ct)
    {
        var visitor = request.VisitorId?.Trim();
        if (string.IsNullOrEmpty(visitor))
            return;
        foreach (var (evt, input) in kept)
        {
            if (evt.Kind != WebEvent.Pageview || string.IsNullOrWhiteSpace(input.Fbclid))
                continue;
            var tail = "." + input.Fbclid.Trim();
            var known = await _db.MetaAdClicks.AnyAsync(c => c.VisitorId == visitor && c.Fbc.EndsWith(tail), ct);
            if (!known && MetaAdClick.From(visitor, input.Fbclid, request.UserAgent, evt.OccurredAtUtc) is { } click)
                _db.MetaAdClicks.Add(click);
        }
        if (userId is not { } user)
            return;
        await _db.SaveChangesAsync(ct);
        var since = now.AddDays(-MetaAdClick.ClickWindowDays);
        await _db.MetaAdClicks
            .Where(c => c.VisitorId == visitor && c.UserId == null && c.ClickedAtUtc >= since)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.UserId, user), ct);
    }
}
