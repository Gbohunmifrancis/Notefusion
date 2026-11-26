using NoteFusion.Core.Enums;
using NoteFusion.Core.Seedwork;
using NoteFusion.Shared.Guards;

namespace NoteFusion.Core.Entities;

/// <summary>
/// One "Send to everyone" from the console's Mail: a template from the email library (its key and the picture chosen),
/// the words as the admin left them, and who it was for. Each person's copy is an <see cref="EmailBroadcastRecipient"/>,
/// queued when it was sent and delivered over the following days as the email quota allows. No foreign key to the admin
/// who sent it: like the audit log, the row keeps their email and outlives them.
/// </summary>
public sealed class EmailBroadcast : BaseEntity
{
    public const int TemplateKeyMaxLength = 40;
    public const int ImageKeyMaxLength = 40;
    public const int SubjectMaxLength = 200;
    public const int HeadingMaxLength = 200;
    public const int BodyMaxLength = 5000;
    public const int EmailMaxLength = 256;

    private EmailBroadcast() { } // EF Core

    public string TemplateKey { get; private set; } = string.Empty;

    /// <summary>The library picture across the top, or null for none.</summary>
    public string? ImageKey { get; private set; }

    public string Subject { get; private set; } = string.Empty;
    public string Heading { get; private set; } = string.Empty;

    /// <summary>The words, paragraphs split by blank lines.</summary>
    public string Body { get; private set; } = string.Empty;

    /// <summary>Whether admins and the team's own accounts were in the audience.</summary>
    public bool IncludeTeam { get; private set; }

    /// <summary>How many people it was queued for.</summary>
    public int Total { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }
    public string CreatedByEmail { get; private set; } = string.Empty;

    /// <summary>When an admin stopped it: everything still queued then was skipped.</summary>
    public DateTime? StoppedAtUtc { get; private set; }
    public string? StoppedByEmail { get; private set; }

    public static EmailBroadcast Create(
        string templateKey, string? imageKey, string subject, string heading, string body, bool includeTeam, int total,
        string createdByEmail, DateTime utcNow)
        => new()
        {
            Id = Guid.NewGuid(),
            TemplateKey = Guard.NotNullOrWhiteSpace(templateKey),
            ImageKey = string.IsNullOrWhiteSpace(imageKey) ? null : imageKey,
            Subject = Guard.NotNullOrWhiteSpace(subject).Trim(),
            Heading = Guard.NotNullOrWhiteSpace(heading).Trim(),
            Body = Guard.NotNullOrWhiteSpace(body).Trim(),
            IncludeTeam = includeTeam,
            Total = total,
            CreatedByEmail = createdByEmail,
            CreatedAtUtc = utcNow,
        };

    public void Stop(string byEmail, DateTime utcNow)
    {
        StoppedAtUtc ??= utcNow;
        StoppedByEmail ??= byEmail;
    }
}

/// <summary>
/// One person's copy of an <see cref="EmailBroadcast"/>: queued when it was sent, then sent, skipped (with why) or failed.
/// Unique per broadcast and account; goes with the account and with the broadcast.
/// </summary>
public sealed class EmailBroadcastRecipient : BaseEntity
{
    /// <summary>A refused send is tried once more, never a third time.</summary>
    public const int MaxAttempts = 2;

    public const int ErrorMaxLength = 500;

    private EmailBroadcastRecipient() { } // EF Core

    public Guid BroadcastId { get; private set; }
    public Guid UserId { get; private set; }
    public BroadcastRecipientStatus Status { get; private set; }
    public BroadcastSkipReason? SkipReason { get; private set; }
    public int Attempts { get; private set; }
    public DateTime QueuedAtUtc { get; private set; }
    public DateTime? SentAtUtc { get; private set; }

    /// <summary>Why the last attempt failed, capped. Admin-only.</summary>
    public string? LastError { get; private set; }

    public static EmailBroadcastRecipient Queue(Guid broadcastId, Guid userId, DateTime utcNow)
        => new()
        {
            Id = Guid.NewGuid(),
            BroadcastId = Guard.AgainstEmpty(broadcastId),
            UserId = Guard.AgainstEmpty(userId),
            Status = BroadcastRecipientStatus.Queued,
            QueuedAtUtc = utcNow,
        };

    public void MarkSent(DateTime utcNow)
    {
        Attempts++;
        Status = BroadcastRecipientStatus.Sent;
        SentAtUtc = utcNow;
        LastError = null;
    }

    /// <summary>A refused send: queued again for one more try, or Failed once both are spent.</summary>
    public void MarkAttemptFailed(string? error)
    {
        Attempts++;
        LastError = string.IsNullOrWhiteSpace(error)
            ? "Unknown error"
            : error.Length > ErrorMaxLength ? error[..ErrorMaxLength] : error;
        if (Attempts >= MaxAttempts)
            Status = BroadcastRecipientStatus.Failed;
    }

    public void Skip(BroadcastSkipReason reason)
    {
        Status = BroadcastRecipientStatus.Skipped;
        SkipReason = reason;
    }
}
