using NoteFusion.Shared.Guards;

namespace NoteFusion.Core.Entities;

/// <summary>
/// An admin's hand on one account's Notes: blocked (with the reason the admin gave), and when an admin last cleared its
/// automatic pause. One row per account, made the first time an admin acts on it, gone with the account. A block stops
/// sending only: the member still reads and deletes their own conversations. The pause itself is not kept here: it is read
/// off the turns Claude declined (<c>AssistantAbuse</c>), counting only those after <see cref="ClearedDeclinesAtUtc"/>, so a
/// cleared pause does not come straight back from the same requests.
/// </summary>
public class AssistantRestriction
{
    public const int ReasonMaxLength = 300;

    private AssistantRestriction() { } // EF Core

    public Guid UserId { get; private set; }
    public bool Blocked { get; private set; }

    /// <summary>Why the admin blocked it, while blocked; null otherwise.</summary>
    public string? Reason { get; private set; }

    /// <summary>The admin who last changed it, and when.</summary>
    public Guid SetByUserId { get; private set; }
    public DateTime SetAtUtc { get; private set; }

    /// <summary>When an admin last cleared the pause: requests declined before it no longer count.</summary>
    public DateTime? ClearedDeclinesAtUtc { get; private set; }

    /// <summary>A row for <paramref name="userId"/>, before an admin's first change to it.</summary>
    public static AssistantRestriction For(Guid userId) => new() { UserId = Guard.AgainstEmpty(userId) };

    public void Block(string reason, Guid adminId, DateTime utcNow)
    {
        var why = Guard.NotNullOrWhiteSpace(reason).Trim();
        Blocked = true;
        Reason = why.Length <= ReasonMaxLength ? why : why[..ReasonMaxLength];
        Set(adminId, utcNow);
    }

    public void Unblock(Guid adminId, DateTime utcNow)
    {
        Blocked = false;
        Reason = null;
        Set(adminId, utcNow);
    }

    public void ClearPause(Guid adminId, DateTime utcNow)
    {
        ClearedDeclinesAtUtc = utcNow;
        Set(adminId, utcNow);
    }

    private void Set(Guid adminId, DateTime utcNow)
    {
        SetByUserId = Guard.AgainstEmpty(adminId);
        SetAtUtc = utcNow;
    }
}
