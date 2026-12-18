using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.JsonWebTokens;
using NoteFusion.Api.Auth;
using NoteFusion.Application.Admin.Security;
using NoteFusion.Application.Auth.Commands;
using NoteFusion.Application.Auth.Services;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Outreach;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Infrastructure.Geo;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Admin;

/// <summary>
/// The console's Security page: every admin sign-in is a session its tokens name, listed with where it came from, and
/// ending it (alone, everywhere, or with its address blocked) refuses its tokens at once.
/// </summary>
public class AdminSessionTests
{
    private const string Office = "102.89.34.17";
    private const string Intruder = "185.220.101.4";

    /// <summary>The access token's issue time is the real clock's, so the world runs on it.</summary>
    private sealed class World : IDisposable
    {
        public TestHarness H { get; } = new(DateTime.UtcNow);
        public User Admin { get; }
        public User Other { get; }
        public EndedAdminSessions Ended { get; }
        public BlockedAddresses Blocked { get; } = new();

        public World()
        {
            Ended = new EndedAdminSessions(H.Auth);
            Admin = User.CreateAdmin("Francis Gbohunmi", "francis@notefusion.studio", H.Hasher.Hash("pw"), H.Clock.UtcNow.AddDays(-90));
            Other = User.CreateAdmin("Rhoda Folarin", "rhoda@notefusion.studio", H.Hasher.Hash("pw"), H.Clock.UtcNow.AddDays(-90));
            H.Db.Users.AddRange(Admin, Other);
            H.Db.SaveChanges();
        }

        public TokenIssuer Issuer(string address, string device = "Web · Chrome on Windows", string? detail = null)
            => new(H.Jwt, H.Tokens, H.Db, H.Clock, H.Auth, new StubClientApp("web", device) { DeviceDetail = detail }, new StubClientIpAddress(address));

        /// <summary>A sign-in from <paramref name="address"/>: the tokens and the session they name.</summary>
        public (string Access, string Refresh, Guid? SessionId) SignIn(User who, string address = Office, string device = "Web · Chrome on Windows")
        {
            var tokens = Issuer(address, device).IssueForSignIn(who, "passkey");
            H.Db.SaveChanges();
            return (tokens.AccessToken, tokens.RefreshToken, SidOf(tokens.AccessToken));
        }

        public StubCurrentUser As(User who, Guid? sessionId = null)
            => new(who.Id, who.Role, who.Email, who.FullName, sessionId);

        public Task<NoteFusion.Shared.Results.Result<NoteFusion.Application.Auth.Dtos.TokenPairResponse>> Refresh(string refresh)
            => new RefreshTokenCommandHandler(H.Db, H.Hasher, H.TokenIssuer, H.Clock, H.Country)
                .Handle(new RefreshTokenCommand(refresh), default);

        /// <summary>The bearer check a request makes, against this world's memory of ended sessions (or another's).</summary>
        public async Task<bool> Accepted(string token, string address = Office, EndedAdminSessions? ended = null)
        {
            var services = new ServiceCollection()
                .AddSingleton(new UserAccessCache(new MemoryCache(new MemoryCacheOptions())))
                .AddSingleton<IApplicationDbContext>(H.Db)
                .AddSingleton(Blocked)
                .AddSingleton(ended ?? Ended)
                .AddSingleton<IClientIpAddress>(new StubClientIpAddress(address))
                .AddSingleton<IDateTimeProvider>(H.Clock)
                .BuildServiceProvider();
            var jwt = new JsonWebToken(token);
            var context = new TokenValidatedContext(
                new DefaultHttpContext { RequestServices = services },
                new AuthenticationScheme(JwtBearerDefaults.AuthenticationScheme, null, typeof(JwtBearerHandler)),
                new JwtBearerOptions())
            {
                Principal = new ClaimsPrincipal(new ClaimsIdentity(jwt.Claims, "Bearer")),
                SecurityToken = jwt,
            };
            await ActiveAccountChecks.RejectInactiveAccountAsync(context);
            return context.Result?.Failure is null;
        }

