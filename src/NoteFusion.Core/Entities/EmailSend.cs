using System.Security.Cryptography;
using System.Text;
using NoteFusion.Core.Enums;
using NoteFusion.Core.Seedwork;

namespace NoteFusion.Core.Entities;

/// <summary>
/// One email the provider accepted, and what kind it was: the count the sending quota is read from (the
/// provider's plan caps mail per day and per month). No recipient and no content, only the kind and the time.
/// </summary>
public class EmailSend : BaseEntity
{
    private EmailSend() { } // EF Core

    public EmailKind Kind { get; private set; }

    public DateTime SentAtUtc { get; private set; }

    /// <summary>
    /// SHA-256 of the address it went to (lowercase), never the address: what lets the quota count one inbox's
    /// mail (<c>EmailBudget.PerRecipientDaily</c>). Null on rows from before it was kept.
    /// </summary>
    public string? RecipientHash { get; private set; }

    /// <summary>
    /// The provider that took it (<c>resend</c>, <c>cloudflare</c>, <c>log</c>): which stream's windows count it while
    /// transactional mail has a provider of its own. Null on rows from before it was kept (all Resend's).
    /// </summary>
    public string? Provider { get; private set; }

    /// <summary>How long <see cref="Provider"/> may be.</summary>
    public const int ProviderMaxLength = 16;

    public static EmailSend Record(EmailKind kind, DateTime utcNow, string? recipient = null, string? provider = null)
        => new()
        {
            Id = Guid.NewGuid(), Kind = kind, SentAtUtc = utcNow, RecipientHash = HashOf(recipient),
            Provider = string.IsNullOrWhiteSpace(provider) ? null
                : provider.Length <= ProviderMaxLength ? provider : provider[..ProviderMaxLength],
        };

    public static string? HashOf(string? address)
        => string.IsNullOrWhiteSpace(address)
            ? null
            : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(address.Trim().ToLowerInvariant())));
}
