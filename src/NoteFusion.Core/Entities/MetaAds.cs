using NoteFusion.Core.Seedwork;
using NoteFusion.Shared.Guards;

namespace NoteFusion.Core.Entities;

/// <summary>
/// A visit that arrived from a Meta ad: the browser's visitor id, Meta's click id (as the <c>fbc</c> value Meta wants:
/// <c>fb.1.{click ms}.{fbclid}</c>) and the browser's User-Agent (Meta's Conversions API needs it for a website event).
/// Kept only for visits that came from a Meta ad, tied to the account once that browser is signed in, and deleted after
/// <see cref="KeepDays"/>: the only reason it exists is to tell Meta which of its ads led to a sign-up or a purchase.
/// </summary>
public class MetaAdClick : BaseEntity
{
    public const int ClickIdMaxLength = 500;
    public const int UserAgentMaxLength = 512;
    public const int VisitorIdMaxLength = 64;

    /// <summary>Meta credits a conversion to the click for 7 days; the click is kept a little longer, for purchases after it.</summary>
    public const int KeepDays = 28;

    /// <summary>A sign-up counts for the click when it comes within this many days of it (Meta's click window).</summary>
    public const int ClickWindowDays = 7;

    private MetaAdClick() { } // EF Core

    public string VisitorId { get; private set; } = string.Empty;

    /// <summary>Meta's click id as its <c>fbc</c> parameter.</summary>
    public string Fbc { get; private set; } = string.Empty;

    public string? UserAgent { get; private set; }
    public DateTime ClickedAtUtc { get; private set; }

    /// <summary>The account the browser signed in to after the click; null until then.</summary>
    public Guid? UserId { get; private set; }

    /// <summary>A click from the ad's link (<c>?fbclid=</c>); null when there is no visitor or no click id.</summary>
    public static MetaAdClick? From(string? visitorId, string? fbclid, string? userAgent, DateTime clickedAtUtc)
    {
        var visitor = visitorId?.Trim();
        var click = fbclid?.Trim();
        if (string.IsNullOrEmpty(visitor) || visitor.Length > VisitorIdMaxLength || string.IsNullOrEmpty(click))
            return null;
        var ms = new DateTimeOffset(DateTime.SpecifyKind(clickedAtUtc, DateTimeKind.Utc)).ToUnixTimeMilliseconds();
        var fbc = $"fb.1.{ms}.{click}";
        if (fbc.Length > ClickIdMaxLength)
            return null;
        var agent = userAgent?.Trim();
        return new MetaAdClick
        {
            Id = Guid.NewGuid(),
            VisitorId = visitor,
            Fbc = fbc,
            UserAgent = string.IsNullOrEmpty(agent) ? null : agent.Length <= UserAgentMaxLength ? agent : agent[..UserAgentMaxLength],
            ClickedAtUtc = clickedAtUtc,
        };
    }

    public void LinkTo(Guid userId) => UserId ??= Guard.AgainstEmpty(userId);
}

/// <summary>The conversions told to Meta: a sign-up, a checkout started, a purchase.</summary>
public enum MetaConversionKind
{
    CompleteRegistration = 1,
    InitiateCheckout = 2,
    Purchase = 3,
}

/// <summary>
/// One conversion to tell Meta (its Conversions API), for an account that came from a Meta ad: staged once per thing that
/// happened (unique kind + source: the account for a sign-up, the payment for a checkout or purchase), sent by the worker,
/// tried at most <see cref="MaxAttempts"/> times. Its id is the event id Meta deduplicates on.
/// </summary>
public class MetaConversion : BaseEntity
{
    public const int MaxAttempts = 3;
    public const int ErrorMaxLength = 300;
    public const int ContentNameMaxLength = 100;

    private MetaConversion() { } // EF Core

    public Guid UserId { get; private set; }
    public MetaConversionKind Kind { get; private set; }

    /// <summary>What happened: the account's id for a sign-up, the payment's for a checkout or a purchase.</summary>
    public Guid SourceId { get; private set; }

    public DateTime EventTimeUtc { get; private set; }

    /// <summary>The amount in the currency's minor units (checkout and purchase), and its currency.</summary>
    public long? AmountMinor { get; private set; }
    public string? Currency { get; private set; }

    /// <summary>The plan's name, as Meta's <c>content_name</c>.</summary>
    public string? ContentName { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? SentAtUtc { get; private set; }
    public int Attempts { get; private set; }
    public string? Error { get; private set; }

    public bool IsDue => SentAtUtc is null && Attempts < MaxAttempts;

    public static MetaConversion For(Guid userId, MetaConversionKind kind, Guid sourceId, DateTime eventTimeUtc, DateTime utcNow,
        long? amountMinor = null, string? currency = null, string? contentName = null)
        => new()
        {
            Id = Guid.NewGuid(),
            UserId = Guard.AgainstEmpty(userId),
            Kind = kind,
            SourceId = Guard.AgainstEmpty(sourceId),
            EventTimeUtc = eventTimeUtc,
            AmountMinor = amountMinor,
            Currency = currency?.Trim().ToUpperInvariant(),
            ContentName = contentName is null ? null : contentName.Length <= ContentNameMaxLength ? contentName : contentName[..ContentNameMaxLength],
            CreatedAtUtc = utcNow,
        };

    public void Sent(DateTime utcNow)
    {
        SentAtUtc = utcNow;
        Attempts++;
        Error = null;
    }

    public void Failed(string error)
    {
        Attempts++;
        Error = error.Length <= ErrorMaxLength ? error : error[..ErrorMaxLength];
    }
}