        public void Dispose() => H.Dispose();
    }

    private static Guid? SidOf(string token)
        => new JsonWebToken(token).TryGetClaim(AdminSession.Claim, out var c) ? Guid.Parse(c.Value) : null;

    [Fact]
    public async Task An_admin_sign_in_keeps_the_device_line()
    {
        using var w = new World();
        w.Issuer(Office, "Web · Chrome on Windows", "Chrome 131.0.6778.86 on Windows 11").IssueForSignIn(w.Admin, "password");
        w.H.Db.SaveChanges();

        var session = Assert.Single(await w.H.Db.AdminSessions.ToListAsync());
        Assert.Equal("Chrome 131.0.6778.86 on Windows 11", session.DeviceDetail);
        Assert.Equal("Web · Chrome on Windows", session.Device);
    }

    [Fact]
    public async Task An_admin_sign_in_starts_a_session_its_tokens_name_and_a_member_s_does_not()
    {
        using var w = new World();
        var member = User.Create("Ada Obi", "ada@example.com", "hash", w.H.Clock.UtcNow);
        w.H.Db.Users.Add(member);
        w.H.Db.SaveChanges();

        var admin = w.SignIn(w.Admin, Office, "Web · Safari on iPhone");
        var mine = w.SignIn(member);

        var session = Assert.Single(await w.H.Db.AdminSessions.ToListAsync());
        Assert.Equal(w.Admin.Id, session.UserId);
        Assert.Equal(admin.SessionId, session.Id);
        Assert.Equal(Office, session.IpAddress);
        Assert.Equal("Web · Safari on iPhone", session.Device);
        Assert.Equal("passkey", session.Method);
        Assert.NotNull(session.SignInId);
        Assert.Null(session.PlaceLookedUpAtUtc);   // looked up after the sign-in, never during it
        Assert.Equal(session.Id, (await w.H.Db.RefreshTokens.SingleAsync(t => t.UserId == w.Admin.Id)).SessionId);

        Assert.Null(mine.SessionId);
        Assert.Null((await w.H.Db.RefreshTokens.SingleAsync(t => t.UserId == member.Id)).SessionId);
    }

    [Fact]
    public async Task A_refresh_keeps_the_session_on_the_new_pair()
    {
        using var w = new World();
        var first = w.SignIn(w.Admin);

        var refreshed = await w.Refresh(first.Refresh);

        Assert.True(refreshed.IsSuccess);
        Assert.Equal(first.SessionId, SidOf(refreshed.Value.AccessToken));
        Assert.Equal(2, await w.H.Db.RefreshTokens.CountAsync(t => t.SessionId == first.SessionId));
        Assert.Single(await w.H.Db.AdminSessions.ToListAsync());   // a refresh is no new session
    }

    [Fact]
    public async Task Ending_a_session_refuses_its_access_token_at_once_and_its_refresh_token_and_leaves_the_others()
    {
        using var w = new World();
        var intruder = w.SignIn(w.Admin, Intruder);
        var mine = w.SignIn(w.Admin, Office);
        Assert.True(await w.Accepted(intruder.Access, Intruder));

        var ended = await new EndAdminSessionCommandHandler(w.H.Db, w.H.Clock, w.As(w.Admin, mine.SessionId), w.H.AuditAs(w.Admin), w.Ended)
            .Handle(new EndAdminSessionCommand(intruder.SessionId!.Value, "Not me"), default);

        Assert.True(ended.IsSuccess);
        Assert.False(await w.Accepted(intruder.Access, Intruder));                                   // within its 15 minutes
        Assert.Equal(AuthErrors.InvalidRefreshToken, (await w.Refresh(intruder.Refresh)).Error);
        Assert.True(await w.Accepted(mine.Access));
        Assert.True((await w.Refresh(mine.Refresh)).IsSuccess);

        // After a restart the memory is read back from the database.
        Assert.False(await w.Accepted(intruder.Access, Intruder, new EndedAdminSessions(w.H.Auth)));

        var row = await w.H.Db.AdminSessions.SingleAsync(s => s.Id == intruder.SessionId);
        Assert.Equal("Not me", row.EndReason);
        Assert.Equal(w.Admin.Id, row.EndedByUserId);
        Assert.Single(await w.H.Db.AdminAuditLogs.Where(a => a.Action == AdminAuditAction.EndAdminSession).ToListAsync());
    }

