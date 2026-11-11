using Microsoft.Extensions.Configuration;
using NoteFusion.Application.Assistant;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Infrastructure.Assistant;
using NoteFusion.Shared.Results;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Assistant;

/// <summary>Who may use Notes in phase 1 (admins, once switched on), what its settings default to, and its errors.</summary>
public class AssistantAccessTests
{
    private static readonly DateTime Now = new(2026, 11, 11, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Notes_is_off_unless_enabled_and_for_admins_only_in_phase_1()
    {
        using var h = new TestHarness(Now);
        var admin = User.CreateAdmin("Femi", "femi@example.com", "hash", Now);
        var member = User.Create("Ada", "ada@example.com", "hash", Now);
        var suspended = User.CreateAdmin("Tolu", "tolu@example.com", "hash", Now);
        suspended.Suspend();
        h.Db.Users.AddRange(admin, member, suspended);
        h.Db.SaveChanges();
        var on = new AssistantSettings { Enabled = true };

        AssertOff(await Check(h, new AssistantSettings(), new StubCurrentUser(admin.Id, UserRole.Admin)));
        AssertOff(await Check(h, on, new StubCurrentUser()));
        AssertOff(await Check(h, on, new StubCurrentUser(member.Id)));
        // The token's word is not enough: the database says who is an admin.
        AssertOff(await Check(h, on, new StubCurrentUser(member.Id, UserRole.Admin)));
        AssertOff(await Check(h, on, new StubCurrentUser(suspended.Id, UserRole.Admin)));

        Assert.True((await Check(h, on, new StubCurrentUser(admin.Id, UserRole.Admin))).IsSuccess);
        Assert.True((await Check(h, new AssistantSettings { Enabled = true, AdminsOnly = false }, new StubCurrentUser(member.Id))).IsSuccess);
        AssertOff(await Check(h, new AssistantSettings { Enabled = true, AdminsOnly = false }, new StubCurrentUser()));
    }

    [Fact]
    public void The_settings_default_to_phase_1_and_read_the_Assistant_section()
    {
        var defaults = new AssistantSettings();
        Assert.False(defaults.Enabled);
        Assert.True(defaults.AdminsOnly);
        Assert.Equal(100, defaults.ProMonthly);
        Assert.Equal(10, defaults.FreeOnce);
        Assert.Equal(100, defaults.PackCredits);
        Assert.Equal(40, defaults.DailyCeiling);
        Assert.Equal(1, defaults.MessageCredits);
        Assert.Equal(3, defaults.PageCredits);
        Assert.Equal(1, defaults.LookupCredits);
        Assert.Equal(6, defaults.MaxToolRounds);
        Assert.Equal(240, defaults.PageWaitSeconds);
        Assert.Equal(7, defaults.UploadDays);
        Assert.Equal(3, defaults.DeclinedPausesAt);
        Assert.Equal(60, defaults.MessagesPerDay);
        Assert.False(defaults.HandwrittenSolfa);
        Assert.Equal(4m, defaults.InputUsdPerMTok);
        Assert.Equal(20m, defaults.OutputUsdPerMTok);
        Assert.Equal(0.2m, defaults.CacheReadUsdPerMTok);
        Assert.Equal(5m, defaults.CacheWriteUsdPerMTok);

        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Assistant:Enabled"] = "true",
            ["Assistant:AdminsOnly"] = "",       // an unset variable arrives as "": the default holds
            ["Assistant:ProMonthly"] = "120",
            ["Assistant:DailyCeiling"] = "lots", // unreadable: the default holds
            ["Assistant:PageCredits"] = "-2",    // negative: the default holds
            ["Assistant:HandwrittenSolfa"] = "true",
            ["Assistant:InputUsdPerMTok"] = "4.5",
            ["Assistant:CacheReadUsdPerMTok"] = "",
            ["Assistant:DeclinedPausesAt"] = "5",
            ["Assistant:MessagesPerDay"] = "0",  // 0 turns the cap off
        }).Build();
        var read = AssistantSettingsResolver.Resolve(config);
        Assert.True(read.Enabled);
        Assert.True(read.AdminsOnly);
        Assert.Equal(120, read.ProMonthly);
        Assert.Equal(40, read.DailyCeiling);
        Assert.Equal(3, read.PageCredits);
        Assert.True(read.HandwrittenSolfa);
        Assert.Equal(4.5m, read.InputUsdPerMTok);
        Assert.Equal(0.2m, read.CacheReadUsdPerMTok);
        Assert.Equal(7, read.UploadDays);
        Assert.Equal((5, 0), (read.DeclinedPausesAt, read.MessagesPerDay));

        var blank = AssistantSettingsResolver.Resolve(new ConfigurationBuilder().Build());
        Assert.False(blank.Enabled);
        Assert.True(blank.AdminsOnly);
        Assert.Equal(10, blank.FreeOnce);
        Assert.Equal((3, 60), (blank.DeclinedPausesAt, blank.MessagesPerDay));
    }

    [Fact]
    public void The_errors_carry_their_codes()
    {
        Assert.Equal(("ASSISTANT_OFF", ErrorType.NotFound), (AssistantErrors.Off.Code, AssistantErrors.Off.Type));
        Assert.Equal(("ASSISTANT_DAILY_LIMIT", ErrorType.Forbidden), (AssistantErrors.DailyLimit.Code, AssistantErrors.DailyLimit.Type));
        Assert.Equal(("ASSISTANT_NOT_FOUND", ErrorType.NotFound), (AssistantErrors.NotFound.Code, AssistantErrors.NotFound.Type));
        Assert.Equal(("ASSISTANT_PAGE_TYPE", ErrorType.Validation), (AssistantErrors.PageType.Code, AssistantErrors.PageType.Type));
        Assert.Equal(("ASSISTANT_TOO_LONG", ErrorType.Failure), (AssistantErrors.TooLong.Code, AssistantErrors.TooLong.Type));
        Assert.Equal("That needed more steps than Notes takes for one answer. Try asking in smaller parts.", AssistantErrors.TooLong.Message);
        Assert.Equal(("ASSISTANT_STALLED", ErrorType.Failure), (AssistantErrors.Stalled.Code, AssistantErrors.Stalled.Type));
        Assert.Equal("That answer didn't finish. Nothing was charged; please ask again.", AssistantErrors.Stalled.Message);

        var free = AssistantErrors.NoCredits(null);
        Assert.Equal(("ASSISTANT_NO_CREDITS", ErrorType.Forbidden), (free.Code, free.Type));
        Assert.Equal("You've used your Notes credits.", free.Message);
        var pro = AssistantErrors.NoCredits(new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc));
        Assert.Equal("ASSISTANT_NO_CREDITS", pro.Code);
        Assert.StartsWith("You've used your Notes credits.", pro.Message);
        Assert.Contains("1 December", pro.Message);
    }

    private static Task<Result> Check(TestHarness h, AssistantSettings settings, StubCurrentUser user)
        => AssistantAccess.CheckAsync(settings, user, h.Db, CancellationToken.None);

    private static void AssertOff(Result result)
    {
        Assert.True(result.IsFailure);
        Assert.Equal(AssistantErrors.Off, result.Error);
    }
}
