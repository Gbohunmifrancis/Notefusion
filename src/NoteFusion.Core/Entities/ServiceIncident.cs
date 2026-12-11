using NoteFusion.Core.Seedwork;
using NoteFusion.Shared.Guards;

namespace NoteFusion.Core.Entities;

/// <summary>
/// A spell in which one of the services the console's Status page watches was down or unhealthy: opened when two looks
/// in a row find it so, ended when two in a row find it well again. What the page's history and uptime are read from,
/// and what the admins' alert emails are claimed on (<see cref="AlertedAtUtc"/>, <see cref="RecoveryAlertedAtUtc"/>).
/// </summary>
public class ServiceIncident : BaseEntity
{
    public const int KeyMaxLength = 40;
    public const int NameMaxLength = 80;
    public const int DetailMaxLength = 400;

    public const string Down = "down";
    public const string Degraded = "degraded";

    private ServiceIncident() { } // EF Core

    /// <summary>The service's key on the Status page (<c>transcriber</c>, <c>website</c>, <c>provider-resend</c>).</summary>
    public string ServiceKey { get; private set; } = "";

    /// <summary>Its name as the page and the emails say it.</summary>
    public string ServiceName { get; private set; } = "";

    /// <summary>The worst it has been during the spell: <see cref="Down"/> or <see cref="Degraded"/>.</summary>
    public string Status { get; private set; } = Down;

    public DateTime StartedAtUtc { get; private set; }

    /// <summary>Null while it lasts.</summary>
    public DateTime? EndedAtUtc { get; private set; }

    /// <summary>What the check said when the spell began.</summary>
    public string Detail { get; private set; } = "";

    /// <summary>What the check said last, while it lasted.</summary>
    public string LastDetail { get; private set; } = "";

    /// <summary>When the admins were emailed that it began (or worsened to down), or last reminded it still lasts.</summary>
    public DateTime? AlertedAtUtc { get; private set; }

    /// <summary>When the admins were told it was over.</summary>
    public DateTime? RecoveryAlertedAtUtc { get; private set; }

    public bool IsOpen => EndedAtUtc is null;

    public static ServiceIncident Open(string key, string name, string status, string detail, DateTime startedAtUtc)
        => new()
        {
            Id = Guid.NewGuid(),
            ServiceKey = Clip(Guard.NotNullOrWhiteSpace(key), KeyMaxLength),
            ServiceName = Clip(Guard.NotNullOrWhiteSpace(name), NameMaxLength),
            Status = status == Degraded ? Degraded : Down,
            StartedAtUtc = startedAtUtc,
            Detail = Clip(detail, DetailMaxLength),
            LastDetail = Clip(detail, DetailMaxLength),
        };

    /// <summary>Still bad: keeps the latest word, and answers true when it has just worsened from unhealthy to down.</summary>
    public bool Still(string status, string detail)
    {
        LastDetail = Clip(detail, DetailMaxLength);
        if (status == Down && Status == Degraded)
        {
            Status = Down;
            return true;
        }
        return false;
    }

    public void Alerted(DateTime utcNow) => AlertedAtUtc = utcNow;

    public void End(DateTime utcNow)
    {
        if (EndedAtUtc is null)
            EndedAtUtc = utcNow < StartedAtUtc ? StartedAtUtc : utcNow;
    }

    public void RecoveryAlerted(DateTime utcNow) => RecoveryAlertedAtUtc = utcNow;

    private static string Clip(string? text, int max)
    {
        var t = (text ?? "").Trim();
        return t.Length <= max ? t : t[..(max - 1)] + "…";
    }
}
