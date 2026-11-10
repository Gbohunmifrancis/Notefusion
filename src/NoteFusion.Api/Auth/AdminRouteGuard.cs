using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using NoteFusion.Api.Common;
using NoteFusion.Application.Admin.Security;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Enums;

namespace NoteFusion.Api.Auth;

/// <summary>
/// Who an admin route owes an honest answer to. Everyone else gets the 404 of a route that is not there
/// (<see cref="UnlockedPhoneResultHandler"/>), and each such refusal is counted (<see cref="AdminProbeLog"/>).
/// </summary>
public static class AdminRouteGuard
{
    private const string ExpiredAdminToken = "nf.admin.expired-token";

    /// <summary>
    /// Marks a request whose token was ours, was an admin's and has only run out. The signature is checked before the
    /// lifetime, so an expired token that reaches here was signed with our key and its role can be believed; a forged
    /// one fails on the signature and is never marked.
    /// </summary>
    public static Task NoteExpiredAdminTokenAsync(AuthenticationFailedContext context)
    {
        if (context.Exception is not SecurityTokenExpiredException)
            return Task.CompletedTask;
        var header = context.Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return Task.CompletedTask;
        try
        {
            var token = new JsonWebToken(header["Bearer ".Length..].Trim());
            if (token.Claims.Any(c => c.Type is ClaimTypes.Role or "role" && c.Value == nameof(UserRole.Admin)))
                context.HttpContext.Items[ExpiredAdminToken] = true;
        }
        catch (ArgumentException)
        {
            // Not a token we can read: no mark.
        }
        return Task.CompletedTask;
    }

    /// <summary>
    /// Whether the caller an admin route refused is an admin all the same: one whose token has run out (to be refreshed),
    /// or one the database still calls an admin (locked, or asked to confirm).
    /// </summary>
    public static async Task<bool> IsKnownAdminAsync(HttpContext context, PolicyAuthorizationResult result)
    {
        if (result.Challenged)
            return context.Items.ContainsKey(ExpiredAdminToken);
        if (!context.User.IsInRole(nameof(UserRole.Admin)) || ActiveAccountChecks.UserIdOf(context.User) is not { } userId)
            return false;
        var services = context.RequestServices;
        var access = await services.GetRequiredService<UserAccessCache>()
            .GetAsync(userId, services.GetRequiredService<IApplicationDbContext>(), context.RequestAborted);
        return access.IsAdmin;
    }
}

/// <summary>
/// Counts every admin request answered 404 to a caller who is not an admin (<see cref="AdminProbeLog"/>): the refusals
/// above, and guesses at admin routes that do not exist. An admin's own 404 (a user that was deleted, a mistyped id) is
/// not a probe.
/// </summary>
public sealed class AdminProbeMiddleware
{
    private readonly RequestDelegate _next;

    public AdminProbeMiddleware(RequestDelegate next) => _next = next;

    public async Task InvokeAsync(HttpContext context, AdminProbeLog probes, IClientIpAddress address, IDateTimeProvider clock)
    {
        await _next(context);
        if (!context.Request.Path.StartsWithSegments("/api/admin", StringComparison.OrdinalIgnoreCase)
            || context.User.IsInRole(nameof(UserRole.Admin)))
            return;

        // The right path with the wrong verb is answered 405 with an Allow header by routing itself, before any policy
        // is read: that tells an outsider which admin routes exist. It has no body, so it is still ours to change.
        if (context.Response.StatusCode == StatusCodes.Status405MethodNotAllowed && !context.Response.HasStarted)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            context.Response.Headers.Remove("Allow");
        }
        if (context.Response.StatusCode == StatusCodes.Status404NotFound)
            probes.Record(address.Current, clock.UtcNow);
    }
}
