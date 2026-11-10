using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common.Interfaces;

namespace NoteFusion.Application.Admin.PhoneLock;

/// <summary><c>AdminPhoneLock__RequirePasskey</c>: on unless an admin who lost every passkey has to be let back in.</summary>
public sealed class ConsolePasskeySettings
{
    public bool RequirePasskey { get; set; } = true;
}

/// <summary>
/// Once an admin has a passkey, the password alone no longer opens the console: a password that was phished, reused or
/// reset through the admin's inbox gets a sign-in and a locked console. An admin with no passkey yet keeps the password,
/// so the first passkey can be added; from then on the passkey is the only key (and a remembered browser's token, which
/// only a passkey unlock can make).
/// </summary>
public sealed class ConsolePasskeyRule
{
    private readonly IApplicationDbContext _db;
    private readonly ConsolePasskeySettings _settings;

    public ConsolePasskeyRule(IApplicationDbContext db, ConsolePasskeySettings? settings = null)
    {
        _db = db;
        _settings = settings ?? new ConsolePasskeySettings();
    }

    /// <summary>Whether <paramref name="userId"/>'s password may open a console pass.</summary>
    public async Task<bool> PasswordOpensConsoleAsync(Guid userId, CancellationToken ct)
        => !_settings.RequirePasskey || !await _db.Passkeys.AnyAsync(p => p.UserId == userId, ct);
}
