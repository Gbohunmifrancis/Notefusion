using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using NoteFusion.Api.Auth;
using NoteFusion.Application.Admin.PhoneLock;
using NoteFusion.Application.Admin.Security;
using NoteFusion.Application.Auth.Dtos;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Infrastructure.Security;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Admin;

/// <summary>"Only my account can open the console": once an owner is set, every other admin gets the bare 404.</summary>
public class ConsoleOwnerTests
{
    private static readonly DateTime Now = new(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc);

    private sealed class World : IDisposable
    {
        public TestHarness H = new(Now);
        public User Francis = User.CreateAdmin("Francis", "francis@example.com", "hash", Now.AddDays(-30));
        public User Rhoda = User.CreateAdmin("Rhoda", "rhoda@example.com", "hash", Now.AddDays(-20));
        public UserAccessCache Cache;
        public ConsoleOwnerSettings Settings = new();

        public World(bool ownerOnly = true)
        {
            Settings.OwnerOnly = ownerOnly;
            Cache = new UserAccessCache(new MemoryCache(new MemoryCacheOptions()), Settings);
            H.Db.Users.AddRange(Francis, Rhoda);
            H.Db.SaveChanges();
        }

        public async Task<NoteFusion.Shared.Results.Result> SetOwner(User caller, bool on)
            => await new SetConsoleOwnerCommandHandler(H.Db, H.Clock, new StubCurrentUser(caller.Id, caller.Role, caller.Email, caller.FullName),
                H.AuditAs(caller), Cache).Handle(new SetConsoleOwnerCommand(on), default);

        public async Task<ConsoleOwnerDto> Get(User caller)
            => (await new GetConsoleOwnerQueryHandler(H.Db, new StubCurrentUser(caller.Id, caller.Role), Settings)
                .Handle(new GetConsoleOwnerQuery(), default)).Value;

        public Task<UserAccess> Access(User u) => Cache.GetAsync(u.Id, H.Db, default);

        public void Dispose() => H.Dispose();
    }

    [Fact]
    public async Task Once_the_owner_is_set_another_admin_gets_a_bare_404()
    {
        using var w = new World();
        Assert.True((await w.SetOwner(w.Francis, true)).IsSuccess);

        Assert.True((await w.Access(w.Francis)).IsAdmin);
        Assert.False((await w.Access(w.Rhoda)).IsAdmin);
        Assert.Equal(404, await Answer(w, w.Rhoda));
        Assert.NotEqual(404, await Answer(w, w.Francis));
        Assert.Equal("", await BodyOf(w, w.Rhoda));
    }

    [Fact]
    public async Task With_no_owner_row_every_admin_is_an_admin()
    {
        using var w = new World();
        Assert.True((await w.Access(w.Francis)).IsAdmin);
        Assert.True((await w.Access(w.Rhoda)).IsAdmin);
        Assert.False((await w.Get(w.Rhoda)).On);
    }

    [Fact]
    public async Task An_owner_who_is_no_longer_an_active_admin_is_ignored()
    {
        using var w = new World();
        await w.SetOwner(w.Francis, true);
        Assert.False((await w.Access(w.Rhoda)).IsAdmin);

        w.Francis.Suspend();
        await w.H.Db.SaveChangesAsync();
        w.Cache.Forget(w.Francis.Id);
        w.Cache.Forget(w.Rhoda.Id);
        Assert.True((await w.Access(w.Rhoda)).IsAdmin);

        w.Francis.Reactivate();
        await w.H.Db.SaveChangesAsync();
        w.Cache.ForgetConsoleOwner();
        Assert.False((await w.Access(w.Rhoda)).IsAdmin);

        w.Francis.DemoteFromAdmin();
        await w.H.Db.SaveChangesAsync();
        w.Cache.ForgetConsoleOwner();
        Assert.True((await w.Access(w.Rhoda)).IsAdmin);
    }

    [Fact]
    public async Task Turning_owner_only_off_in_the_environment_ignores_the_row()
    {
        using var w = new World(ownerOnly: false);
        await w.SetOwner(w.Francis, true);

        Assert.True((await w.Access(w.Rhoda)).IsAdmin);
        var dto = await w.Get(w.Rhoda);
        Assert.True(dto.On);
        Assert.True(dto.Overridden);
        Assert.False(dto.IsYou);
        Assert.Equal(w.Francis.Id, dto.OwnerId);
    }

