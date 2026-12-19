using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;

namespace NoteFusion.Application.Admin.Security;

/// <summary>One wrong password on an admin account: from where, on what device, and which form it was typed into.</summary>
public sealed record AdminFailedAttempt(string? Address, string? Device, string Where, DateTime AtUtc);

/// <summary>
/// The last <see cref="Keep"/> wrong passwords on each admin account, in memory (one instance), so the lockout alert can
/// say where they came from. Admins only; at most <see cref="MaxUsers"/> accounts are held.
/// </summary>
public sealed class AdminFailedSignIns
{
    public const int Keep = 5;
    public const int MaxUsers = 200;

    private readonly object _gate = new();
    private readonly Dictionary<Guid, List<AdminFailedAttempt>> _items = [];

    public void Record(User user, string where, string? address, string? device, DateTime utcNow)
    {
        if (user.Role != UserRole.Admin)
            return;
        var attempt = new AdminFailedAttempt(
            string.IsNullOrWhiteSpace(address) ? null : AdminDevice.Clean(address, 64),
            AdminDevice.Clean(device, 200), AdminDevice.Clean(where, 40) ?? "sign-in", utcNow);
        lock (_gate)
        {
            if (!_items.TryGetValue(user.Id, out var list))
            {
                if (_items.Count >= MaxUsers)
                    _items.Remove(_items.MinBy(i => i.Value[0].AtUtc).Key);
                _items[user.Id] = list = [];
            }
            list.Insert(0, attempt);
            if (list.Count > Keep)
                list.RemoveRange(Keep, list.Count - Keep);
        }
    }

    /// <summary>The newest wrong passwords on the account, newest first.</summary>
    public IReadOnlyList<AdminFailedAttempt> Recent(Guid userId)
    {
        lock (_gate)
            return _items.TryGetValue(userId, out var list) ? list.ToList() : [];
    }
}

/// <summary>
/// Notes a wrong password with the request's address and device (scoped: it reads the request in flight). Only an admin's:
/// any other account's wrong password reads neither the address nor the device.
/// </summary>
public sealed class AdminFailedSignInRecorder(AdminFailedSignIns log, IClientIpAddress address, IClientApp app)
{
    public void Note(User user, string where, DateTime utcNow)
    {
        if (user.Role != UserRole.Admin)
            return;
        log.Record(user, where, address.Current, app.DeviceDetail, utcNow);
    }
}
