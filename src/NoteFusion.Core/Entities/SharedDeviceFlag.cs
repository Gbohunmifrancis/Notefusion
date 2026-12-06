using NoteFusion.Core.Seedwork;

namespace NoteFusion.Core.Entities;

/// <summary>
/// Two accounts seen on the same phone or browser: <see cref="UserId"/> the newer account, <see cref="OtherUserId"/> the
/// older one. Unique on the pair, so each is flagged, and its admins told, once. <see cref="SameName"/> when the two carry
/// the same name. <see cref="NotifiedAtUtc"/> claims the alert before it is sent; a flag found on an account more than a
/// day old (a look back) is recorded without an alert (<see cref="Quiet"/>). Goes with either account.
/// </summary>
public class SharedDeviceFlag : BaseEntity
{
    private SharedDeviceFlag() { } // EF Core

    public Guid UserId { get; private set; }

    public Guid OtherUserId { get; private set; }

    public bool SameName { get; private set; }

    public DateTime DetectedAtUtc { get; private set; }

    public bool Quiet { get; private set; }

    public DateTime? NotifiedAtUtc { get; private set; }

    public static SharedDeviceFlag Raise(Guid newer, Guid older, bool sameName, bool quiet, DateTime utcNow)
    {
        if (newer == older) throw new ArgumentException("An account cannot share a device with itself.", nameof(older));
        return new SharedDeviceFlag
        {
            Id = Guid.NewGuid(),
            UserId = newer,
            OtherUserId = older,
            SameName = sameName,
            DetectedAtUtc = utcNow,
            Quiet = quiet,
            NotifiedAtUtc = quiet ? utcNow : null,
        };
    }
}
