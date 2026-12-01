using System.Net.Mail;
using System.Text.RegularExpressions;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Inbox.Commands;

/// <summary>
/// <c>POST /api/admin/inbox/compose</c>: an admin writes a letter to anyone, account or not (a partner, a church, a press
/// contact), from any name at the sending domain (francis@, hello@, partnerships@…). It goes as a plain email, each
/// recipient their own copy, replies to the From (the domain's mail servers deliver them: Resend's inbound, or Zoho's), and is refused whole when it
/// would take any of the email plan's windows past its limit (<see cref="IEmailQuota.ReadUsageAsync"/>), so the codes and
/// receipts accounts need are never the email that finds the plan used up. In the audit log; the Sent box lists it.
/// </summary>
/// <remarks>
/// With <paramref name="TemplateKey"/> it goes as that email library template instead of a plain letter
/// (<see cref="Templates.EmailTemplates"/>: the picture <paramref name="ImageKey"/>, which must be one the template allows,
/// and <paramref name="Heading"/>, the subject and the body as the admin left them), still from their From. An address
/// that is an account carries the founder-notes unsubscribe; one whose owner turned email from us off is skipped.
/// </remarks>
public sealed record ComposeEmailCommand(
    string FromLocal,
    string FromName,
    IReadOnlyList<string> To,
    string Subject,
    string Body,
    string? TemplateKey = null,
    string? ImageKey = null,
    string? Heading = null) : IRequest<Result<ComposeEmailResultDto>>;

/// <summary>
/// What went: the From it went from, how many copies, any address the email service refused, and (a template only) any
/// account that turned email from us off and was skipped.
/// </summary>
public sealed record ComposeEmailResultDto(string From, int Sent, IReadOnlyList<string> Failed, IReadOnlyList<string>? Skipped = null);

/// <summary><c>GET /api/admin/inbox/compose</c>: the form's sending domain and a suggested From.</summary>
public sealed record ComposeEmailInfoDto(string Domain, string FromLocal, string FromName);

public sealed record GetComposeEmailInfoQuery : IRequest<Result<ComposeEmailInfoDto>>;

public static partial class ComposeEmailRules
{
    public const int MaxRecipients = 20;
    public const int MaxBody = 20_000;

    /// <summary>The name before the @: lower-case letters, digits, dots, hyphens and underscores, not at either end.</summary>
    public static bool IsLocalPart(string? value) => value is not null && LocalPart().IsMatch(value);

    /// <summary>A plain address (no display name, no line breaks).</summary>
    public static bool IsAddress(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 254 || value.Any(char.IsWhiteSpace) || value.Contains('<'))
            return false;
        try
        {
            return new MailAddress(value).Address.Equals(value, StringComparison.OrdinalIgnoreCase);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    /// <summary>One line: no line breaks (they would start a new header) and nothing a header could mistake for markup.</summary>
    public static bool IsOneLine(string? value) => value is not null && !value.Contains('\n') && !value.Contains('\r');

    [GeneratedRegex("^[a-z0-9](?:[a-z0-9._-]{0,38}[a-z0-9])?$")]
    private static partial Regex LocalPart();
}

public sealed class ComposeEmailCommandValidator : AbstractValidator<ComposeEmailCommand>
{
    public ComposeEmailCommandValidator()
    {
        RuleFor(x => x.FromLocal).Must(ComposeEmailRules.IsLocalPart)
            .WithMessage("The name before the @ can have lower-case letters, numbers, dots, hyphens and underscores.");
        RuleFor(x => x.FromName).NotEmpty().MaximumLength(60).Must(n => ComposeEmailRules.IsOneLine(n) && !n.Contains('<') && !n.Contains('>'))
            .WithMessage("The sender's name is one line, without < or >.");
        RuleFor(x => x.To).NotEmpty().WithMessage("Add at least one address.")
            .Must(t => t.Count <= ComposeEmailRules.MaxRecipients).WithMessage($"At most {ComposeEmailRules.MaxRecipients} addresses at a time.");
        RuleForEach(x => x.To).Must(ComposeEmailRules.IsAddress).WithMessage("\"{PropertyValue}\" isn't an email address.");
        RuleFor(x => x.Subject).NotEmpty().MaximumLength(200).Must(ComposeEmailRules.IsOneLine).WithMessage("The subject is one line.");
        RuleFor(x => x.Body).NotEmpty().MaximumLength(ComposeEmailRules.MaxBody);
        RuleFor(x => x.Heading).MaximumLength(200).Must(h => h is null || ComposeEmailRules.IsOneLine(h)).WithMessage("The heading is one line.");
    }
}

public static class ComposeEmailErrors
{
    public static Error OverLimit(string window, int sent, int limit, int asked) => Error.Validation(
        "EMAIL_LIMIT_REACHED",
        $"That would pass the email plan's limit for {window}: {sent} of {limit} sent, and this is {asked} more. Nothing was sent.");

    public static readonly Error QuotaUnknown = Error.Failure(
        "EMAIL_LIMIT_UNKNOWN", "Couldn't check the email plan's limits just now, so nothing was sent. Try again in a minute.");

    public static Error Failed(string reason) => Error.Failure("EMAIL_SEND_FAILED", $"It didn't send: {reason}");

    public static readonly Error AllUnsubscribed = Error.Validation(
        "EMAIL_ALL_UNSUBSCRIBED", "Nothing was sent: everyone you chose has turned email from us off.");
}

public sealed class ComposeEmailCommandHandler : IRequestHandler<ComposeEmailCommand, Result<ComposeEmailResultDto>>
{
    private readonly IApplicationDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly IEmailSender _email;
    private readonly IEmailQuota _quota;
    private readonly IAuditLogger _audit;
    private readonly Broadcasts.BroadcastSettings _settings;
    private readonly Outreach.IEmailUnsubscribeTokens _tokens;

