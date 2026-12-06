using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;

namespace NoteFusion.Application.WhatsApp;

/// <summary>
/// What follows a change to an account's WhatsApp link (<see cref="WhatsAppLinkChange"/>), once each, after the change is
/// saved (<c>WhatsAppWorker</c>, every pass): a number connected or replaced tells the account's inbox
/// (<see cref="IEmailSender.SendSecurityNoticeAsync"/>: a security notice, account mail, masked numbers only), and a number
/// let go by a replacement or by the account (never one that unlinked itself in the chat, which was answered there) is
/// told in its chat while its 24-hour window is open and it has not sent STOP. A disconnect by the owner sends no email.
/// Each change is claimed before anything goes, so nothing goes twice; one more than a day old is only marked.
/// </summary>
public sealed record SendWhatsAppLinkNoticesCommand : IRequest<int>;

public sealed class SendWhatsAppLinkNoticesCommandHandler : IRequestHandler<SendWhatsAppLinkNoticesCommand, int>
{
    public const int Batch = 20;

    /// <summary>A change older than this is past telling anyone about.</summary>
    public static readonly TimeSpan TooOld = TimeSpan.FromDays(1);

    /// <summary>The outgoing row's kind for the line to a number that is no longer linked.</summary>
    public const string LetGoKind = "link_ended";

    /// <summary>The line to a number the account let go, or that another number replaced.</summary>
    public const string LetGoLine = "This number is no longer connected to your NoteFusion account. Send *link* any time to connect it again.";

    private readonly IApplicationDbContext _db;
    private readonly IWhatsAppClient _client;
    private readonly IEmailSender _email;
    private readonly IDateTimeProvider _clock;
    private readonly WhatsAppSettings _settings;
    private readonly ILogger<SendWhatsAppLinkNoticesCommandHandler> _logger;

    public SendWhatsAppLinkNoticesCommandHandler(
        IApplicationDbContext db, IWhatsAppClient client, IEmailSender email, IDateTimeProvider clock, WhatsAppSettings settings,
        ILogger<SendWhatsAppLinkNoticesCommandHandler> logger)
    {
        _db = db;
        _client = client;
        _email = email;
        _clock = clock;
        _settings = settings;
        _logger = logger;
    }

    public async Task<int> Handle(SendWhatsAppLinkNoticesCommand request, CancellationToken ct)
    {
        var due = await _db.WhatsAppLinkChanges
            .Where(c => c.NoticeSentAtUtc == null)
            .OrderBy(c => c.AtUtc)
            .Take(Batch)
            .ToListAsync(ct);
        if (due.Count == 0)
            return 0;

        // Claimed first: a crash between here and a send loses a notice, never doubles one.
        var now = _clock.UtcNow;
        foreach (var change in due)
            change.NoticeSent(now);
        await _db.SaveChangesAsync(ct);

        var told = 0;
        foreach (var change in due.Where(c => now - c.AtUtc <= TooOld))
        {
            if (change.Kind is WhatsAppLinkChangeKind.Connected or WhatsAppLinkChangeKind.Replaced)
                await EmailAsync(change, ct);
            if (change.PreviousContactId is { } letGo
                && (change.Kind == WhatsAppLinkChangeKind.Replaced || change.By != WhatsAppLinkChangeBy.Chat))
                await TellLetGoAsync(letGo, ct);
            told++;
        }
        return told;
    }

    private async Task EmailAsync(WhatsAppLinkChange change, CancellationToken ct)
    {
        var user = await _db.Users.AsNoTracking()
            .Where(u => u.Id == change.UserId && u.IsActive)
            .Select(u => new { u.Email, u.FullName })
            .FirstOrDefaultAsync(ct);
        if (user is null)
            return;
        var (subject, heading, body) = Words(change);
        await _email.SendSecurityNoticeAsync(
            new EmailRecipient(user.Email, user.FullName), subject, heading, body,
            ctaText: "Open NoteFusion", ctaUrl: "https://notefusion.studio/app?view=account", ct: ct);
    }

    /// <summary>The email's subject, heading and words for a connection or a replacement; no dash as punctuation.</summary>
    public static (string Subject, string Heading, string Body) Words(WhatsAppLinkChange change)
    {
        const string notYou =
            "Didn't do this? Open your account settings on NoteFusion and disconnect WhatsApp, then change your password, or write to hello@notefusion.studio.";
        return change.Kind == WhatsAppLinkChangeKind.Replaced
            ? ("Your NoteFusion account now uses a new WhatsApp number",
                "WhatsApp changed",
                $"Your NoteFusion account now uses the WhatsApp number {change.Number} instead of {change.PreviousNumber}. "
                + $"{change.PreviousNumber} is no longer connected.\n\n{notYou}")
            : ("WhatsApp is now connected to your NoteFusion account",
                "WhatsApp connected",
                $"The WhatsApp number {change.Number} is now connected to your NoteFusion account. Voice notes, photos and song "
                + $"links sent from it are written out as your transcriptions and kept in your library.\n\n{notYou}");
    }

    private async Task TellLetGoAsync(Guid contactId, CancellationToken ct)
    {
        if (!_settings.Ready)
            return;
        var contact = await _db.WhatsAppContacts.FirstOrDefaultAsync(c => c.Id == contactId, ct);
        // Linked again since (to this account or another), out of the window, or STOP: nothing to say.
        if (contact is null || contact.UserId is not null || contact.OptedOut || contact.Blocked || !contact.InWindow(_clock.UtcNow))
            return;
        var sent = await new WhatsAppReplier(_db, _client, _clock).TextAsync(contact, LetGoLine, LetGoKind, ct);
        if (sent.IsFailure)
            _logger.LogWarning("A WhatsApp link's {Kind} line did not go: {Code}.", LetGoKind, sent.Error.Code);
        await _db.SaveChangesAsync(ct);
    }
}