    [Fact]
    public async Task Signing_out_everywhere_ends_every_session_and_token_a_session_less_one_included()
    {
        using var w = new World();
        var phone = w.SignIn(w.Admin, Office, "Android app");
        var laptop = w.SignIn(w.Admin, Intruder);
        var older = w.H.Jwt.GenerateAccessToken(w.Admin).Value;   // from before sessions were kept: no sid
        var other = w.SignIn(w.Other);
        w.H.Clock.UtcNow = DateTime.UtcNow.AddSeconds(1);

        var result = await new SignOutAdminEverywhereCommandHandler(w.H.Db, w.H.Clock, w.As(w.Other, other.SessionId), w.H.AuditAs(w.Other), w.Ended)
            .Handle(new SignOutAdminEverywhereCommand(w.Admin.Id), default);

        Assert.True(result.IsSuccess);
        Assert.False(await w.Accepted(phone.Access));
        Assert.False(await w.Accepted(laptop.Access, Intruder));
        Assert.False(await w.Accepted(older));
        Assert.False((await w.Refresh(phone.Refresh)).IsSuccess);
        Assert.False(await w.H.Db.RefreshTokens.AnyAsync(t => t.UserId == w.Admin.Id && !t.IsRevoked));
        Assert.All(await w.H.Db.AdminSessions.Where(s => s.UserId == w.Admin.Id).ToListAsync(), s => Assert.True(s.IsEnded));
        Assert.True(await w.Accepted(other.Access));   // another admin's own session stands
        Assert.Single(await w.H.Db.AdminAuditLogs.Where(a => a.Action == AdminAuditAction.SignOutAdminEverywhere).ToListAsync());
    }

    [Fact]
    public async Task Blocking_ends_the_session_and_keeps_its_address_away_but_never_the_caller_s_own()
    {
        using var w = new World();
        var intruder = w.SignIn(w.Admin, Intruder);
        var mine = w.SignIn(w.Admin, Office);
        BlockAdminSessionAddressCommandHandler Handler(string from)
            => new(w.H.Db, w.H.Clock, w.As(w.Admin, mine.SessionId), w.H.AuditAs(w.Admin), w.Ended, w.Blocked, new StubClientIpAddress(from));

        Assert.Equal(AdminSessionErrors.OwnAddress,
            (await Handler(Office).Handle(new BlockAdminSessionAddressCommand(mine.SessionId!.Value), default)).Error);

        var result = await Handler(Office).Handle(new BlockAdminSessionAddressCommand(intruder.SessionId!.Value), default);

        Assert.True(result.IsSuccess);
        var block = Assert.Single(await w.H.Db.BlockedAddresses.ToListAsync());
        Assert.Equal(AdminNetworkKeys.AddressKey(Intruder), block.AddressKey);
        Assert.True(block.IsActive(w.H.Clock.UtcNow));
        Assert.Equal(w.Admin.Id, block.BlockedByUserId);
        Assert.False(await w.Accepted(intruder.Access, Intruder));
        Assert.False(await w.Accepted(mine.Access, Intruder));   // any admin token from that address
        Assert.True(await w.Accepted(mine.Access, Office));
        Assert.True((await w.H.Db.AdminSessions.SingleAsync(s => s.Id == intruder.SessionId)).IsEnded);
        Assert.Single(await w.H.Db.AdminAuditLogs.Where(a => a.Action == AdminAuditAction.BlockAddress).ToListAsync());
    }

