using System.Security.Claims;
using Microsoft.IdentityModel.JsonWebTokens;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Enums;

namespace NoteFusion.Api.Common;

/// <summary>
/// Resolves the authenticated caller from the validated JWT. Inbound claim mapping is turned off in the
/// bearer options, so claims arrive under their raw JWT names (<c>sub</c>, <c>email</c>, <c>name</c>);
/// role is written as the <see cref="ClaimTypes.Role"/> URI by the token service.
/// </summary>
public sealed class CurrentUser : ICurrentUser
{
    private readonly IHttpContextAccessor _http;
    private readonly IActingIdentity? _acting;

    public CurrentUser(IHttpContextAccessor http, IActingIdentity? acting = null)
    {
        _http = http;
        _acting = acting;
    }

    private ClaimsPrincipal? Principal => _http.HttpContext?.User;

    // With no request in flight (a background job such as the WhatsApp worker), whoever the job says it acts for; with
    // one, the token alone, so nothing a client sends can reach the acting identity.
    private bool Background => _http.HttpContext is null;

    public bool IsAuthenticated => Background
        ? _acting?.UserId is not null
        : Principal?.Identity?.IsAuthenticated == true;

    public Guid? UserId
    {
        get
        {
            if (Background)
                return _acting?.UserId;
            var value = Principal?.FindFirstValue(JwtRegisteredClaimNames.Sub)
                        ?? Principal?.FindFirstValue(ClaimTypes.NameIdentifier);
            return Guid.TryParse(value, out var id) ? id : null;
        }
    }

    public UserRole? Role
    {
        get
        {
            var value = Principal?.FindFirstValue(ClaimTypes.Role);
            return Enum.TryParse<UserRole>(value, out var role) ? role : null;
        }
    }

    public string? Email => Principal?.FindFirstValue(JwtRegisteredClaimNames.Email);
    public string? FullName => Principal?.FindFirstValue(JwtRegisteredClaimNames.Name);

    public DateTime? SignedInAtUtc
        => long.TryParse(Principal?.FindFirstValue(Core.Entities.AuthTime.Claim), System.Globalization.NumberStyles.None,
               System.Globalization.CultureInfo.InvariantCulture, out var seconds)
            ? DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime
            : null;

    public Guid? SessionId => Guid.TryParse(Principal?.FindFirstValue(Core.Entities.AdminSession.Claim), out var id) ? id : null;
}
