using NoteFusion.Core.Enums;

namespace NoteFusion.Application.Common.Interfaces;

/// <summary>
/// The email provider's sending quota, read from the sends recorded so far (<see cref="EmailBudget"/> holds the
/// rules). The sender asks before every optional email and records every email the provider accepts; a batch of
/// optional mail asks before claiming each item and stops for the run when the answer is no, so what it held is
/// still due next time. Essential mail a stranger can cause is held by ceilings of its own (<see cref="AllowsAsync"/>);
/// the rest never asks.
/// </summary>
public interface IEmailQuota
{
    /// <summary>
    /// Whether mail of <paramref name="kind"/> is under its share of every capped window (<see cref="EmailBudget.Share"/>:
    /// optional mail, and sign-up mail asked about before an account is made). Logs one line when it is not (the kind,
    /// the window, its count and limit). When the count cannot be read, optional mail's answer is no.
    /// </summary>
    Task<bool> AllowsOptionalAsync(EmailKind kind, CancellationToken ct);

    /// <summary>
    /// Whether this one email may go to <paramref name="recipient"/> now: its kind's share of the windows, its
    /// kind's own daily count and the inbox's (<see cref="EmailBudget.PerRecipientDaily"/>). True for mail that has
    /// no ceiling. The sender asks before every email.
    /// </summary>
    Task<bool> AllowsAsync(EmailKind kind, string recipient, CancellationToken ct)
        => EmailBudget.IsOptional(kind) ? AllowsOptionalAsync(kind, ct) : Task.FromResult(true);

    /// <summary>
    /// Records one email the provider accepted, the inbox it went to as a hash, and the provider that took it
    /// (<see cref="EmailProviders"/>; it decides which stream's windows count it). Never throws, and is not
    /// cancelled: the email went.
    /// </summary>
    Task RecordSentAsync(EmailKind kind, string? recipient = null, string? provider = null);

    /// <summary>
    /// What each capped window has sent against its limit, per stream (<see cref="EmailWindowUsage.Stream"/>): the
    /// System Health card, the broadcast's pace and the console's Write refusal.
    /// </summary>
    Task<IReadOnlyList<EmailWindowUsage>> ReadUsageAsync(CancellationToken ct);
}
