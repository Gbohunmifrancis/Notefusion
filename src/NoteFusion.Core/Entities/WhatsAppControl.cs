using NoteFusion.Core.Seedwork;

namespace NoteFusion.Core.Entities;

/// <summary>
/// The WhatsApp bot's switches an admin sets from the console, one row in all (created on the first change; with none,
/// everything is on). They change what the bot does at once, without a deploy; the number, tokens and caps stay in
/// configuration (<c>WhatsApp__*</c>).
/// </summary>
public class WhatsAppControl : BaseEntity
{
    private WhatsAppControl() { } // EF Core

    /// <summary>Off: messages are stored but not answered (STOP and START still are), and sheets already being written still go out.</summary>
    public bool AnswerMessages { get; private set; } = true;

    /// <summary>Off: a chat message gets the fixed replies in code, never Claude or Gemini.</summary>
    public bool ChatReplies { get; private set; } = true;

    /// <summary>Off: no practice reminder is sent on WhatsApp.</summary>
    public bool Reminders { get; private set; } = true;

    public DateTime UpdatedAtUtc { get; private set; }

    public string? UpdatedByEmail { get; private set; }

    public const int EmailMaxLength = 256;

    public static WhatsAppControl Create(DateTime utcNow) => new() { UpdatedAtUtc = utcNow };

    /// <summary>Sets the switches given; a null leaves that one as it is.</summary>
    public void Set(bool? answerMessages, bool? chatReplies, bool? reminders, string? byEmail, DateTime utcNow)
    {
        if (answerMessages is { } answer) AnswerMessages = answer;
        if (chatReplies is { } chat) ChatReplies = chat;
        if (reminders is { } remind) Reminders = remind;
        UpdatedByEmail = byEmail is null ? null : byEmail.Length <= EmailMaxLength ? byEmail : byEmail[..EmailMaxLength];
        UpdatedAtUtc = utcNow;
    }
}