    [Fact]
    public async Task The_list_holds_every_admin_their_open_sessions_with_the_caller_s_marked_and_what_ended()
    {
        using var w = new World();
        var start = w.H.Clock.UtcNow;
        var gone = w.SignIn(w.Other, Intruder);                 // signed out a minute later
        w.H.Clock.UtcNow = start.AddMinutes(1);
        await RefreshTokenRevocation.RevokeAllAsync(w.H.Db, w.Other.Id, w.H.Clock.UtcNow, default);
        w.H.Clock.UtcNow = start.AddMinutes(40);
        var mine = w.SignIn(w.Admin, Office);
        var phone = w.SignIn(w.Admin, Office, "Android app");
        var ended = w.SignIn(w.Admin, Intruder);
        await new EndAdminSessionCommandHandler(w.H.Db, w.H.Clock, w.As(w.Admin, mine.SessionId), w.H.AuditAs(w.Admin), w.Ended)
            .Handle(new EndAdminSessionCommand(ended.SessionId!.Value), default);
        var member = User.Create("Ada Obi", "ada@example.com", "hash", start);
        w.H.Db.Users.Add(member);
        w.H.Db.SaveChanges();
        w.SignIn(member);

        var list = (await new GetAdminSessionsQueryHandler(w.H.Db, w.H.Clock, w.As(w.Admin, mine.SessionId), w.H.Auth)
            .Handle(new GetAdminSessionsQuery(), default)).Value;

        Assert.Equal([w.Admin.Id, w.Other.Id], list.Admins.Select(a => a.Id));   // the caller first; no member
        var me = list.Admins[0];
        Assert.True(me.IsYou);
        Assert.Equal([mine.SessionId!.Value, phone.SessionId!.Value], me.Open.Select(s => s.Id));
        Assert.True(me.Open[0].Current);
        Assert.False(me.Open[1].Current);
        Assert.Equal(Office, me.Open[0].IpAddress);
        Assert.Equal(ended.SessionId, Assert.Single(me.Ended).Id);
        Assert.Equal("Francis Gbohunmi", me.Ended[0].EndedBy);

        var them = list.Admins[1];
        Assert.Empty(them.Open);
        var signedOut = Assert.Single(them.Ended);
        Assert.Equal(gone.SessionId, signedOut.Id);
        Assert.Equal("Signed out", signedOut.EndReason);
        Assert.Equal(start.AddMinutes(1), signedOut.EndedAtUtc);
    }

    [Fact]
    public async Task Locking_down_from_the_page_ends_every_session_at_once_and_blocks_the_named_one_s_address()
    {
        using var w = new World();
        var intruder = w.SignIn(w.Admin, Intruder);
        var other = w.SignIn(w.Other);
        var notices = new AdminSecurityNotices(w.H.Db, w.H.Email, w.H.WebPush, w.H.Push, new OutreachSettings());
        var lockdown = new AdminLockdown(w.H.Db, w.H.Clock, w.H.Hasher, w.H.Tokens, w.H.Email, w.H.Auth, w.Blocked, notices);

        var result = await new LockDownAdminCommandHandler(w.H.Db, w.H.Clock, w.As(w.Other, other.SessionId), lockdown, w.Ended)
            .Handle(new LockDownAdminCommand(w.Admin.Id, intruder.SessionId), default);

        Assert.True(result.IsSuccess);
        Assert.False(await w.Accepted(intruder.Access, Office));
        Assert.Equal(AdminNetworkKeys.AddressKey(Intruder), Assert.Single(await w.H.Db.BlockedAddresses.ToListAsync()).AddressKey);
        Assert.True((await w.H.Db.AdminSessions.SingleAsync(s => s.Id == intruder.SessionId)).IsEnded);
        var audit = Assert.Single(await w.H.Db.AdminAuditLogs.Where(a => a.Action == AdminAuditAction.SecureAdminAccount).ToListAsync());
        Assert.Equal(w.Other.Id, audit.ActorUserId);
    }

