using NoteFusion.Shared.Guards;

namespace NoteFusion.Core.Entities;

/// <summary>
/// One tip sent to an account's phones as a notification (<c>Application/Me/Tips/TipPushes.cs</c>), or looked at and
/// found to have nothing to say. The row is the claim: it is written before the send, and the unique
/// (<see cref="UserId"/>, <see cref="Key"/>) means a tip about one thing is pushed once, whatever runs twice. The rows
/// are also the limits' memory (one a day, three a week, a habit once a fortnight). They go with the account.
/// </summary>
public class TipPush
{
    /// <summary>No job yet a day after signing up.</summary>
    public const string First = "first";

    /// <summary>A sheet filed by itself and not opened.</summary>
    public const string Open = "open";

    /// <summary>The week's free transcription is back.</summary>
    public const string Week = "week";

    /// <summary>A habit not yet begun (a practice take, four parts, a shared sheet), or a look that found none to suggest.</summary>
    public const string Habit = "habit";

    /// <summary>NoteFusion answers on WhatsApp, told once to someone seen lately whose account no chat is linked to.</summary>
    public const string WhatsApp = "whatsapp";

    public const int KeyMaxLength = 80;
    public const int ErrorMaxLength = 300;

    private TipPush()
    {
    }

    public Guid Id { get; private set; }
    public Guid UserId { get; private set; }

    /// <summary><see cref="First"/>, <see cref="Open"/>, <see cref="Week"/>, <see cref="Habit"/> or <see cref="WhatsApp"/>.</summary>
    public string Kind { get; private set; } = Habit;

    /// <summary>The tip's own key (<c>open:&lt;sheet&gt;</c>, <c>week:20261120</c>, <c>practise:2026-11</c>), or <c>checked-&lt;kind&gt;:&lt;day&gt;</c> for a look with nothing to say.</summary>
    public string Key { get; private set; } = string.Empty;

    public DateTime CreatedAtUtc { get; private set; }

    /// <summary>When the push service took it; null for one not sent (a look with nothing to say, a failure, no phone).</summary>
    public DateTime? SentAtUtc { get; private set; }

    /// <summary>The phones it went to.</summary>
    public int Devices { get; private set; }

    public string? Error { get; private set; }

    public static TipPush Claim(Guid userId, string kind, string key, DateTime utcNow)
        => new()
        {
            Id = Guid.NewGuid(),
            UserId = Guard.AgainstEmpty(userId),
            Kind = Guard.NotNullOrWhiteSpace(kind),
            Key = Guard.NotNullOrWhiteSpace(key).Length > KeyMaxLength ? key[..KeyMaxLength] : key,
            CreatedAtUtc = utcNow,
        };

    public void MarkSent(int devices, DateTime utcNow)
    {
        SentAtUtc = utcNow;
        Devices = devices;
        Error = null;
    }

    public void MarkNotSent(int devices, string? error)
    {
        Devices = devices;
        Error = error is { Length: > ErrorMaxLength } ? error[..ErrorMaxLength] : error;
    }
}
