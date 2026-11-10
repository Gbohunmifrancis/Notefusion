using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using NoteFusion.Api.Common;
using NoteFusion.Application.Admin.PhoneLock;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;
using NoteFusion.Shared.Results;

namespace NoteFusion.Api.Auth;

/// <summary>
/// Admin must be unlocked, on the phone (board f-admin/10 revised) and in the console (board i-console-lock): every
/// admin request needs an open pass in <see cref="AdminPhoneLockRules.Header"/>. On the phone (a token issued to the app,
/// <see cref="ClientKinds.App"/>) only its fingerprint-locked key or the password plus an emailed code opens one; in the
/// console (every other token) a passkey or the password does. A token taken off either is no use without it.
/// </summary>
public sealed class UnlockedPhoneRequirement : IAuthorizationRequirement;

/// <summary>An admin route the phone may call while Admin is locked: the lock's own, and "Mute 1 hour".</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class AllowLockedPhoneAttribute : Attribute;

/// <summary>
/// A destructive admin action (Suspend, End subscription, Revoke Pro, Change role, a flag): from the phone it wants a
/// fingerprint (or, with no sensor, the password) within <see cref="AdminPhoneLockRules.FreshFor"/>.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class FreshPhoneUnlockAttribute : Attribute;

/// <summary>
/// <c>AdminPhoneLock__Enforce</c>: whether the server asks the phone for its pass. Off while the phones still run an app
/// that cannot get one (the deploy keeps it off until the store build with the fingerprint lock is installed); the
/// app gets and sends a pass either way, so turning it on needs nothing else. <c>AdminPhoneLock__EnforceConsole</c>:
/// the same for the console, on from the start because the console ships with the lock (a switch-off for emergencies).
/// </summary>
public sealed class AdminPhoneLockSettings
{
    public bool Enforce { get; set; } = true;

    public bool EnforceConsole { get; set; } = true;
}

public sealed class UnlockedPhoneHandler : AuthorizationHandler<UnlockedPhoneRequirement>
{
    private readonly IAdminPhoneLock _lock;
    private readonly IHttpContextAccessor _http;
    private readonly IDateTimeProvider _clock;
    private readonly AdminPhoneLockSettings _settings;

    public UnlockedPhoneHandler(
        IAdminPhoneLock phoneLock, IHttpContextAccessor http, IDateTimeProvider clock, AdminPhoneLockSettings? settings = null)
    {
        _lock = phoneLock;
        _http = http;
        _clock = clock;
        _settings = settings ?? new AdminPhoneLockSettings();
    }

    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, UnlockedPhoneRequirement requirement)
    {
        // The phone's rule for app tokens; the console's for every other one, a token with no client named included
        // (it can only have come from a script signing in with the password, which is the console's proof anyway).
        var enforced = context.User.FindFirst(ClientKinds.Claim)?.Value == ClientKinds.App
            ? _settings.Enforce
            : _settings.EnforceConsole;
        if (!enforced)
        {
            context.Succeed(requirement);
            return Task.CompletedTask;
        }

        var http = _http.HttpContext;
        var endpoint = http?.GetEndpoint();
        if (endpoint?.Metadata.GetMetadata<AllowLockedPhoneAttribute>() is not null)
        {
            context.Succeed(requirement);
            return Task.CompletedTask;
        }

        var now = _clock.UtcNow;
        var token = http?.Request.Headers[AdminPhoneLockRules.Header].ToString();
        if (ActiveAccountChecks.UserIdOf(context.User) is not { } userId
            || _lock.Touch(token, userId, now) is not { } session)
        {
            context.Fail(new AuthorizationFailureReason(this, AdminPhoneLockErrors.Locked.Code));
            return Task.CompletedTask;
        }

        if (endpoint?.Metadata.GetMetadata<FreshPhoneUnlockAttribute>() is not null
            && now - session.UnlockedAtUtc > AdminPhoneLockRules.FreshFor)
        {
            context.Fail(new AuthorizationFailureReason(this, AdminPhoneLockErrors.ConfirmRequired.Code));
            return Task.CompletedTask;
        }

        context.Succeed(requirement);
        return Task.CompletedTask;
    }
}

/// <summary>
/// What an admin route answers when it turns a caller away. To an admin whose Admin is locked: why
/// (<c>ADMIN_LOCKED</c>, <c>ADMIN_CONFIRM_REQUIRED</c>) in the API's own error shape, so the app locks Admin or asks for
/// the fingerprint rather than showing a bare 403. To everyone else (no token, a forged one, an account that is not an
/// admin): 404 with nothing in it, exactly what a route that does not exist answers, so the admin routes cannot be told
/// from made-up ones. The one exception is an admin's own token that has run out (<see cref="AdminRouteGuard"/>), which
/// keeps its 401 so the console and the app refresh it. Every other route's outcome is the framework's.
/// </summary>
public sealed class UnlockedPhoneResultHandler : IAuthorizationMiddlewareResultHandler
{
    private readonly AuthorizationMiddlewareResultHandler _default = new();

    public async Task HandleAsync(
        RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult authorizeResult)
    {
        var adminRoute = policy.Requirements.OfType<CurrentAdminRequirement>().Any();
        if (adminRoute && !authorizeResult.Succeeded && !await AdminRouteGuard.IsKnownAdminAsync(context, authorizeResult))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        var reason = authorizeResult.Forbidden
            ? authorizeResult.AuthorizationFailure?.FailureReasons.FirstOrDefault(r => r.Handler is UnlockedPhoneHandler)
            : null;
        if (reason is null)
        {
            await _default.HandleAsync(next, context, policy, authorizeResult);
            return;
        }

        var error = reason.Message == AdminPhoneLockErrors.ConfirmRequired.Code
            ? AdminPhoneLockErrors.ConfirmRequired
            : AdminPhoneLockErrors.Locked;
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        await context.Response.WriteAsJsonAsync(new ApiError(error.Code, error.Message));
    }
}
