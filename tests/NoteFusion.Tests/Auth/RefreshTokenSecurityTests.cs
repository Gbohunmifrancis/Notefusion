using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Auth.Commands;
using NoteFusion.Application.Auth.Services;
using NoteFusion.Core.Entities;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Auth;

/// <summary>
/// Refresh tokens as a credential: spent once, revoked when the password changes, and a stolen copy coming
/// back costs the thief (and the user) every session. Each request is run on a cleared change tracker, as a
/// fresh request scope would be, so what is asserted is what the database holds.
/// </summary>
public class RefreshTokenSecurityTests
{
    [Fact]
    public async Task An_access_token_lasts_a_quarter_of_an_hour_and_the_refresh_token_carries_the_session()
    {
        using var h = new TestHarness();
        var user = await Seed(h);

        var pair = h.TokenIssuer.Issue(user);
        await h.Db.SaveChangesAsync();

        // A copied access token is good for this long and no longer; nothing can revoke one sooner.
        Assert.Equal(15 * 60, pair.ExpiresIn);
        var token = new Microsoft.IdentityModel.JsonWebTokens.JsonWebToken(pair.AccessToken);
        Assert.Equal(TimeSpan.FromMinutes(15), token.ValidTo - token.ValidFrom);
        // The refresh token is what keeps a person signed in past it.
        Assert.Equal(h.Clock.UtcNow.AddDays(7), h.Db.RefreshTokens.Single(t => !t.IsRevoked).ExpiresAt);
    }

    [Fact]
    public async Task A_token_issued_before_a_password_reset_cannot_refresh_after_it()
    {
        using var h = new TestHarness();
        var user = await Seed(h);
        var before = await IssueAsync(h, user);

        user.SetPasswordResetToken(Sha256Hex("reset-me"), h.Clock.UtcNow);
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();

        var reset = await new ResetPasswordCommandHandler(h.Db, h.Hasher, h.Clock, h.Email)
            .Handle(new ResetPasswordCommand(user.Email, "reset-me", "brand-new-pw1"), default);
        Assert.True(reset.IsSuccess);
        h.Db.ChangeTracker.Clear();

        var refreshed = await Refresh(h).Handle(new RefreshTokenCommand(before), default);

        Assert.True(refreshed.IsFailure);
        Assert.Equal("AUTH_INVALID_REFRESH_TOKEN", refreshed.Error.Code);
    }

    [Fact]
    public async Task Changing_the_password_revokes_other_sessions_but_keeps_the_new_one()
    {
        using var h = new TestHarness();
        var user = await Seed(h);
        var otherDevice = await IssueAsync(h, user);
        h.Db.ChangeTracker.Clear();

        await new SendPasswordChangeCodeCommandHandler(h.Db, new StubCurrentUser(user.Id), h.Tokens, h.Email, h.Clock)
            .Handle(new SendPasswordChangeCodeCommand(), default);
        var changed = await new ChangePasswordCommandHandler(
                h.Db, h.Hasher, h.TokenIssuer, h.Clock, new StubCurrentUser(user.Id), h.Email, h.QuotaGate)
            .Handle(new ChangePasswordCommand("s3cretpw!", "brand-new-pw1", h.Email.PasswordChangeCodes.Single()), default);
        Assert.True(changed.IsSuccess);
        h.Db.ChangeTracker.Clear();

        var stale = await Refresh(h).Handle(new RefreshTokenCommand(otherDevice), default);
        h.Db.ChangeTracker.Clear();
        var fresh = await Refresh(h).Handle(new RefreshTokenCommand(changed.Value.RefreshToken), default);

        Assert.True(stale.IsFailure);
        Assert.True(fresh.IsSuccess);
    }

    [Fact]
    public async Task A_token_redeemed_twice_works_only_the_first_time()
    {
        using var h = new TestHarness();
        var user = await Seed(h);
        var token = await IssueAsync(h, user);
        h.Db.ChangeTracker.Clear();

        var first = await Refresh(h).Handle(new RefreshTokenCommand(token), default);
        h.Db.ChangeTracker.Clear();
        var second = await Refresh(h).Handle(new RefreshTokenCommand(token), default);

        Assert.True(first.IsSuccess);
        Assert.True(second.IsFailure);
        Assert.Equal("AUTH_INVALID_REFRESH_TOKEN", second.Error.Code);

        // Inside the grace window the repeat is taken for a second tab, not a thief: the session it lost the
        // race to keeps working.
        h.Db.ChangeTracker.Clear();
        var successor = await Refresh(h).Handle(new RefreshTokenCommand(first.Value.RefreshToken), default);
        Assert.True(successor.IsSuccess);
    }

