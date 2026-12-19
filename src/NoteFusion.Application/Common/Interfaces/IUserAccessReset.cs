namespace NoteFusion.Application.Common.Interfaces;

/// <summary>
/// Forgets what the API remembers of an account's access (active, role, when its sessions were ended), so a change just
/// saved bites on the account's next request rather than when the memory runs out.
/// </summary>
public interface IUserAccessReset
{
    void Forget(Guid userId);

    /// <summary>The console owner just changed: read it afresh on the next request.</summary>
    void ForgetConsoleOwner() { }
}
