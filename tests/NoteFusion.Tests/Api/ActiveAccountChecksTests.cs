using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using NoteFusion.Api.Auth;
using NoteFusion.Application.Admin.Security;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Api;

/// <summary>
/// An access token outlives a suspension or a demotion by up to an hour. These checks read the account row
/// (through a short cache) on each request, so the token in hand stops working too.
/// </summary>
public class ActiveAccountChecksTests
{
    [Fact]
    public async Task A_token_for_an_active_account_is_accepted()
    {
        using var h = new TestHarness();
        var user = Seed(h, admin: false);

        var context = await Validate(h, user.Id);

        Assert.Null(context.Result?.Failure);
    }

    [Fact]
    public async Task A_token_for_a_suspended_account_is_refused()
    {
        using var h = new TestHarness();
        var user = Seed(h, admin: false);
        user.Suspend();
        h.Db.SaveChanges();

        var context = await Validate(h, user.Id);

        Assert.NotNull(context.Result?.Failure);
    }

    [Fact]
    public async Task A_token_for_a_deleted_account_or_without_a_subject_is_refused()
    {
        using var h = new TestHarness();

        Assert.NotNull((await Validate(h, Guid.NewGuid())).Result?.Failure);
        Assert.NotNull((await Validate(h, null)).Result?.Failure);
    }

    [Fact]
    public async Task The_admin_check_reads_the_role_from_the_account_not_the_token()
    {
        using var h = new TestHarness();
        var admin = Seed(h, admin: true);
        var other = Seed(h, admin: true, email: "other@notefusion.studio");

        Assert.True(await IsAdmin(h, admin.Id));

        // Demoted after the token was issued: the token still says Admin, the database does not.
        other.DemoteFromAdmin();
        h.Db.SaveChanges();
        Assert.False(await IsAdmin(h, other.Id));
    }

    [Fact]
    public async Task A_suspended_admin_is_not_an_admin()
    {
        using var h = new TestHarness();
        var admin = Seed(h, admin: true);
        admin.Suspend();
        h.Db.SaveChanges();

        Assert.False(await IsAdmin(h, admin.Id));
    }

    [Fact]
    public async Task The_answer_is_cached_so_a_burst_of_requests_reads_the_account_once()
    {
        using var h = new TestHarness();
        var user = Seed(h, admin: false);
        var cache = new UserAccessCache(new MemoryCache(new MemoryCacheOptions()));

        Assert.True((await cache.GetAsync(user.Id, h.Db, default)).CanSignIn);
        user.Suspend();
        h.Db.SaveChanges();

        // Within UserAccessCache.Lifetime the earlier answer stands; that window is the documented cost.
        Assert.True((await cache.GetAsync(user.Id, h.Db, default)).CanSignIn);
        Assert.True(UserAccessCache.Lifetime <= TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task A_token_issued_before_an_admin_said_not_me_is_refused_and_a_newer_one_is_not()
    {
        // Access tokens carry the real time they were issued, so the sessions' end is set around it.
        using var h = new TestHarness(DateTime.UtcNow);
        var admin = Seed(h, admin: true);
        var token = h.Jwt.GenerateAccessToken(admin).Value;

        admin.EndSessions(DateTime.UtcNow.AddSeconds(1));
        h.Db.SaveChanges();
        Assert.NotNull((await ValidateToken(h, admin.Id, token)).Result?.Failure);

        admin.EndSessions(DateTime.UtcNow.AddMinutes(-1));   // ended before this token was issued
        h.Db.SaveChanges();
        Assert.Null((await ValidateToken(h, admin.Id, token)).Result?.Failure);
    }

    [Fact]
    public async Task An_admin_token_from_a_blocked_address_is_refused_and_a_member_s_is_not()
    {
        using var h = new TestHarness();
        var admin = Seed(h, admin: true);
        var member = Seed(h, admin: false, email: "member@example.com");
        h.Db.BlockedAddresses.Add(BlockedAddress.Block(AdminNetworkKeys.AddressKey("185.220.101.4")!, "test", null, h.Clock.UtcNow));
        h.Db.SaveChanges();

        Assert.NotNull((await ValidateToken(h, admin.Id, h.Jwt.GenerateAccessToken(admin).Value, "185.220.101.4")).Result?.Failure);
        Assert.Null((await ValidateToken(h, admin.Id, h.Jwt.GenerateAccessToken(admin).Value, "102.89.34.17")).Result?.Failure);
        Assert.Null((await ValidateToken(h, member.Id, h.Jwt.GenerateAccessToken(member).Value, "185.220.101.4")).Result?.Failure);
    }

    private static async Task<TokenValidatedContext> ValidateToken(TestHarness h, Guid userId, string token, string address = "102.89.34.17")
    {
        var services = new ServiceCollection()
            .AddSingleton(new UserAccessCache(new MemoryCache(new MemoryCacheOptions())))
            .AddSingleton<IApplicationDbContext>(h.Db)
            .AddSingleton(new BlockedAddresses())
            .AddSingleton<IClientIpAddress>(new StubClientIpAddress(address))
            .AddSingleton<IDateTimeProvider>(h.Clock)
            .BuildServiceProvider();
        var context = new TokenValidatedContext(
            new DefaultHttpContext { RequestServices = services },
            new AuthenticationScheme(JwtBearerDefaults.AuthenticationScheme, null, typeof(JwtBearerHandler)),
            new JwtBearerOptions())
        {
            Principal = Principal(userId),
            SecurityToken = new JsonWebToken(token),
        };
        await ActiveAccountChecks.RejectInactiveAccountAsync(context);
        return context;
    }

    private static User Seed(TestHarness h, bool admin, string email = "pat@notefusion.studio")
    {
        var user = admin
            ? User.CreateAdmin("Pat", email, "hash", h.Clock.UtcNow)
            : User.Create("Pat", email, "hash", h.Clock.UtcNow);
        h.Db.Users.Add(user);
        h.Db.SaveChanges();
        return user;
    }

    private static ClaimsPrincipal Principal(Guid? userId, string role = "Admin")
    {
        var claims = new List<Claim> { new(ClaimTypes.Role, role) };
        if (userId is { } id)
            claims.Add(new Claim("sub", id.ToString()));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, "Bearer"));
    }

    private static async Task<TokenValidatedContext> Validate(TestHarness h, Guid? userId)
    {
        var services = new ServiceCollection()
            .AddSingleton(new UserAccessCache(new MemoryCache(new MemoryCacheOptions())))
            .AddSingleton<IApplicationDbContext>(h.Db)
            .BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = services };
        var context = new TokenValidatedContext(
            http, new AuthenticationScheme(JwtBearerDefaults.AuthenticationScheme, null, typeof(JwtBearerHandler)),
            new JwtBearerOptions())
        {
            Principal = Principal(userId)
        };

        await ActiveAccountChecks.RejectInactiveAccountAsync(context);
        return context;
    }

    private static async Task<bool> IsAdmin(TestHarness h, Guid userId)
    {
        var requirement = new CurrentAdminRequirement();
        var handler = new CurrentAdminHandler(
            new UserAccessCache(new MemoryCache(new MemoryCacheOptions())), h.Db, new HttpContextAccessor());
        var context = new AuthorizationHandlerContext([requirement], Principal(userId), null);

        await handler.HandleAsync(context);
        return context.HasSucceeded;
    }
}
