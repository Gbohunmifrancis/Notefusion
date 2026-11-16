using NoteFusion.Core.Seedwork;
using NoteFusion.Shared.Guards;

namespace NoteFusion.Core.Entities;

/// <summary>
/// One person's thread with NoteFusion's support (the chat widget on the website, the web app and the phone). A
/// signed-in person has one thread, tied to their account; a website visitor's is tied to a random key their browser
/// keeps (only its SHA-256 here), with the name and email they chose to leave. A closed thread opens again when they
/// write. The admin console answers it live.
/// </summary>
public class SupportConversation : BaseEntity
{
    public const int NameMaxLength = 80;
    public const int EmailMaxLength = 200;
    public const int PathMaxLength = 200;

    public const string FromSite = "site";
    public const string FromWebApp = "web";
    public const string FromPhone = "app";

    private SupportConversation() { } // EF Core

    /// <summary>The account, when the person was signed in; null for a website visitor.</summary>
    public Guid? UserId { get; private set; }

    /// <summary>Hex SHA-256 of a visitor's key; null for an account's thread.</summary>
    public string? VisitorKeyHash { get; private set; }

    /// <summary>What a visitor called themselves; an account's thread shows the account's name instead.</summary>
    public string? Name { get; private set; }

    /// <summary>Where a visitor asked to be answered if they have left.</summary>
    public string? Email { get; private set; }

    /// <summary><see cref="FromSite"/>, <see cref="FromWebApp"/> or <see cref="FromPhone"/>: where the last message came from.</summary>
    public string Source { get; private set; } = FromSite;

    /// <summary>The page or screen the last message was sent from.</summary>
    public string? Path { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }
    public DateTime LastMessageAtUtc { get; private set; }
    public DateTime? LastCustomerMessageAtUtc { get; private set; }
    public DateTime? AdminReadAtUtc { get; private set; }
    public DateTime? CustomerReadAtUtc { get; private set; }
    public DateTime? ClosedAtUtc { get; private set; }

    /// <summary>
    /// The customer message the assistant last looked at to answer while no one was in (its time): each message is
    /// looked at once, whether or not it could be answered.
    /// </summary>
    public DateTime? AutoReplyCheckedAtUtc { get; private set; }

    /// <summary>
    /// When the customer was asked whether our answer sorted it out (an email and a note in the chat), after going quiet;
    /// cleared when they write. The thread closes a few days after it if they stay quiet.
    /// </summary>
    public DateTime? FollowUpSentAtUtc { get; private set; }

    /// <summary>
    /// When the assistant told the customer a person would reply and emailed the admins why; cleared when an admin
    /// answers. While it is set, the assistant neither says so again nor emails again.
    /// </summary>
    public DateTime? NeedsPersonSinceUtc { get; private set; }

    public bool IsClosed => ClosedAtUtc is not null;

    /// <summary>Something the customer wrote that no admin has opened since.</summary>
    public bool UnreadByAdmin => LastCustomerMessageAtUtc is { } at && (AdminReadAtUtc is null || AdminReadAtUtc < at);

    public static SupportConversation ForAccount(Guid userId, DateTime utcNow)
        => new()
        {
            Id = Guid.NewGuid(),
            UserId = Guard.AgainstEmpty(userId),
            CreatedAtUtc = utcNow,
            LastMessageAtUtc = utcNow,
        };

    public static SupportConversation ForVisitor(string visitorKeyHash, DateTime utcNow)
        => new()
        {
            Id = Guid.NewGuid(),
            VisitorKeyHash = Guard.NotNullOrWhiteSpace(visitorKeyHash),
            CreatedAtUtc = utcNow,
            LastMessageAtUtc = utcNow,
        };

    /// <summary>The customer wrote: the thread is open again and unread in the console.</summary>
    public void CustomerWrote(string source, string? path, string? name, string? email, DateTime utcNow)
    {
        Source = source is FromWebApp or FromPhone ? source : FromSite;
        Path = Clip(path, PathMaxLength);
        if (UserId is null)
        {
            Name = Clip(name, NameMaxLength) ?? Name;
            Email = Clip(email, EmailMaxLength)?.ToLowerInvariant() ?? Email;
        }
        LastMessageAtUtc = utcNow;
        LastCustomerMessageAtUtc = utcNow;
        CustomerReadAtUtc = utcNow;
        ClosedAtUtc = null;
        FollowUpSentAtUtc = null;
    }

    /// <summary>The assistant wrote (an automatic answer or a follow-up note): no admin has read anything by it.</summary>
    public void AssistantWrote(DateTime utcNow) => LastMessageAtUtc = utcNow;

    public void FollowedUp(DateTime utcNow) => FollowUpSentAtUtc = utcNow;

    /// <summary>The assistant handed the thread to a person (the customer told, the admins emailed).</summary>
    public void NeedsPerson(DateTime utcNow) => NeedsPersonSinceUtc ??= utcNow;

