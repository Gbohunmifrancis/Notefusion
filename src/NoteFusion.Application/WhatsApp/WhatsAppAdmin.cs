using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Analytics.Dtos;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.WhatsApp;

// The console's hand on the WhatsApp bot (GET/PUT/POST /api/admin/whatsapp/...): every contact, a conversation's messages
// (behind a fresh unlock, each look in the audit log), a message written by an admin, a number blocked or unblocked, and
// the bot's switches. Numbers are always masked; the privacy policy's "WhatsApp" says the team may read and answer.

/// <param name="Number">"+234 •••• 1234", or null when Meta gave no number.</param>
/// <param name="InWindow">Within 24 hours of their last message: a message may be written to them now.</param>
public sealed record WhatsAppContactRowDto(
    Guid Id,
    string? Name,
    string? Number,
    Guid? UserId,
    string? AccountName,
    string? AccountEmail,
    bool OptedOut,
    bool Blocked,
    string? BlockedReason,
    DateTime? BlockedAtUtc,
    bool InWindow,
    bool WantsReminders,
    int Messages,
    DateTime? LastInboundAtUtc,
    DateTime CreatedAtUtc);

/// <param name="Kind">An incoming message's type ("text", "audio", "image"…) or what went out ("sheet", "chat_claude",
/// "admin"…).</param>
/// <param name="Text">An incoming message's words or caption, or an admin's message; null for the bot's own replies, whose
/// words are never kept.</param>
/// <param name="Error">Why an incoming message was not answered ("opted out", "paused", a limit's code…).</param>
public sealed record WhatsAppThreadMessageDto(
    Guid Id,
    string Direction,
    string Kind,
    string? Text,
    string? MimeType,
    string? FileName,
    bool IsVoice,
    string Status,
    string? Error,
    bool HasJob,
    DateTime AtUtc);

public sealed record WhatsAppThreadDto(WhatsAppContactRowDto Contact, IReadOnlyList<WhatsAppThreadMessageDto> Messages, bool Truncated);

public static class WhatsAppAdmin
{
    public const int ThreadMessages = 200;
    public const int ReplyMaxLength = 1000;

    public static readonly Error ContactNotFound = Error.NotFound("WHATSAPP_CONTACT_NOT_FOUND", "That WhatsApp contact could not be found.");
    public static readonly Error ReasonRequired = Error.Validation(
        "WHATSAPP_BLOCK_REASON", $"Say why, in 1 to {WhatsAppContact.BlockedReasonMaxLength} characters.");
    public static readonly Error TextRequired = Error.Validation(
        "WHATSAPP_REPLY_TEXT", $"Write the message, in 1 to {ReplyMaxLength} characters.");
    public static readonly Error NotSetUp = Error.Conflict("WHATSAPP_NOT_SET_UP", "WhatsApp is not set up, so nothing can be sent.");
    public static readonly Error WindowClosed = Error.Conflict(
        "WHATSAPP_WINDOW_CLOSED",
        "It has been more than 24 hours since their last message, so WhatsApp only lets us write once they message again.");
    public static readonly Error OptedOut = Error.Conflict("WHATSAPP_OPTED_OUT", "They sent STOP, so nothing may be sent until they send START.");
    public static readonly Error IsBlocked = Error.Conflict("WHATSAPP_BLOCKED", "This number is blocked. Unblock it first.");
    public static readonly Error Busy = Error.Conflict("WHATSAPP_BUSY", "The number's sends are full for this minute. Try again in a moment.");
    public static readonly Error SendFailed = Error.Failure("WHATSAPP_SEND_FAILED", "WhatsApp did not take the message. Nothing was sent.");

    internal static WhatsAppContactRowDto Row(
        WhatsAppContact c, string? accountName, string? accountEmail, int messages, DateTime utcNow)
        => new(
            c.Id, c.Name, c.WaId is null ? null : WhatsAppAccount.Masked(c), c.UserId, accountName, accountEmail,
            c.OptedOut, c.Blocked, c.BlockedReason, c.BlockedAtUtc, c.InWindow(utcNow), c.WantsReminders, messages,
            c.LastInboundAtUtc, c.CreatedAtUtc);

