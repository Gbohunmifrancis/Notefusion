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
/// The website's support chat is Intercom's Messenger. A signed-in person is told to it by a token signed here with the
/// workspace's Messenger secret (<c>Intercom__MessengerSecret</c>, Intercom › Settings › Security), so nobody can open
/// the chat as someone else by typing their id or email into the page. Without the secret there is no token, and the
/// page boots the Messenger with the account's id and email as plain attributes.
/// </summary>
public sealed class IntercomOptions
{
    public const string Section = "Intercom";

    /// <summary>The Messenger's identity-verification secret; empty while it is not set up.</summary>
    public string MessengerSecret { get; set; } = "";
}

/// <summary>The signed identity for the Messenger (<c>intercom_user_jwt</c>), or null while the secret is not set.</summary>
public sealed record IntercomIdentityDto(string? Jwt, DateTime? ExpiresAtUtc);

public sealed record GetIntercomIdentityQuery : IRequest<Result<IntercomIdentityDto>>;

public sealed class GetIntercomIdentityQueryHandler : IRequestHandler<GetIntercomIdentityQuery, Result<IntercomIdentityDto>>
{
    /// <summary>How long a token is good for; the page asks again on its next load.</summary>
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
        if (string.IsNullOrWhiteSpace(_options.MessengerSecret))
            return new IntercomIdentityDto(null, null);

        var email = await _db.Users.AsNoTracking().Where(u => u.Id == id).Select(u => u.Email).FirstOrDefaultAsync(ct);
        if (email is null)
            return Error.Unauthorized("AUTH_REQUIRED", "Sign in first.");

        var expires = _clock.UtcNow.Add(Lifetime);
        return new IntercomIdentityDto(IntercomJwt.Sign(_options.MessengerSecret, id.ToString(), email, expires), expires);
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
