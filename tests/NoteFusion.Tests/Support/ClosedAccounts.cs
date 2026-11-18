using Microsoft.Extensions.Logging.Abstractions;
using NoteFusion.Application.Me;

namespace NoteFusion.Tests.Support;

/// <summary>For tests about what erasing an account takes: the grace period passed and the erase run, as the worker runs it.</summary>
public static class ClosedAccounts
{
    public static async Task EraseAfterGraceAsync(TestHarness h)
    {
        h.Clock.UtcNow = h.Clock.UtcNow.AddDays(AccountClosure.GraceDays);
        var run = await new PurgeClosedAccountsCommandHandler(h.Db, h.Clock, NullLogger<PurgeClosedAccountsCommandHandler>.Instance)
            .Handle(new PurgeClosedAccountsCommand(), default);
        Assert.True(run.IsSuccess);
    }
}