    internal static string Label(WhatsAppContact c)
        => c.WaId is not null ? WhatsAppAccount.Masked(c) : string.IsNullOrWhiteSpace(c.Name) ? "a WhatsApp contact" : c.Name!;
}

/// <param name="Filter">all (default), window (could be written to now), linked, blocked, stopped.</param>
public sealed record GetWhatsAppContactsQuery(string? Search = null, string? Filter = null, int Page = 1, int PageSize = 25)
    : IRequest<Result<PagedResultDto<WhatsAppContactRowDto>>>;

public sealed class GetWhatsAppContactsQueryHandler(IApplicationDbContext db, IDateTimeProvider clock)
    : IRequestHandler<GetWhatsAppContactsQuery, Result<PagedResultDto<WhatsAppContactRowDto>>>
{
    public async Task<Result<PagedResultDto<WhatsAppContactRowDto>>> Handle(GetWhatsAppContactsQuery request, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var pageSize = Math.Clamp(request.PageSize, 1, 100);
        var query = db.WhatsAppContacts.AsNoTracking().AsQueryable();

        var windowFrom = now - WhatsAppContact.ServiceWindow;
        query = (request.Filter ?? "all").Trim().ToLowerInvariant() switch
        {
            "window" => query.Where(c => c.LastInboundAtUtc > windowFrom && c.BlockedAtUtc == null && c.OptedOutAtUtc == null),
            "linked" => query.Where(c => c.UserId != null),
            "blocked" => query.Where(c => c.BlockedAtUtc != null),
            "stopped" => query.Where(c => c.OptedOutAtUtc != null),
            _ => query,
        };

        if (request.Search?.Trim() is { Length: > 0 } search)
        {
            var text = search.ToLowerInvariant();
            var digits = new string(search.Where(char.IsAsciiDigit).ToArray());
            query = query.Where(c =>
                (c.Name != null && c.Name.ToLower().Contains(text))
                || (digits.Length >= 3 && c.WaId != null && c.WaId.Contains(digits))
                || (c.UserId != null && db.Users.Any(u => u.Id == c.UserId
                                                      && (u.Email.ToLower().Contains(text) || u.FullName.ToLower().Contains(text)))));
        }

        var total = await query.CountAsync(ct);
        var page = Math.Clamp(request.Page, 1, Math.Max(1, (int)Math.Ceiling(total / (double)pageSize)));
        var contacts = await query
            .OrderByDescending(c => c.LastInboundAtUtc ?? c.CreatedAtUtc)
            .ThenBy(c => c.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);

        var ids = contacts.Select(c => c.Id).ToList();
        var counts = await db.WhatsAppMessages.AsNoTracking()
            .Where(m => ids.Contains(m.ContactId))
            .GroupBy(m => m.ContactId)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        var userIds = contacts.Where(c => c.UserId != null).Select(c => c.UserId!.Value).Distinct().ToList();
        var users = await db.Users.AsNoTracking()
            .Where(u => userIds.Contains(u.Id))
            .Select(u => new { u.Id, u.FullName, u.Email })
            .ToDictionaryAsync(u => u.Id, ct);

        var rows = contacts.Select(c =>
        {
            var user = c.UserId is { } id && users.TryGetValue(id, out var found) ? found : null;
            return WhatsAppAdmin.Row(c, user?.FullName, user?.Email, counts.GetValueOrDefault(c.Id), now);
        }).ToList();
        return new PagedResultDto<WhatsAppContactRowDto>(rows, page, pageSize, total);
    }
}

/// <summary>A conversation's latest messages, oldest first: what the person wrote, and what went back. Audited.</summary>
public sealed record GetWhatsAppThreadQuery(Guid ContactId) : IRequest<Result<WhatsAppThreadDto>>;