    [Fact]
    public async Task Setting_the_owner_is_audited_and_takes_effect_at_once()
    {
        using var w = new World();
        Assert.True((await w.Access(w.Rhoda)).IsAdmin); // cached as an admin; the clock does not move below

        await w.SetOwner(w.Francis, true);
        Assert.Contains(w.H.Db.AdminAuditLogs, l => l.Action == AdminAuditAction.SetConsoleOwner);
        Assert.False((await w.Access(w.Rhoda)).IsAdmin);
        Assert.True((await w.Get(w.Francis)).IsYou);

        await w.SetOwner(w.Francis, false);
        Assert.True((await w.Access(w.Rhoda)).IsAdmin);
        Assert.Empty(await w.H.Db.AdminConsoleOwners.ToListAsync());
        Assert.Equal(2, await w.H.Db.AdminAuditLogs.CountAsync(l => l.Action == AdminAuditAction.SetConsoleOwner));
    }

    [Fact]
    public async Task A_barred_admin_s_sign_in_gets_no_console_pass()
    {
        using var w = new World();
        await w.SetOwner(w.Francis, true);

        Assert.True(await HasPass(w, w.Francis));
        Assert.False(await HasPass(w, w.Rhoda));
    }

    private static async Task<bool> HasPass(World w, User u)
    {
        var http = new DefaultHttpContext();
        var login = new LoginResponse("a", "r", 900, new AuthUserDto(u.Id, u.FullName, u.Email, nameof(UserRole.Admin)));
        await AdminConsolePass.AttachAsync(http, login, new InMemoryAdminPhoneLock(), new StubClientApp("web"), w.H.Clock, w.Cache, w.H.Db, default);
        return http.Response.Headers.ContainsKey(AdminPhoneLockRules.Header);
    }

    private static async Task<int> Answer(World w, User caller) => (await Run(w, caller)).Response.StatusCode;

    private static async Task<string> BodyOf(World w, User caller)
    {
        var http = await Run(w, caller);
        http.Response.Body.Position = 0;
        return await new StreamReader(http.Response.Body).ReadToEndAsync();
    }

    /// <summary>An admin route's refusal as the pipeline answers it: the caller's token says Admin, the database decides.</summary>
    private static async Task<DefaultHttpContext> Run(World w, User caller)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(w.Cache);
        services.AddSingleton<IApplicationDbContext>(w.H.Db);
        services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, NoopScheme>("test", null);
        var http = new DefaultHttpContext { RequestServices = services.BuildServiceProvider() };
        http.Response.Body = new MemoryStream();
        http.Response.StatusCode = 200;
        http.User = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, caller.Id.ToString()), new Claim(ClaimTypes.Role, "Admin")], "test"));
        var policy = new AuthorizationPolicyBuilder("test")
            .RequireAuthenticatedUser().AddRequirements(new CurrentAdminRequirement(), new UnlockedPhoneRequirement()).Build();
        var locked = AuthorizationFailure.Failed([new AuthorizationFailureReason(
            new UnlockedPhoneHandler(new InMemoryAdminPhoneLock(), new HttpContextAccessor(), w.H.Clock), AdminPhoneLockErrors.Locked.Code)]);
        // A barred admin fails CurrentAdmin (no reason given); the owner is only locked.
        var result = (await w.Cache.GetAsync(caller.Id, w.H.Db, default)).IsAdmin
            ? PolicyAuthorizationResult.Forbid(locked)
            : PolicyAuthorizationResult.Forbid();
        await new UnlockedPhoneResultHandler().HandleAsync(_ => Task.CompletedTask, http, policy, result);
        return http;
    }

    private sealed class NoopScheme(
        Microsoft.Extensions.Options.IOptionsMonitor<AuthenticationSchemeOptions> options,
        Microsoft.Extensions.Logging.ILoggerFactory logger, System.Text.Encodings.Web.UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() => Task.FromResult(AuthenticateResult.NoResult());
    }
}
