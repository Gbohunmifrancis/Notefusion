using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.WhatsApp;

/// <summary>
/// The console's WhatsApp page (<c>GET /api/admin/whatsapp</c>): whether it is set up (never a secret, only whether each
/// piece is there), the contacts, messages in and out a day for <see cref="GetWhatsAppAnalyticsQueryHandler.Days"/> days,
/// what became of the transcriptions, templates, part tracks, playbacks and hymn lookups sent, the chat's replies by who wrote them
/// (Claude, Gemini or the rules) and the days a contact reached its cap, what WhatsApp's limits held back, the commonest failure codes and the
/// latest conversations (a name, a masked number, linked or not, the last message's kind and time), and the bot's console
/// switches. Never a word anyone wrote: message rows are read for their kind, status and code alone. A conversation's
/// words are read only through <see cref="GetWhatsAppThreadQuery"/>, behind a fresh unlock and in the audit log.
/// </summary>
public sealed record GetWhatsAppAnalyticsQuery : IRequest<Result<WhatsAppAnalyticsDto>>;

/// <param name="Ready">On, with every secret present (<see cref="WhatsAppSettings.Ready"/>).</param>
/// <param name="Enabled">The switch alone (<c>WhatsApp__Enabled</c>).</param>
public sealed record WhatsAppAnalyticsDto(
    bool Ready,
    bool Enabled,
    bool ReadyTemplateSet,
    bool ReminderTemplateSet,
    WhatsAppTotalsDto Totals,
    IReadOnlyList<WhatsAppDayDto> Days,
    WhatsAppJobsDto Jobs,
    int TemplatesSent,
    int PartTracksSent,
    int HymnLookups,
    int RemindersSent,
    IReadOnlyList<WhatsAppCodeDto> TopFailures,
    IReadOnlyList<WhatsAppConversationDto> Recent,
    WhatsAppChatDto Chat,
    WhatsAppLimitsDto Limits,
    WhatsAppPlaybacksDto Playbacks,
    WhatsAppSwitches? Controls = null);

/// <summary>
/// The sheets played back as voice notes in the window (<see cref="WhatsAppPlayback"/>), counted off the outgoing rows'
/// kinds and the incoming rows' codes, never a note of them: voice notes sent, "hear it played with Pro" lines to locked
/// sheets, sheets too long for a voice note, renders that failed, and asks past the day's playbacks.
/// </summary>
public sealed record WhatsAppPlaybacksDto(int Sent, int Locked, int TooLong, int Failed, int DayUsed);

/// <summary>
/// What WhatsApp's own limits held back in the window (<see cref="WhatsAppLimits"/>), counted off the message rows' codes
/// and kinds, never their words: a recording sent while the last was still being written, an unlinked number's try past
/// the day's previews, a part track past the number's or the account's day, a link refused on the website (the account's
/// numbers, a number's moves; counted when the chat could be told), and messages past the hourly cap.
/// </summary>
public sealed record WhatsAppLimitsDto(int StillWriting, int PreviewsBusy, int PartTracks, int LinksRefused, int HourlyCap);

/// <summary>The chat's replies of the window by who wrote them, and the "that's all for today" lines sent (caps reached).</summary>
public sealed record WhatsAppChatDto(int Replies, int ByClaude, int ByGemini, int ByRules, int CapsReached);

public sealed record WhatsAppTotalsDto(int Contacts, int Linked, int OptedOut, int RemindersOn, int Blocked = 0);

/// <param name="Date">The UTC day, "yyyy-MM-dd".</param>
public sealed record WhatsAppDayDto(string Date, int In, int Out);

/// <summary>Messages of the window that became a transcription, by where they stand.</summary>
public sealed record WhatsAppJobsDto(int Started, int Replied, int Failed, int Skipped, int Waiting);

public sealed record WhatsAppCodeDto(string Code, int Count);

/// <param name="Number">"+234 •••• 1234", or null when Meta gave no number.</param>
/// <param name="LastKind">The last message's type (an incoming one's "text", "audio"…, or what we sent: "sheet", "part_track"…).</param>
public sealed record WhatsAppConversationDto(
    Guid ContactId, string? Name, string? Number, bool Linked, bool OptedOut, string? LastKind, string? LastDirection,
    DateTime? LastAtUtc);

public sealed class GetWhatsAppAnalyticsQueryHandler : IRequestHandler<GetWhatsAppAnalyticsQuery, Result<WhatsAppAnalyticsDto>>
{
    public const int Days = 14;
    public const int RecentCount = 20;
    public const int TopCodes = 8;

    private static readonly string[] TemplateKinds =
        [FollowWhatsAppJobsCommandHandler.ReadyTemplateKind, SendWhatsAppRemindersCommandHandler.ReminderTemplateKind];

    private static readonly string[] ReminderKinds =
        [SendWhatsAppRemindersCommandHandler.ReminderKind, SendWhatsAppRemindersCommandHandler.ReminderTemplateKind];

    private readonly IApplicationDbContext _db;
    private readonly IDateTimeProvider _clock;
    private readonly WhatsAppSettings _settings;

    public GetWhatsAppAnalyticsQueryHandler(IApplicationDbContext db, IDateTimeProvider clock, WhatsAppSettings settings)
    {
        _db = db;
        _clock = clock;
        _settings = settings;
    }

    public async Task<Result<WhatsAppAnalyticsDto>> Handle(GetWhatsAppAnalyticsQuery request, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(_clock.UtcNow);
        var first = today.AddDays(-(Days - 1));
        var from = first.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);

