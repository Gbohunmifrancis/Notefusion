using NoteFusion.Application.Admin.PhoneLock;
using NoteFusion.Application.Auth.Dtos;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;

namespace NoteFusion.Api.Auth;

/// <summary>
/// An admin signing in to the console with the password or a passkey has just given the very proof that unlocks it, so
/// the sign-in's answer carries the console's first pass in <see cref="AdminPhoneLockRules.Header"/> (exposed to the
/// console by CORS) rather than asking twice. The phone app's sign-in gets none: its pass comes from its own key.
/// </summary>
public static class AdminConsolePass
{
    public static async Task AttachAsync(
        HttpContext http, LoginResponse signedIn, IAdminPhoneLock passes, IClientApp client, IDateTimeProvider clock,
        UserAccessCache access, IApplicationDbContext db, CancellationToken ct)
    {
        if (signedIn.User.Role != nameof(UserRole.Admin) || client.Current == ClientKinds.App
            || passes.IsLockedOut(signedIn.User.Id, clock.UtcNow))
            return;
        // An admin the console's owner rule shuts out signs in as any account does, with no pass to open a route that is not there for them.
        if (!(await access.GetAsync(signedIn.User.Id, db, ct)).IsAdmin)
            return;

        var session = passes.Open(signedIn.User.Id, null, clock.UtcNow);
        http.Response.Headers[AdminPhoneLockRules.Header] = session.Token;
    }
}
