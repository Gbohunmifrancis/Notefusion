using NoteFusion.Core.Seedwork;

namespace NoteFusion.Core.Entities;

/// <summary>
/// The one admin account allowed to use the admin routes while "Only my account can open the console" is on. At most one
/// row exists, under <see cref="RowId"/>; no row means every admin is an admin. Gone with its account.
/// </summary>
public class AdminConsoleOwner : BaseEntity
{
    public static readonly Guid RowId = new("6f1c2a54-0b7e-4d0e-9a8e-0c5f0a1d0001");

    private AdminConsoleOwner() { } // EF Core

    public Guid UserId { get; private set; }
    public DateTime SetAtUtc { get; private set; }

    public static AdminConsoleOwner Set(Guid userId, DateTime utcNow)
        => new() { Id = RowId, UserId = userId, SetAtUtc = utcNow };

    public void Move(Guid userId, DateTime utcNow)
    {
        UserId = userId;
        SetAtUtc = utcNow;
    }
}
