using System.Text.Json;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Outreach;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Admin.Advisor;

/// <summary>
/// One follow-up as it is sent: the founder's personal note (greeting and sign-off added by the template), with replies to
/// the founder, the one-click unsubscribe of the founder's notes, and at most one button: "upgrade" (the plans) or "app".
/// </summary>
public sealed record AdvisorFollowUpEmail(
    string Subject,
    IReadOnlyList<string> Paragraphs,
    string Cta,
    string FromName,
    string? ReplyTo,
    string UnsubscribeUrl);

/// <summary>
/// <c>POST /api/admin/advisor/people/{id}/send</c>: an admin sends the follow-up they read (Claude's draft or their own
/// words). Optional mail, held by the quota like the founder's outreach (refused <c>ADVISOR_EMAIL_HELD</c>, nothing
/// sent, when optional mail has used its share); never to an account that unsubscribed; at most one to an account in
/// <see cref="RepeatGuard"/> (a second tap). Kept as an <see cref="AdvisorNoteKind.FollowUp"/> note and in the audit log.
/// </summary>
public sealed record SendAdvisorFollowUpCommand(
    Guid UserId,
    string Reason,
    string Subject,
    IReadOnlyList<string> Paragraphs,
    string Cta) : IRequest<Result>;

public sealed class SendAdvisorFollowUpCommandValidator : AbstractValidator<SendAdvisorFollowUpCommand>
{
    public SendAdvisorFollowUpCommandValidator()
    {
        RuleFor(x => x.UserId).NotEmpty();
        RuleFor(x => x.Reason).MaximumLength(40);
        RuleFor(x => x.Subject).NotEmpty().MaximumLength(150);
        RuleFor(x => x.Paragraphs).NotEmpty().Must(p => p.Count <= 8).WithMessage("At most 8 paragraphs.");
        RuleForEach(x => x.Paragraphs).NotEmpty().MaximumLength(2000);
        RuleFor(x => x.Cta).Must(c => c is "upgrade" or "app" or "none").WithMessage("The button is upgrade, app or none.");
    }
}

public static class AdvisorSendErrors
{
    public static readonly Error OptedOut = Error.Validation(
        "ADVISOR_OPTED_OUT", "They unsubscribed from our emails, so this one can't go.");

    public static readonly Error Held = Error.Validation(
        "ADVISOR_EMAIL_HELD", "Optional email has used its share of today's sending limit. Try again later; nothing was sent.");

    public static readonly Error JustSent = Error.Conflict(
        "ADVISOR_JUST_SENT", "A follow-up just went to them.");

    public static Error Failed(string reason) => Error.Failure("ADVISOR_SEND_FAILED", $"It didn't send: {reason}");
}

public sealed class SendAdvisorFollowUpCommandHandler : IRequestHandler<SendAdvisorFollowUpCommand, Result>
{
    public static readonly TimeSpan RepeatGuard = TimeSpan.FromMinutes(10);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly IApplicationDbContext _db;
    private readonly IDateTimeProvider _clock;
    private readonly ICurrentUser _currentUser;
    private readonly IEmailSender _email;
    private readonly IAuditLogger _audit;
    private readonly OutreachSettings _outreach;
    private readonly IEmailUnsubscribeTokens _tokens;
    private readonly AdvisorPageCache? _page;

    public SendAdvisorFollowUpCommandHandler(
        IApplicationDbContext db, IDateTimeProvider clock, ICurrentUser currentUser, IEmailSender email, IAuditLogger audit,
        OutreachSettings outreach, IEmailUnsubscribeTokens tokens, AdvisorPageCache? page = null)
    {
        _page = page;
        _db = db;
        _clock = clock;
        _currentUser = currentUser;
        _email = email;
        _audit = audit;
        _outreach = outreach;
        _tokens = tokens;
    }

    public async Task<Result> Handle(SendAdvisorFollowUpCommand request, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } adminId || _currentUser.Role != UserRole.Admin)
            return AdminErrors.NotAuthenticated;
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == request.UserId, ct);
        if (user is null)
            return UserErrors.NotFound;
        if (await _db.EmailOptOuts.AnyAsync(o => o.UserId == user.Id, ct))
            return AdvisorSendErrors.OptedOut;
        var now = _clock.UtcNow;
        var since = now - RepeatGuard;
        if (await _db.AdvisorNotes.AnyAsync(n => n.Kind == AdvisorNoteKind.FollowUp && n.UserId == user.Id && n.CreatedAtUtc > since, ct))
            return AdvisorSendErrors.JustSent;

        var admin = await _db.Users.AsNoTracking().Where(u => u.Id == adminId).Select(u => u.FullName).FirstOrDefaultAsync(ct);
        var from = !string.IsNullOrWhiteSpace(_outreach.FounderName) ? _outreach.FounderName : AdvisorFactsReader.FirstName(admin ?? "NoteFusion");
        var email = new AdvisorFollowUpEmail(
            request.Subject.Trim(),
            request.Paragraphs.Select(p => p.Trim()).Where(p => p.Length > 0).ToList(),
            request.Cta,
            from,
            string.IsNullOrWhiteSpace(_outreach.ReplyTo) ? null : _outreach.ReplyTo,
            $"{_outreach.ApiBaseUrl.TrimEnd('/')}/api/email/unsubscribe?token={_tokens.Create(user.Id)}");
        var sent = await _email.SendAdvisorFollowUpAsync(new EmailRecipient(user.Email, user.FullName), email, ct);
        if (sent.IsFailure)
            return EmailBudget.IsHeld(sent.Error) ? AdvisorSendErrors.Held : AdvisorSendErrors.Failed(sent.Error.Message);

        _db.AdvisorNotes.Add(AdvisorNote.Create(AdvisorNoteKind.FollowUp, user.Id, adminId,
            JsonSerializer.Serialize(new AdvisorSentNote(request.Reason, email.Subject), Json), now));
        _audit.Record(AdminAuditAction.SendEmail, user, $"Sent an Advisor follow-up \"{email.Subject}\".", request.Reason);
        await _db.SaveChangesAsync(ct);
        _page?.Clear(); // the follow-up list and what was sent just changed
        return Result.Success();
    }
}
