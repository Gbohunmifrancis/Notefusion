using NoteFusion.Core.Seedwork;
using NoteFusion.Shared.Guards;

namespace NoteFusion.Core.Entities;

public enum WhatsAppDirection
{
    /// <summary>A message the person sent us (one webhook delivery's message).</summary>
    In = 0,

    /// <summary>
    /// A message we sent them: kept as a light log (its type and Meta's id); its words only for a chat reply the bot
    /// wrote (<see cref="WhatsAppMessage.Outbound"/>'s text) and an admin's message, so the conversation reads both ways.
    /// </summary>
    Out = 1,
}

public enum WhatsAppMessageStatus
{
    /// <summary>Stored from the webhook, not yet looked at.</summary>
    Received = 0,

    /// <summary>Being handled now.</summary>
    Processing = 1,

    /// <summary>Its transcription is running (<see cref="WhatsAppMessage.JobId"/>); the sheet is sent when it settles.</summary>
    Waiting = 2,

    /// <summary>Answered (or, for an outgoing row, sent).</summary>
    Replied = 3,

    /// <summary>Nothing to send: opted out, over the hourly cap, or the 24-hour window had closed.</summary>
    Skipped = 4,

    /// <summary>It could not be handled; <see cref="WhatsAppMessage.Error"/> says why.</summary>
    Failed = 5,
}

/// <summary>
/// One WhatsApp message, in or out. An incoming one is the work item: stored by the webhook (deduplicated on Meta's
/// <c>wamid</c>, as Meta redelivers for up to 36 hours), then answered by the worker; one that became a transcription
/// waits on its job and is answered with the sheet. Outgoing rows log that a reply went (its kind and Meta's id), and
/// keep the words only of what the bot wrote in conversation and what an admin wrote.
/// </summary>
public class WhatsAppMessage : BaseEntity
{
    private WhatsAppMessage() { } // EF Core

    public const int WaMessageIdMaxLength = 128;
    public const int RepliedToWaMessageIdMaxLength = 128;
    public const int TypeMaxLength = 20;
    public const int TextMaxLength = 2000;
    public const int MediaIdMaxLength = 128;
    public const int MimeTypeMaxLength = 100;
    public const int FileNameMaxLength = 200;
    public const int JobIdMaxLength = 64;
    public const int ErrorMaxLength = 300;

    /// <summary>How many times a failed reply is tried before the row is given up as failed.</summary>
    public const int MaxAttempts = 3;

    public Guid ContactId { get; private set; }
    public WhatsAppDirection Direction { get; private set; }

    /// <summary>Meta's message id ("wamid…"): unique, so a redelivered message is stored once.</summary>
    public string? WaMessageId { get; private set; }

    /// <summary>Meta's id of the message this one replies to, when it quotes one (a singer's "alto" to a sheet message).</summary>
    public string? RepliedToWaMessageId { get; private set; }

    /// <summary>Meta's message type (text, audio, image, document, interactive…) or, for an outgoing row, what we sent.</summary>
    public string Type { get; private set; } = string.Empty;

    /// <summary>A text message's words, a caption, or a button's id; for an outgoing row, a chat reply's or an admin's words.</summary>
    public string? Text { get; private set; }

    public string? MediaId { get; private set; }
    public string? MimeType { get; private set; }
    public string? FileName { get; private set; }

    /// <summary>Recorded with WhatsApp's own voice recorder (a voice note), not an audio file.</summary>
    public bool IsVoice { get; private set; }

    /// <summary>The worker's job id once the message became a transcription.</summary>
    public string? JobId { get; private set; }

    /// <summary>True when the job is the anonymous preview (an unlinked contact), false for an account's own job.</summary>
    public bool IsPreview { get; private set; }

    public WhatsAppMessageStatus Status { get; private set; }
    public string? Error { get; private set; }

