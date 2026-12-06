using NoteFusion.Application.Activity;
using NoteFusion.Application.Auth.Dtos;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Common.Settings;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;

namespace NoteFusion.Application.Auth.Services;

/// <inheritdoc />
public sealed class TokenIssuer : ITokenIssuer
{
    private readonly IJwtTokenService _jwt;
    private readonly ISecureTokenGenerator _tokenGenerator;
    private readonly IApplicationDbContext _db;
    private readonly IDateTimeProvider _clock;
    private readonly AuthSettings _settings;
    private readonly IClientApp? _clientApp;
    private readonly IClientIpAddress? _ip;
    private readonly IDeviceFingerprint? _device;

    public TokenIssuer(
        IJwtTokenService jwt,
        ISecureTokenGenerator tokenGenerator,
        IApplicationDbContext db,
        IDateTimeProvider clock,
        AuthSettings settings,
        IClientApp? clientApp = null,
        IClientIpAddress? ip = null,
        IDeviceFingerprint? device = null)
    {
        _jwt = jwt;
        _tokenGenerator = tokenGenerator;
        _db = db;
        _clock = clock;
        _settings = settings;
        _clientApp = clientApp;
        _ip = ip;
        _device = device;
    }

    public TokenPairResponse Issue(User user, string? client = null, Guid? sessionId = null, DateTime? signedInAtUtc = null)
    {
        client ??= _clientApp?.Current;
        var access = _jwt.GenerateAccessToken(user, client, sessionId, signedInAtUtc);

        var secret = _tokenGenerator.GenerateToken();
        var now = _clock.UtcNow;
        var refreshToken = RefreshToken.Issue(
            user.Id,
            RefreshTokenSecrets.Hash(secret),
            now,
            now.AddDays(_settings.RefreshTokenDays),
            client,
            sessionId,
            signedInAtUtc);

        _db.RefreshTokens.Add(refreshToken);

        // The plain refresh token embeds its row id so it can be looked up on refresh
        // (the stored hash is not itself queryable). Only the secret half is hashed.
        var plainRefresh = CompositeTokenCodec.Compose(refreshToken.Id, secret);
        return new TokenPairResponse(access.Value, plainRefresh, access.ExpiresInSeconds);
    }

    public TokenPairResponse IssueForSignIn(User user, string method, bool newAccount = false)
    {
        // An admin's sign-in starts a session the console's Security page lists and can end (AdminSessions).
        Guid? sessionId = user.Role == UserRole.Admin ? Guid.NewGuid() : null;
        var tokens = Issue(user, null, sessionId, _clock.UtcNow);
        var client = ActivityClient.From(_clientApp?.Current);
        var detail = $"method={method}";
        if (newAccount)
            _db.UserActivities.Add(UserActivity.Record(user.Id, UserActivity.SignUp, detail, client, _clock.UtcNow));
        _db.UserActivities.Add(UserActivity.Record(user.Id, UserActivity.SignIn, detail, client, _clock.UtcNow));
        // The phone or browser it signed in on, so a second account made on it is seen at once (SharedDevices).
        Admin.SharedDevices.AccountDeviceLog.Note(_db, user.Id, _device?.Current, _clock.UtcNow);
        // An admin's sign-in is kept to tell their own devices from an intruder's (AdminSignIns).
        var signIn = Admin.Security.AdminSignInRecorder.Record(_db, user, method, client, _clientApp, _ip, _clock.UtcNow);
        if (sessionId is { } id)
            Admin.Security.AdminSessionRecorder.Start(_db, id, user, signIn, method, _clientApp, _ip, _clock.UtcNow);
        return tokens;
    }
}