    [Fact]
    public async Task A_rotated_token_coming_back_later_revokes_every_session_of_the_user()
    {
        using var h = new TestHarness();
        var user = await Seed(h);
        var stolen = await IssueAsync(h, user);
        var otherDevice = await IssueAsync(h, user);
        h.Db.ChangeTracker.Clear();

        var rotated = await Refresh(h).Handle(new RefreshTokenCommand(stolen), default);
        Assert.True(rotated.IsSuccess);
        h.Db.ChangeTracker.Clear();

        // The chain moves on: its owner spends the successor, so two parties now hold it.
        var moved = await Refresh(h).Handle(new RefreshTokenCommand(rotated.Value.RefreshToken), default);
        Assert.True(moved.IsSuccess);
        h.Db.ChangeTracker.Clear();

        h.Clock.UtcNow = h.Clock.UtcNow.AddSeconds(31);
        var replay = await Refresh(h).Handle(new RefreshTokenCommand(stolen), default);
        Assert.True(replay.IsFailure);
        h.Db.ChangeTracker.Clear();

        Assert.False(await h.Db.RefreshTokens.AnyAsync(t => t.UserId == user.Id && !t.IsRevoked));
        Assert.True((await Refresh(h).Handle(new RefreshTokenCommand(moved.Value.RefreshToken), default)).IsFailure);
        h.Db.ChangeTracker.Clear();
        Assert.True((await Refresh(h).Handle(new RefreshTokenCommand(otherDevice), default)).IsFailure);
    }

    [Fact]
    public async Task A_replay_after_a_lost_rotation_answer_is_refused_but_signs_nobody_out()
    {
        using var h = new TestHarness();
        var user = await Seed(h);
        var token = await IssueAsync(h, user);
        var otherDevice = await IssueAsync(h, user);
        h.Db.ChangeTracker.Clear();

        // The server rotates, but the answer never reaches the phone (a timeout on a weak connection).
        var lost = await Refresh(h).Handle(new RefreshTokenCommand(token), default);
        Assert.True(lost.IsSuccess);
        h.Db.ChangeTracker.Clear();

        h.Clock.UtcNow = h.Clock.UtcNow.AddMinutes(5);
        Assert.True((await Refresh(h).Handle(new RefreshTokenCommand(token), default)).IsFailure);
        h.Db.ChangeTracker.Clear();

        // Only that one phone has to sign in again; every other session is untouched.
        Assert.True((await Refresh(h).Handle(new RefreshTokenCommand(otherDevice), default)).IsSuccess);
    }

    [Fact]
    public async Task A_token_with_the_right_id_but_a_wrong_secret_neither_refreshes_nor_logs_out()
    {
        using var h = new TestHarness();
        var user = await Seed(h);
        var token = await IssueAsync(h, user);
        var forged = token[..(token.IndexOf('.') + 1)] + "not-the-secret";
        h.Db.ChangeTracker.Clear();

        var refreshed = await Refresh(h).Handle(new RefreshTokenCommand(forged), default);
        var loggedOut = await new LogoutCommandHandler(h.Db, h.Hasher, h.Clock)
            .Handle(new LogoutCommand(forged), default);
        h.Db.ChangeTracker.Clear();

        Assert.True(refreshed.IsFailure);
        Assert.True(loggedOut.IsSuccess); // says nothing either way
        Assert.True((await Refresh(h).Handle(new RefreshTokenCommand(token), default)).IsSuccess);
    }

    [Fact]
    public async Task Logout_with_the_real_token_revokes_it()
    {
        using var h = new TestHarness();
        var user = await Seed(h);
        var token = await IssueAsync(h, user);
        h.Db.ChangeTracker.Clear();

        await new LogoutCommandHandler(h.Db, h.Hasher, h.Clock).Handle(new LogoutCommand(token), default);
        h.Db.ChangeTracker.Clear();

        Assert.True((await Refresh(h).Handle(new RefreshTokenCommand(token), default)).IsFailure);
    }