public sealed class GetWhatsAppThreadQueryHandler(IApplicationDbContext db, IAuditLogger audit, IDateTimeProvider clock)
    : IRequestHandler<GetWhatsAppThreadQuery, Result<WhatsAppThreadDto>>
{
    public async Task<Result<WhatsAppThreadDto>> Handle(GetWhatsAppThreadQuery request, CancellationToken ct)
    {
        var contact = await db.WhatsAppContacts.AsNoTracking().FirstOrDefaultAsync(c => c.Id == request.ContactId, ct);
        if (contact is null)
            return WhatsAppAdmin.ContactNotFound;

        var newest = await db.WhatsAppMessages.AsNoTracking()
            .Where(m => m.ContactId == contact.Id)
            .OrderByDescending(m => m.CreatedAtUtc)
            .ThenByDescending(m => m.Id)
            .Take(WhatsAppAdmin.ThreadMessages + 1)
            .Select(m => new WhatsAppThreadMessageDto(
                m.Id,
                m.Direction == WhatsAppDirection.In ? "in" : "out",
                m.Type,
                m.Direction == WhatsAppDirection.In || m.Type == WhatsAppMessage.AdminKind ? m.Text : null,
                m.MimeType,
                m.FileName,
                m.IsVoice,
                m.Status.ToString(),
                m.Error,
                m.JobId != null,
                m.CreatedAtUtc))
            .ToListAsync(ct);
        var truncated = newest.Count > WhatsAppAdmin.ThreadMessages;
        var messages = newest.Take(WhatsAppAdmin.ThreadMessages).Reverse().ToList();

        var user = contact.UserId is { } userId ? await db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct) : null;
        var count = await db.WhatsAppMessages.CountAsync(m => m.ContactId == contact.Id, ct);

        audit.Record(AdminAuditAction.ReadWhatsAppMessages, user, $"Read the WhatsApp conversation with {WhatsAppAdmin.Label(contact)}.");
        await db.SaveChangesAsync(ct);

        return new WhatsAppThreadDto(
            WhatsAppAdmin.Row(contact, user?.FullName, user?.Email, count, clock.UtcNow), messages, truncated);
    }
}

/// <summary>A message an admin writes to the person, sent at once inside their 24-hour window. Audited with its words.</summary>
public sealed record SendWhatsAppAdminMessageCommand(Guid ContactId, string? Text) : IRequest<Result<WhatsAppThreadMessageDto>>;

public sealed class SendWhatsAppAdminMessageCommandHandler(
    IApplicationDbContext db, IWhatsAppClient client, WhatsAppSettings settings, IAuditLogger audit, IDateTimeProvider clock)
    : IRequestHandler<SendWhatsAppAdminMessageCommand, Result<WhatsAppThreadMessageDto>>
{
    public async Task<Result<WhatsAppThreadMessageDto>> Handle(SendWhatsAppAdminMessageCommand request, CancellationToken ct)
    {
        var text = request.Text?.Trim();
        if (string.IsNullOrEmpty(text) || text.Length > WhatsAppAdmin.ReplyMaxLength)
            return WhatsAppAdmin.TextRequired;
        if (!settings.Ready)
            return WhatsAppAdmin.NotSetUp;

        var contact = await db.WhatsAppContacts.FirstOrDefaultAsync(c => c.Id == request.ContactId, ct);
        if (contact is null)
            return WhatsAppAdmin.ContactNotFound;
        var now = clock.UtcNow;
        if (contact.Blocked)
            return WhatsAppAdmin.IsBlocked;
        if (contact.OptedOut)
            return WhatsAppAdmin.OptedOut;
        if (!contact.InWindow(now))
            return WhatsAppAdmin.WindowClosed;
        if (await WhatsAppLimits.OutboundBusyAsync(db, settings, now, ct))
            return WhatsAppAdmin.Busy;

        var sent = await client.SendTextAsync(new WhatsAppRecipient(contact.WaId, contact.UserKey), text, ct);
        if (sent.IsFailure)
            return WhatsAppAdmin.SendFailed;

        var row = WhatsAppMessage.ByAdmin(contact.Id, text, sent.Value, now);
        db.WhatsAppMessages.Add(row);
        var user = contact.UserId is { } userId ? await db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct) : null;
        audit.Record(AdminAuditAction.SendWhatsAppMessage, user, $"Wrote to {WhatsAppAdmin.Label(contact)} on WhatsApp.", text);
        await db.SaveChangesAsync(ct);

        return new WhatsAppThreadMessageDto(
            row.Id, "out", row.Type, row.Text, null, null, false, row.Status.ToString(), null, false, row.CreatedAtUtc);
    }
}