        var contacts = await _db.WhatsAppContacts.AsNoTracking()
            .Select(c => new { c.UserId, c.OptedOutAtUtc, c.RemindersFromUtc, c.BlockedAtUtc })
            .ToListAsync(ct);
        var totals = new WhatsAppTotalsDto(
            contacts.Count,
            contacts.Count(c => c.UserId != null),
            contacts.Count(c => c.OptedOutAtUtc != null),
            contacts.Count(c => c.RemindersFromUtc != null && c.OptedOutAtUtc == null && c.UserId != null),
            contacts.Count(c => c.BlockedAtUtc != null));

        // Kind, direction, status and code only: never a message's words.
        var rows = await _db.WhatsAppMessages.AsNoTracking()
            .Where(m => m.CreatedAtUtc >= from)
            .Select(m => new { m.Direction, m.Type, m.Status, m.Error, HasJob = m.JobId != null, m.CreatedAtUtc })
            .ToListAsync(ct);

        var days = Enumerable.Range(0, Days)
            .Select(i => first.AddDays(i))
            .Select(d => new WhatsAppDayDto(
                d.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                rows.Count(r => r.Direction == WhatsAppDirection.In && DateOnly.FromDateTime(r.CreatedAtUtc) == d),
                rows.Count(r => r.Direction == WhatsAppDirection.Out && DateOnly.FromDateTime(r.CreatedAtUtc) == d)))
            .ToList();

        var jobRows = rows.Where(r => r.Direction == WhatsAppDirection.In && r.HasJob).ToList();
        var jobs = new WhatsAppJobsDto(
            jobRows.Count,
            jobRows.Count(r => r.Status == WhatsAppMessageStatus.Replied),
            jobRows.Count(r => r.Status == WhatsAppMessageStatus.Failed),
            jobRows.Count(r => r.Status == WhatsAppMessageStatus.Skipped),
            jobRows.Count(r => r.Status == WhatsAppMessageStatus.Waiting));

        var outgoing = rows.Where(r => r.Direction == WhatsAppDirection.Out).ToList();
        var failures = rows
            .Where(r => r.Direction == WhatsAppDirection.In && r.Status == WhatsAppMessageStatus.Failed && !string.IsNullOrEmpty(r.Error))
            .GroupBy(r => r.Error!)
            .Select(g => new WhatsAppCodeDto(g.Key, g.Count()))
            .OrderByDescending(c => c.Count).ThenBy(c => c.Code, StringComparer.Ordinal)
            .Take(TopCodes)
            .ToList();

        var recentContacts = await _db.WhatsAppContacts.AsNoTracking()
            .OrderByDescending(c => c.LastInboundAtUtc)
            .Take(RecentCount)
            .ToListAsync(ct);
        var ids = recentContacts.Select(c => c.Id).ToList();
        var latest = (await _db.WhatsAppMessages.AsNoTracking()
                .Where(m => ids.Contains(m.ContactId))
                .Select(m => new { m.ContactId, m.Type, m.Direction, m.CreatedAtUtc })
                .ToListAsync(ct))
            .GroupBy(m => m.ContactId)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(m => m.CreatedAtUtc).First());
        var recent = recentContacts.Select(c =>
        {
            latest.TryGetValue(c.Id, out var last);
            return new WhatsAppConversationDto(
                c.Id, c.Name, c.WaId is null ? null : WhatsAppAccount.Masked(c), c.UserId is not null, c.OptedOut,
                last?.Type, last is null ? null : last.Direction == WhatsAppDirection.In ? "in" : "out", last?.CreatedAtUtc);
        }).ToList();

        return new WhatsAppAnalyticsDto(
            _settings.Ready,
            _settings.Enabled,
            _settings.ReadyTemplate.Length > 0,
            _settings.ReminderTemplate.Length > 0,
            totals,
            days,
            jobs,
            outgoing.Count(r => TemplateKinds.Contains(r.Type)),
            outgoing.Count(r => r.Type == ProcessWhatsAppInboxCommandHandler.PartTrackKind),
            outgoing.Count(r => r.Type is "hymn" or "hymn_none"),
            outgoing.Count(r => ReminderKinds.Contains(r.Type)),
            failures,
            recent,
            new WhatsAppChatDto(
                outgoing.Count(r => WhatsAppChatKinds.Replies.Contains(r.Type)),
                outgoing.Count(r => r.Type == WhatsAppChatKinds.Claude),
                outgoing.Count(r => r.Type == WhatsAppChatKinds.Gemini),
                outgoing.Count(r => r.Type == WhatsAppChatKinds.Rules),
                outgoing.Count(r => r.Type == WhatsAppChatKinds.Limit)),
            new WhatsAppLimitsDto(
                Held(WhatsAppLimits.StillWritingCode),
                Held(WhatsAppLimits.PreviewsBusyCode),
                Held(WhatsAppLimits.PartTracksContactCode) + Held(WhatsAppLimits.PartTracksAccountCode),
                outgoing.Count(r => r.Type == WhatsAppLimits.LinkRefusedKind),
                rows.Count(r => r.Direction == WhatsAppDirection.In && r.Status == WhatsAppMessageStatus.Skipped
                                && r.Error == ProcessWhatsAppInboxCommandHandler.CapReason)),
            new WhatsAppPlaybacksDto(
                outgoing.Count(r => r.Type == WhatsAppPlayback.Kind),
                outgoing.Count(r => r.Type == WhatsAppPlayback.LockedKind),
                outgoing.Count(r => r.Type == WhatsAppPlayback.LongKind),
                outgoing.Count(r => r.Type == WhatsAppPlayback.FailedKind),
                Held(WhatsAppLimits.PlaybacksContactCode) + Held(WhatsAppLimits.PlaybacksAccountCode)),
            await WhatsAppControls.ReadAsync(_db, ct));

        int Held(string code) => rows.Count(r => r.Direction == WhatsAppDirection.In && r.Error == code);
    }
}