    /// <summary>Failed reply attempts so far.</summary>
    public int Attempts { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? ProcessedAtUtc { get; private set; }
    public DateTime? RepliedAtUtc { get; private set; }

    public static WhatsAppMessage Inbound(
        Guid contactId, string waMessageId, string type, string? text, string? mediaId, string? mimeType, string? fileName,
        bool isVoice, DateTime utcNow, string? repliedToWaMessageId = null)
        => new()
        {
            ContactId = Guard.AgainstEmpty(contactId),
            Direction = WhatsAppDirection.In,
            WaMessageId = Clip(Guard.NotNullOrWhiteSpace(waMessageId), WaMessageIdMaxLength),
            RepliedToWaMessageId = Clip(repliedToWaMessageId, RepliedToWaMessageIdMaxLength),
            Type = Clip(string.IsNullOrWhiteSpace(type) ? "unknown" : type.Trim(), TypeMaxLength)!,
            Text = Clip(text, TextMaxLength),
            MediaId = Clip(mediaId, MediaIdMaxLength),
            MimeType = Clip(mimeType, MimeTypeMaxLength),
            FileName = Clip(fileName, FileNameMaxLength),
            IsVoice = isVoice,
            Status = WhatsAppMessageStatus.Received,
            CreatedAtUtc = utcNow,
        };

    /// <summary>The kind of a message an admin wrote from the console: the one outgoing row that keeps its words.</summary>
    public const string AdminKind = "admin";

    /// <summary>
    /// A message an admin wrote to the person from the console's WhatsApp page. Unlike the bot's replies its words are
    /// kept, so the conversation reads as it was had (the privacy policy says so).
    /// </summary>
    public static WhatsAppMessage ByAdmin(Guid contactId, string text, string? waMessageId, DateTime utcNow)
        => new()
        {
            ContactId = Guard.AgainstEmpty(contactId),
            Direction = WhatsAppDirection.Out,
            WaMessageId = Clip(string.IsNullOrWhiteSpace(waMessageId) ? null : waMessageId, WaMessageIdMaxLength),
            Type = AdminKind,
            Text = Clip(Guard.NotNullOrWhiteSpace(text), TextMaxLength),
            Status = WhatsAppMessageStatus.Replied,
            CreatedAtUtc = utcNow,
            RepliedAtUtc = utcNow,
        };

    /// <summary>
    /// A reply that went out: its kind and Meta's id for it. <paramref name="jobId"/>: the job the message is about, when
    /// it is one (a sheet), so a reply to it finds its sheet. <paramref name="text"/>: only a chat reply the bot wrote
    /// (a greeting, an answer, a thank-you), so the next reply reads the conversation both ways; every fixed reply is
    /// its kind alone.
    /// </summary>
    public static WhatsAppMessage Outbound(
        Guid contactId, string type, string? waMessageId, DateTime utcNow, string? jobId = null, string? text = null)
        => new()
        {
            ContactId = Guard.AgainstEmpty(contactId),
            Direction = WhatsAppDirection.Out,
            WaMessageId = Clip(string.IsNullOrWhiteSpace(waMessageId) ? null : waMessageId, WaMessageIdMaxLength),
            JobId = Clip(jobId, JobIdMaxLength),
            Text = string.IsNullOrWhiteSpace(text) ? null : Clip(text, TextMaxLength),
            Type = Clip(Guard.NotNullOrWhiteSpace(type), TypeMaxLength)!,
            Status = WhatsAppMessageStatus.Replied,
            CreatedAtUtc = utcNow,
            ProcessedAtUtc = utcNow,
            RepliedAtUtc = utcNow,
        };

    /// <summary>Taken up by the worker.</summary>
    public void Begin(DateTime utcNow)
    {
        Status = WhatsAppMessageStatus.Processing;
        ProcessedAtUtc = utcNow;
    }

    /// <summary>Back in the queue after a reply that did not go (<see cref="SendFailed"/>), for the next run.</summary>
    public void Requeue()
    {
        if (Status == WhatsAppMessageStatus.Processing)
            Status = WhatsAppMessageStatus.Received;
    }

    /// <summary>It became a transcription, which the sheet answers when it settles.</summary>
    public void WaitFor(string jobId, bool isPreview, DateTime utcNow)
    {
        JobId = Clip(Guard.NotNullOrWhiteSpace(jobId), JobIdMaxLength);
        IsPreview = isPreview;
        Status = WhatsAppMessageStatus.Waiting;
        ProcessedAtUtc ??= utcNow;
    }

    public void MarkReplied(DateTime utcNow)
    {
        Status = WhatsAppMessageStatus.Replied;
        RepliedAtUtc = utcNow;
        ProcessedAtUtc ??= utcNow;
    }

    public void Skip(DateTime utcNow, string? reason = null)
    {
        Status = WhatsAppMessageStatus.Skipped;
        Error = Clip(reason, ErrorMaxLength);
        ProcessedAtUtc ??= utcNow;
    }

    /// <summary>Given up: <paramref name="error"/> says why (an error code or a short reason, never the person's words).</summary>
    public void Fail(DateTime utcNow, string error)
    {
        Status = WhatsAppMessageStatus.Failed;
        Error = Clip(error, ErrorMaxLength);
        ProcessedAtUtc ??= utcNow;
    }

    /// <summary>
    /// A reply that did not go: counted, and failed for good after <see cref="MaxAttempts"/>; until then it stays as it
    /// was, so the next run tries again. True when it was given up.
    /// </summary>
    public bool SendFailed(DateTime utcNow, string error)
    {
        Attempts++;
        Error = Clip(error, ErrorMaxLength);
        if (Attempts < MaxAttempts)
            return false;
        Fail(utcNow, error);
        return true;
    }

    private static string? Clip(string? text, int max)
        => text is null ? null : text.Length <= max ? text : text[..max];
}