    [Fact]
    public async Task A_new_token_keeps_a_sha256_of_its_secret_and_still_refreshes_once()
    {
        using var h = new TestHarness();
        var user = await Seed(h);
        var token = await IssueAsync(h, user);
        h.Db.ChangeTracker.Clear();

        // Not bcrypt: the secret is 256 random bits, and a slow hash only made every refresh cost ~250 ms of CPU.
        Assert.StartsWith("sha256:", (await h.Db.RefreshTokens.SingleAsync()).TokenHash);
        Assert.True((await Refresh(h).Handle(new RefreshTokenCommand(token), default)).IsSuccess);
        h.Db.ChangeTracker.Clear();
        Assert.True((await Refresh(h).Handle(new RefreshTokenCommand(token[..^1] + (token[^1] == 'A' ? 'B' : 'A')), default)).IsFailure);
    }

    [Fact]
    public async Task A_token_from_before_still_refreshes_until_it_expires_and_is_never_checked_after()
    {
        using var h = new TestHarness();
        var user = await Seed(h);
        const string secret = "an-old-bcrypt-era-secret-of-enough-length";
        var legacy = RefreshToken.Issue(user.Id, h.Hasher.Hash(secret), h.Clock.UtcNow, h.Clock.UtcNow.AddDays(7));
        var expired = RefreshToken.Issue(user.Id, h.Hasher.Hash(secret), h.Clock.UtcNow.AddDays(-8), h.Clock.UtcNow.AddDays(-1));
        h.Db.RefreshTokens.AddRange(legacy, expired);
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();

        // Signed-in phones keep their session across the change: rotation hands them a SHA-256 token.
        var refreshed = await Refresh(h).Handle(new RefreshTokenCommand(CompositeTokenCodec.Compose(legacy.Id, secret)), default);
        Assert.True(refreshed.IsSuccess);

        // An expired bcrypt row is refused without running bcrypt, so an old id cannot be replayed to burn CPU.
        var counting = new CountingHasher(h.Hasher);
        var replay = await new RefreshTokenCommandHandler(h.Db, counting, h.TokenIssuer, h.Clock, h.Country)
            .Handle(new RefreshTokenCommand(CompositeTokenCodec.Compose(expired.Id, secret)), default);
        Assert.True(replay.IsFailure);
        Assert.Equal(0, counting.Verifies);
    }

    private sealed class CountingHasher(NoteFusion.Application.Common.Interfaces.IPasswordHasher inner)
        : NoteFusion.Application.Common.Interfaces.IPasswordHasher
    {
        public int Verifies { get; private set; }
        public string Hash(string plainText) => inner.Hash(plainText);
        public bool Verify(string plainText, string hash) { Verifies++; return inner.Verify(plainText, hash); }
    }

    private static RefreshTokenCommandHandler Refresh(TestHarness h)
        => new(h.Db, h.Hasher, h.TokenIssuer, h.Clock, h.Country);

    [Fact]
    public async Task A_refresh_fills_in_a_missing_country_and_asks_no_more_once_it_is_known()
    {
        // A phone refreshes for months without signing in again, and an account with no country is offered the
        // dollar plans only: the sign-in's backfill alone left a Nigerian account there for good.
        using var h = new TestHarness();
        var user = await Seed(h);
        var token = await IssueAsync(h, user);
        h.Country.Country = "NG";

        var refreshed = await Refresh(h).Handle(new RefreshTokenCommand(token), default);
        var asked = h.Country.Calls;
        await Refresh(h).Handle(new RefreshTokenCommand(refreshed.Value.RefreshToken), default);

        Assert.Equal("NG", h.Db.Users.Single(u => u.Id == user.Id).Country);
        Assert.Equal(1, asked);
        Assert.Equal(asked, h.Country.Calls);
    }

    private static async Task<string> IssueAsync(TestHarness h, User user)
    {
        var pair = h.TokenIssuer.Issue(user);
        await h.Db.SaveChangesAsync();
        return pair.RefreshToken;
    }

    private static async Task<User> Seed(TestHarness h)
    {
        var user = User.Create("Test User", "grace@example.com", h.Hasher.Hash("s3cretpw!"), h.Clock.UtcNow);
        h.MarkEmailVerified(user);
        h.Db.Users.Add(user);
        await h.Db.SaveChangesAsync();
        return user;
    }

    private static string Sha256Hex(string value)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
}
