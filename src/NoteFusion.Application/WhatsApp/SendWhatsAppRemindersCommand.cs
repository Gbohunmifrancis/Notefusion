using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Practice;
using NoteFusion.Application.Practice.Reminders;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;

namespace NoteFusion.Application.WhatsApp;

/// <summary>
/// When a WhatsApp practice reminder is due, as pure rules on the singer's own clock (their account's time zone, as the
/// phone's reminders read it): a contact that asked for them ("remind me"), is linked and has not sent STOP; at the
/// account's reminder hour (<see cref="PracticeReminderRules.HourOf"/>, 19 by default); on a day not yet practised
/// (<see cref="PracticeSession.LocalDate"/>); once a local day; never in the quiet hours (22:00–08:00).
/// </summary>
public static class WhatsAppReminderRules
{
    public static bool Wanted(WhatsAppContact contact)
        => contact.WantsReminders && !contact.OptedOut && !contact.Blocked && contact.UserId is not null;

    public static bool Due(DateTime localNow, int? hour, bool practisedToday, bool sentToday)
        => !PracticeReminderRules.IsQuiet(TimeOnly.FromDateTime(localNow))
           && localNow.Hour == PracticeReminderRules.HourOf(hour)
           && !practisedToday
           && !sentToday;

    /// <summary>The reminder's situation as the phone's rules name it, so Doh's words claim only what is true.</summary>
    public static PracticeReminderKind Kind(StreakState streak)
        => streak.Current <= 0 ? PracticeReminderKind.LearningWaiting
            : streak.Current < 2 ? PracticeReminderKind.Ordinary
            : streak.FreezeAvailable ? PracticeReminderKind.FreezeReady
            : PracticeReminderKind.StreakAtRisk;

    /// <summary>A practice session's part letter ("S", "A", "T" or "B") as the voice's name, else null.</summary>
    public static string? PartName(string? part) => part?.Trim().ToUpperInvariant() switch
    {
        "S" => "soprano",
        "A" => "alto",
        "T" => "tenor",
        "B" => "bass",
        _ => null,
    };

    /// <summary>The longest piece a reminder names, as the carols' lines already cap theirs.</summary>
    public const int PieceMaxLength = 31;
}

/// <summary>
/// Sends the WhatsApp practice reminders due now (<see cref="WhatsAppReminderRules"/>), run by the WhatsApp worker every
/// ten minutes: inside the person's 24-hour window as a plain message in Doh's words (<see cref="PracticeReminderCopy"/>),
/// outside it as the approved reminder template (<see cref="WhatsAppSettings.ReminderTemplate"/>: the first name and the
/// streak's days) when one is set, else not at all. Each that goes is an outgoing row ("reminder" or
/// "reminder_template"), which is what makes it once a local day.
/// </summary>
public sealed record SendWhatsAppRemindersCommand : IRequest<int>;

public sealed class SendWhatsAppRemindersCommandHandler : IRequestHandler<SendWhatsAppRemindersCommand, int>
{
    public const string ReminderKind = "reminder";
    public const string ReminderTemplateKind = "reminder_template";

    /// <summary>The most contacts looked at in one run.</summary>
    public const int Batch = 500;

    private readonly IApplicationDbContext _db;
    private readonly IDateTimeProvider _clock;
    private readonly WhatsAppSettings _settings;
    private readonly ILogger<SendWhatsAppRemindersCommandHandler> _logger;
    private readonly WhatsAppReplier _reply;

    public SendWhatsAppRemindersCommandHandler(
        IApplicationDbContext db, IWhatsAppClient client, IDateTimeProvider clock, WhatsAppSettings settings,
        ILogger<SendWhatsAppRemindersCommandHandler> logger)
    {
        _db = db;
        _clock = clock;
        _settings = settings;
        _logger = logger;
        _reply = new WhatsAppReplier(db, client, clock);
    }