    public ComposeEmailCommandHandler(
        IApplicationDbContext db, ICurrentUser currentUser, IEmailSender email, IEmailQuota quota, IAuditLogger audit,
        Broadcasts.BroadcastSettings settings, Outreach.IEmailUnsubscribeTokens tokens)
    {
        _db = db;
        _currentUser = currentUser;
        _email = email;
        _quota = quota;
        _audit = audit;
        _settings = settings;
        _tokens = tokens;
    }

    public async Task<Result<ComposeEmailResultDto>> Handle(ComposeEmailCommand request, CancellationToken ct)
    {
        if (_currentUser.UserId is null || _currentUser.Role != UserRole.Admin)
            return AdminErrors.NotAuthenticated;

        var to = request.To.Select(a => a.Trim().ToLowerInvariant()).Distinct().ToList();
        Templates.EmailTemplate? template = null;
        if (!string.IsNullOrWhiteSpace(request.TemplateKey))
        {
            var checkedTemplate = Templates.EmailTemplateErrors.Check(request.TemplateKey, request.ImageKey);
            if (checkedTemplate.IsFailure)
                return checkedTemplate.Error;
            template = checkedTemplate.Value;
        }

        // Never past the plan's limit: the essential mail accounts need must still find room.
        IReadOnlyList<Common.EmailWindowUsage> usage;
        try
        {
            usage = await _quota.ReadUsageAsync(ct);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return ComposeEmailErrors.QuotaUnknown;
        }
        // A letter is one person writing to another (transactional); a library template is marketing mail. Each is
        // measured against the stream that will carry it while the streams are split.
        var stream = template is null ? Common.EmailStreams.Transactional : Common.EmailStreams.Promotional;
        if (usage.FirstOrDefault(w => w.Limit > 0 && (w.Stream is null || w.Stream == stream) && w.Sent + to.Count > w.Limit) is { } full)
            return ComposeEmailErrors.OverLimit(full.Window, full.Sent, full.Limit, to.Count);

        var from = $"{request.FromLocal}@{_email.SendingDomain}";
        var failed = new List<string>();
        var skipped = new List<string>();
        string? reason = null;
        foreach (var address in to)
        {
            var account = await _db.Users.AsNoTracking().Where(u => u.Email.ToLower() == address).Select(u => new { u.Id, u.FullName }).FirstOrDefaultAsync(ct);
            Result sent;
            if (template is null)
            {
                sent = await _email.SendLetterAsync(
                    new OutgoingLetter(new EmailRecipient(address, account?.FullName), request.FromLocal, request.FromName.Trim(), request.Subject.Trim(), request.Body), ct);
            }
            else
            {
                // A template is the kind of email an account can switch off: one that did is not written to.
                if (account is not null && await _db.EmailOptOuts.AnyAsync(o => o.UserId == account.Id, ct))
                {
                    skipped.Add(address);
                    continue;
                }
                var email = Templates.AnnouncementComposer.Build(
                    template, request.ImageKey, request.Subject, request.Heading, request.Body, _settings,
                    account is null ? null : Templates.AnnouncementComposer.UnsubscribeUrl(_settings, _tokens, account.Id),
                    request.FromLocal, request.FromName.Trim());
                sent = await _email.SendAnnouncementAsync(new EmailRecipient(address, account?.FullName), email, EmailKind.Custom, ct);
            }
            if (sent.IsFailure)
            {
                failed.Add(address);
                reason ??= sent.Error.Message;
            }
        }

        var went = to.Count - failed.Count - skipped.Count;
        if (went == 0 && failed.Count == 0)
            return ComposeEmailErrors.AllUnsubscribed;
        if (went == 0)
            return ComposeEmailErrors.Failed(reason ?? "the email service refused it.");

        var target = to.Count == 1 ? await _db.Users.FirstOrDefaultAsync(u => u.Email.ToLower() == to[0], ct) : null;
        var list = to.Count <= 3 ? string.Join(", ", to) : $"{to[0]} and {to.Count - 1} others";
        var what = template is null ? $"Wrote \"{request.Subject.Trim()}\"" : $"Sent the \"{template.Name}\" template (\"{request.Subject.Trim()}\")";
        _audit.Record(AdminAuditAction.SendEmail, target, $"{what} from {from} to {list}.");
        await _db.SaveChangesAsync(ct);
        return new ComposeEmailResultDto(from, went, failed, skipped);
    }
}

public sealed class GetComposeEmailInfoQueryHandler : IRequestHandler<GetComposeEmailInfoQuery, Result<ComposeEmailInfoDto>>
{
    private readonly IApplicationDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly IEmailSender _email;

    public GetComposeEmailInfoQueryHandler(IApplicationDbContext db, ICurrentUser currentUser, IEmailSender email)
    {
        _db = db;
        _currentUser = currentUser;
        _email = email;
    }

    public async Task<Result<ComposeEmailInfoDto>> Handle(GetComposeEmailInfoQuery request, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } adminId || _currentUser.Role != UserRole.Admin)
            return AdminErrors.NotAuthenticated;
        var name = await _db.Users.AsNoTracking().Where(u => u.Id == adminId).Select(u => u.FullName).FirstOrDefaultAsync(ct) ?? "NoteFusion";
        var first = name.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "hello";
        var local = new string(first.ToLowerInvariant().Where(c => c is >= 'a' and <= 'z' or >= '0' and <= '9').ToArray());
        return new ComposeEmailInfoDto(_email.SendingDomain, ComposeEmailRules.IsLocalPart(local) ? local : "hello", $"{first} from NoteFusion");
    }
}