    [Fact]
    public async Task A_place_lookup_that_fails_never_touches_the_sign_in_and_is_tried_again_then_given_up()
    {
        using var w = new World();
        var signIn = w.SignIn(w.Admin, Office);
        Assert.True(await w.Accepted(signIn.Access));

        var failing = new HttpGeoPlaceLookup(
            new HttpClient(StubHttpMessageHandler.Returning(HttpStatusCode.ServiceUnavailable, "down")),
            new GeoSettings(), NullLogger<HttpGeoPlaceLookup>.Instance);
        var fill = new FillAdminSessionPlacesCommandHandler(w.H.Db, w.H.Clock, failing);

        Assert.Equal(0, (await fill.Handle(new FillAdminSessionPlacesCommand(), default)).Value);
        Assert.Null((await w.H.Db.AdminSessions.SingleAsync()).PlaceLookedUpAtUtc);   // asked again next run
        Assert.True(await w.Accepted(signIn.Access));

        w.H.Clock.UtcNow = w.H.Clock.UtcNow.AddHours(2);
        await fill.Handle(new FillAdminSessionPlacesCommand(), default);
        var session = await w.H.Db.AdminSessions.SingleAsync();
        Assert.NotNull(session.PlaceLookedUpAtUtc);
        Assert.Null(session.City);
        Assert.Equal(Office, session.IpAddress);   // the address is shown whatever the lookup did
    }

    [Fact]
    public async Task A_place_is_read_from_geojs_s_answer_and_an_unknown_network_is_left_out()
    {
        using var w = new World();
        w.SignIn(w.Admin, Office);
        var handler = StubHttpMessageHandler.Returning(HttpStatusCode.OK,
            """{"city":"Lagos","region":"Lagos","country":"Nigeria","country_code":"NG","organization_name":"MTN NIGERIA Communication limited","ip":"102.89.34.17"}""");
        var lookup = new HttpGeoPlaceLookup(new HttpClient(handler), new GeoSettings(), NullLogger<HttpGeoPlaceLookup>.Instance);

        Assert.Equal(1, (await new FillAdminSessionPlacesCommandHandler(w.H.Db, w.H.Clock, lookup)
            .Handle(new FillAdminSessionPlacesCommand(), default)).Value);

        var s = await w.H.Db.AdminSessions.SingleAsync();
        Assert.Equal(("Lagos", "Lagos", "Nigeria", "MTN NIGERIA Communication limited"), (s.City, s.Region, s.Country, s.Network));
        Assert.Equal("https://get.geojs.io/v1/ip/geo/102.89.34.17.json", handler.Requests.Single().Uri!.ToString());

        var unknown = HttpGeoPlaceLookup.Read(System.Text.Json.JsonDocument.Parse(
            """{"country":"Nigeria","organization_name":"Unknown"}""").RootElement);
        Assert.Equal(new GeoPlace(null, null, "Nigeria", null), unknown);
    }

    [Fact]
    public async Task An_address_and_its_place_are_forgotten_after_ninety_days_and_its_hash_stays()
    {
        using var w = new World();
        w.SignIn(w.Admin, Office);
        w.H.Clock.UtcNow = w.H.Clock.UtcNow + AdminSession.KeepPlaceFor + TimeSpan.FromMinutes(1);
        w.SignIn(w.Admin, Intruder);

        Assert.Equal(1, (await new ForgetOldAdminSessionPlacesCommandHandler(w.H.Db, w.H.Clock)
            .Handle(new ForgetOldAdminSessionPlacesCommand(), default)).Value);

        var rows = await w.H.Db.AdminSessions.AsNoTracking().OrderBy(s => s.StartedAtUtc).ToListAsync();
        Assert.Null(rows[0].IpAddress);
        Assert.NotNull(rows[0].AddressKey);
        Assert.Equal(Intruder, rows[1].IpAddress);
    }
}