    public async Task<int> Handle(SendWhatsAppRemindersCommand request, CancellationToken ct)
    {
        var now = _clock.UtcNow;
        // Reminders switched off from the console: none go, and none is owed later (each is for its own day).
        if (!(await WhatsAppControls.ReadAsync(_db, ct)).Reminders)
            return 0;
        var contacts = await _db.WhatsAppContacts
            .Where(c => c.RemindersFromUtc != null && c.OptedOutAtUtc == null && c.BlockedAtUtc == null && c.UserId != null)
            .OrderBy(c => c.CreatedAtUtc)
            .Take(Batch)
            .ToListAsync(ct);

        var sent = 0;
        foreach (var contact in contacts)
        {
            if (!WhatsAppReminderRules.Wanted(contact))
                continue;
            // The number's minute of sends is full: the rest are looked at on the next run, still in their hour.
            if (await WhatsAppLimits.OutboundBusyAsync(_db, _settings, _clock.UtcNow, ct))
                break;
            var userId = contact.UserId!.Value;
            var user = await _db.Users.AsNoTracking()
                .Where(u => u.Id == userId && u.IsActive)
                .Select(u => new { u.FullName, u.TimeZone, u.PracticeReminderHour, u.PracticeTrack })
                .FirstOrDefaultAsync(ct);
            if (user is null)
                continue;

            var zone = PracticeTime.Resolve(user.TimeZone);
            var localNow = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(now, DateTimeKind.Utc), zone);
            var today = DateOnly.FromDateTime(localNow);

            // The last reminder of the past two days, on the singer's calendar: once a local day.
            var twoDaysAgo = now.AddDays(-2);
            var last = await _db.WhatsAppMessages.AsNoTracking()
                .Where(m => m.ContactId == contact.Id && m.Direction == WhatsAppDirection.Out
                            && (m.Type == ReminderKind || m.Type == ReminderTemplateKind) && m.CreatedAtUtc >= twoDaysAgo)
                .OrderByDescending(m => m.CreatedAtUtc)
                .Select(m => (DateTime?)m.CreatedAtUtc)
                .FirstOrDefaultAsync(ct);
            var sentToday = last is { } at && PracticeTime.LocalDate(at, zone) == today;

            var days = (await _db.PracticeSessions.AsNoTracking()
                    .Where(s => s.UserId == userId)
                    .Select(s => s.LocalDate)
                    .Distinct()
                    .ToListAsync(ct))
                .ToHashSet();
            if (!WhatsAppReminderRules.Due(localNow, user.PracticeReminderHour, days.Contains(today), sentToday))
                continue;

            var streak = PracticeMath.Streak(days, today);
            // The part to practise today: the part they last sang, on the piece it was on. None when they never
            // sang a part, so the reminder falls back to its usual words.
            var (part, piece) = await PartToPractiseAsync(userId, ct);
            Shared.Results.Result result;
            if (contact.InWindow(now))
            {
                var words = PracticeReminderCopy.For(WhatsAppReminderRules.Kind(streak), user.PracticeTrack, streak.Current,
                    PracticeReminderCopy.Rotation(userId, today, PracticeReminderSlot.Daily), season: null, song: piece, part: part);
                result = await _reply.TextAsync(contact, WhatsAppReplies.Reminder(words.Title, words.Body, _settings.Site), ReminderKind, ct);
            }
            else if (_settings.ReminderTemplate.Length > 0)
            {
                result = await _reply.TemplateAsync(contact, _settings.ReminderTemplate, _settings.TemplateLanguage,
                    [FirstName(user.FullName), streak.Current.ToString(System.Globalization.CultureInfo.InvariantCulture)],
                    null, ReminderTemplateKind, ct);
            }
            else
            {
                continue; // outside the window with no template: nothing may be sent
            }

            if (result.IsFailure)
            {
                // Tried again on the next run within the hour; nothing is recorded, so it stays due.
                _logger.LogWarning("A WhatsApp practice reminder did not go ({ContactId}): {Code}.", contact.Id, result.Error.Code);
                continue;
            }
            await _db.SaveChangesAsync(ct);
            sent++;
        }
        return sent;
    }

    /// <summary>The singer's part and its piece: their latest part take's voice, and the sheet it was on.</summary>
    private async Task<(string? Part, string? Piece)> PartToPractiseAsync(Guid userId, CancellationToken ct)
    {
        var last = await _db.PracticeSessions.AsNoTracking()
            .Where(s => s.UserId == userId && s.Kind == PracticeKind.Part && s.Part != null)
            .OrderByDescending(s => s.CreatedAtUtc)
            .Select(s => new { s.Part, s.TranscriptionId })
            .FirstOrDefaultAsync(ct);
        if (last is null || WhatsAppReminderRules.PartName(last.Part) is not { } part)
            return (null, null);
        if (last.TranscriptionId is not { } transcriptionId)
            return (part, null);
        var title = await _db.Transcriptions.AsNoTracking()
            .Where(t => t.Id == transcriptionId)
            .Select(t => t.Title)
            .FirstOrDefaultAsync(ct);
        if (string.IsNullOrWhiteSpace(title))
            return (part, null);
        var piece = title.Trim();
        return (part, piece.Length <= WhatsAppReminderRules.PieceMaxLength ? piece : piece[..WhatsAppReminderRules.PieceMaxLength]);
    }

    public static string FirstName(string fullName)
    {
        var first = (fullName ?? string.Empty).Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return string.IsNullOrWhiteSpace(first) ? "there" : first;
    }
}
