using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Support;

/// <summary>
/// The support chat is Intercom's Messenger, on the website and in the Android app. A signed-in person is told to it by
/// a token signed here, so nobody can open the chat as someone else by typing their id or email. Each platform has its
/// own secret in Intercom › Settings › Security: the website's is <c>Intercom__MessengerSecret</c>; the Android app's is
/// the plain environment variable <c>INTERCOM_SECRET_KEY</c> (<see cref="AndroidSecretKey"/>), read on the server only
/// and never sent to the app. Without a platform's secret there is no token: the page boots the Messenger with plain
/// attributes, and the app keeps the person an unidentified visitor.
/// </summary>
public sealed class IntercomOptions
{
    public const string Section = "Intercom";

    /// <summary>The configuration key (an environment variable) the Android app's secret is read from.</summary>
    public const string AndroidSecretKey = "INTERCOM_SECRET_KEY";

    /// <summary>The website Messenger's identity-verification secret; empty while it is not set up.</summary>
    public string MessengerSecret { get; set; } = "";

    /// <summary>The Android app's identity-verification secret (from <see cref="AndroidSecretKey"/>); empty while unset.</summary>
    public string AndroidSecret { get; set; } = "";

    /// <summary>The secret that signs a token for <paramref name="platform"/>: "android" is the app's, anything else the website's.</summary>
    public string SecretFor(string? platform)
        => string.Equals(platform, IntercomPlatforms.Android, StringComparison.OrdinalIgnoreCase) ? AndroidSecret : MessengerSecret;
}

/// <summary>The platforms that ask for a token (<c>?platform=</c>); none is the website.</summary>
public static class IntercomPlatforms
{
    public const string Android = "android";
}

/// <summary>The signed identity for the Messenger (<c>intercom_user_jwt</c>), or null while the platform's secret is not set.</summary>
public sealed record IntercomIdentityDto(string? Jwt, DateTime? ExpiresAtUtc);

/// <summary>The caller's token for <paramref name="Platform"/>'s Messenger ("android" for the app; null for the website).</summary>
public sealed record GetIntercomIdentityQuery(string? Platform = null) : IRequest<Result<IntercomIdentityDto>>;

public sealed class GetIntercomIdentityQueryHandler : IRequestHandler<GetIntercomIdentityQuery, Result<IntercomIdentityDto>>
{
    /// <summary>How long a token is good for; the page asks again on its next load, the app when Intercom asks it to.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);

    private readonly ICurrentUser _user;
    private readonly IApplicationDbContext _db;
    private readonly IDateTimeProvider _clock;
    private readonly IntercomOptions _options;

    public GetIntercomIdentityQueryHandler(
        ICurrentUser user, IApplicationDbContext db, IDateTimeProvider clock, IOptions<IntercomOptions> options)
    {
        _user = user;
        _db = db;
        _clock = clock;
        _options = options.Value;
    }

    public async Task<Result<IntercomIdentityDto>> Handle(GetIntercomIdentityQuery request, CancellationToken ct)
    {
        if (_user.UserId is not { } id)
            return Error.Unauthorized("AUTH_REQUIRED", "Sign in first.");
        var secret = _options.SecretFor(request.Platform);
        if (string.IsNullOrWhiteSpace(secret))
            return new IntercomIdentityDto(null, null);

        var email = await _db.Users.AsNoTracking().Where(u => u.Id == id).Select(u => u.Email).FirstOrDefaultAsync(ct);
        if (email is null)
            return Error.Unauthorized("AUTH_REQUIRED", "Sign in first.");

        var expires = _clock.UtcNow.Add(Lifetime);
        return new IntercomIdentityDto(IntercomJwt.Sign(secret, id.ToString(), email, expires), expires);
    }
}

/// <summary>An HS256 JWT with the claims Intercom reads: <c>user_id</c>, <c>email</c> and <c>exp</c>.</summary>
public static class IntercomJwt
{
    public static string Sign(string secret, string userId, string email, DateTime expiresAtUtc)
    {
        var header = Encode(JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, string> { ["alg"] = "HS256", ["typ"] = "JWT" }));
        var payload = Encode(JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object>
        {
            ["user_id"] = userId,
            ["email"] = email,
            ["exp"] = new DateTimeOffset(DateTime.SpecifyKind(expiresAtUtc, DateTimeKind.Utc)).ToUnixTimeSeconds(),
        }));
        var signed = $"{header}.{payload}";
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        return $"{signed}.{Encode(hmac.ComputeHash(Encoding.ASCII.GetBytes(signed)))}";
    }

    private static string Encode(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