    /// <summary>An admin answered: read, and a new answer for the assistant to check in about later.</summary>
    public void AdminWrote(DateTime utcNow)
    {
        LastMessageAtUtc = utcNow;
        AdminReadAtUtc = utcNow;
        FollowUpSentAtUtc = null;
        NeedsPersonSinceUtc = null;
    }

    public void ReadByAdmin(DateTime utcNow) => AdminReadAtUtc = utcNow;

    public void ReadByCustomer(DateTime utcNow) => CustomerReadAtUtc = utcNow;

    public void Close(DateTime utcNow) => ClosedAtUtc ??= utcNow;

    public void Reopen() => ClosedAtUtc = null;

    private static string? Clip(string? value, int max)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        value = value.Trim();
        return value.Length <= max ? value : value[..max];
    }
}

/// <summary>One message in a <see cref="SupportConversation"/>: the customer's, an admin's answer, or the assistant's.</summary>
public class SupportMessage : BaseEntity
{
    public const int BodyMaxLength = 2000;

    private SupportMessage() { } // EF Core

    public Guid ConversationId { get; private set; }

    /// <summary>The admin who answered; null for the customer's own message and the assistant's.</summary>
    public Guid? AdminId { get; private set; }

    /// <summary>
    /// Written by NoteFusion's assistant, not a person: an answer while no one was in, or a follow-up note. Shown as the
    /// assistant's, and never counted as the customer's or as an admin's answer.
    /// </summary>
    public bool Automatic { get; private set; }

    /// <summary>From NoteFusion's side: an admin's answer or the assistant's.</summary>
    public bool FromAdmin => AdminId is not null || Automatic;

    /// <summary>The assistant's message; null when empty.</summary>
    public static SupportMessage? Assistant(Guid conversationId, string? body, DateTime utcNow)
    {
        var message = Create(conversationId, null, body, utcNow);
        if (message is not null)
            message.Automatic = true;
        return message;
    }

    /// <summary>The words; empty for a picture sent without any.</summary>
    public string Body { get; private set; } = string.Empty;

    public DateTime CreatedAtUtc { get; private set; }

    /// <summary>The picture's size as stored (a <see cref="SupportPicture"/> under this message's id); null without one.</summary>
    public int? PictureWidth { get; private set; }

    public int? PictureHeight { get; private set; }

    public bool HasPicture => PictureWidth is not null;

    /// <summary>
    /// A message carrying a picture (already checked and re-encoded), with or without words. The picture's own row is
    /// <see cref="SupportPicture.For"/> this message.
    /// </summary>
    public static SupportMessage WithPicture(Guid conversationId, Guid? adminId, string? body, int width, int height, DateTime utcNow)
    {
        var text = body?.Trim() ?? string.Empty;
        return new SupportMessage
        {
            Id = Guid.NewGuid(),
            ConversationId = Guard.AgainstEmpty(conversationId),
            AdminId = adminId,
            Body = text.Length <= BodyMaxLength ? text : text[..BodyMaxLength],
            CreatedAtUtc = utcNow,
            PictureWidth = Guard.InRange(width, 1, 100_000),
            PictureHeight = Guard.InRange(height, 1, 100_000),
        };
    }

    /// <summary>Null for an empty message; a long one is cut at <see cref="BodyMaxLength"/>.</summary>
    public static SupportMessage? Create(Guid conversationId, Guid? adminId, string? body, DateTime utcNow)
    {
        var text = body?.Trim();
        if (string.IsNullOrEmpty(text))
            return null;
        return new SupportMessage
        {
            Id = Guid.NewGuid(),
            ConversationId = Guard.AgainstEmpty(conversationId),
            AdminId = adminId,
            Body = text.Length <= BodyMaxLength ? text : text[..BodyMaxLength],
            CreatedAtUtc = utcNow,
        };
    }
}

/// <summary>
/// A picture sent in the support chat, kept as the JPEG the server made of it (decoded, turned upright, scaled down and
/// encoded afresh, so nothing of the upload's own bytes or metadata is kept). Its id is its <see cref="SupportMessage"/>'s,
/// and it goes with that message, the thread and the account. Only the thread's customer and the admins are handed it.
/// </summary>
public class SupportPicture : BaseEntity
{
    private SupportPicture() { } // EF Core

    public byte[] Jpeg { get; private set; } = [];

    public DateTime CreatedAtUtc { get; private set; }

    public static SupportPicture For(SupportMessage message, byte[] jpeg)
        => new()
        {
            Id = Guard.AgainstEmpty(message.Id),
            Jpeg = jpeg is { Length: > 0 } ? jpeg : throw new ArgumentException("A picture has bytes.", nameof(jpeg)),
            CreatedAtUtc = message.CreatedAtUtc,
        };
}