/// <summary>Blocks a number (with the admin's reason) or, with <paramref name="Block"/> false, unblocks it. Audited.</summary>
public sealed record SetWhatsAppBlockCommand(Guid ContactId, bool Block, string? Reason = null) : IRequest<Result<WhatsAppContactRowDto>>;

public sealed class SetWhatsAppBlockCommandHandler(IApplicationDbContext db, IAuditLogger audit, IDateTimeProvider clock)
    : IRequestHandler<SetWhatsAppBlockCommand, Result<WhatsAppContactRowDto>>
{
    public async Task<Result<WhatsAppContactRowDto>> Handle(SetWhatsAppBlockCommand request, CancellationToken ct)
    {
        var contact = await db.WhatsAppContacts.FirstOrDefaultAsync(c => c.Id == request.ContactId, ct);
        if (contact is null)
            return WhatsAppAdmin.ContactNotFound;
        var reason = request.Reason?.Trim();
        if (request.Block && (string.IsNullOrEmpty(reason) || reason.Length > WhatsAppContact.BlockedReasonMaxLength))
            return WhatsAppAdmin.ReasonRequired;

        var now = clock.UtcNow;
        var user = contact.UserId is { } userId ? await db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct) : null;
        if (request.Block)
        {
            contact.Block(reason!, now);
            audit.Record(AdminAuditAction.BlockWhatsAppNumber, user, $"Blocked {WhatsAppAdmin.Label(contact)} on WhatsApp.", reason);
        }
        else
        {
            contact.Unblock();
            audit.Record(AdminAuditAction.UnblockWhatsAppNumber, user, $"Unblocked {WhatsAppAdmin.Label(contact)} on WhatsApp.");
        }
        await db.SaveChangesAsync(ct);

        var count = await db.WhatsAppMessages.CountAsync(m => m.ContactId == contact.Id, ct);
        return WhatsAppAdmin.Row(contact, user?.FullName, user?.Email, count, now);
    }
}

/// <summary>Sets the bot's switches given (a null leaves one as it is). Audited.</summary>
public sealed record SetWhatsAppControlsCommand(bool? AnswerMessages, bool? ChatReplies, bool? Reminders)
    : IRequest<Result<WhatsAppSwitches>>;

public sealed class SetWhatsAppControlsCommandHandler(
    IApplicationDbContext db, ICurrentUser currentUser, IAuditLogger audit, IDateTimeProvider clock)
    : IRequestHandler<SetWhatsAppControlsCommand, Result<WhatsAppSwitches>>
{
    public async Task<Result<WhatsAppSwitches>> Handle(SetWhatsAppControlsCommand request, CancellationToken ct)
    {
        if (currentUser.UserId is null)
            return AdminErrors.NotAuthenticated;

        var now = clock.UtcNow;
        var row = await db.WhatsAppControls.OrderByDescending(c => c.UpdatedAtUtc).FirstOrDefaultAsync(ct);
        if (row is null)
        {
            row = WhatsAppControl.Create(now);
            db.WhatsAppControls.Add(row);
        }
        row.Set(request.AnswerMessages, request.ChatReplies, request.Reminders, currentUser.Email, now);

        static string Word(bool on) => on ? "on" : "off";
        audit.Record(AdminAuditAction.SetWhatsAppControls, null,
            $"WhatsApp switches: answers {Word(row.AnswerMessages)}, AI chat replies {Word(row.ChatReplies)}, reminders {Word(row.Reminders)}.");
        await db.SaveChangesAsync(ct);

        return new WhatsAppSwitches(row.AnswerMessages, row.ChatReplies, row.Reminders, row.UpdatedAtUtc, row.UpdatedByEmail);
    }
}
