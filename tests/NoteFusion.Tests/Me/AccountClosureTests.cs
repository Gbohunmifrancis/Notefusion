using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NoteFusion.Application.Admin.Commands;
using NoteFusion.Application.Auth.Commands;
using NoteFusion.Application.Library.Commands;
using NoteFusion.Application.Library.Queries;
using NoteFusion.Application.Me;
using NoteFusion.Application.Me.Commands;
using NoteFusion.Application.Transcriptions.Dtos;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Me;

/// <summary>
/// After closing: the account is kept 30 days, in which only an admin can restore it, then erased; a legal hold keeps it
/// however long it holds. A closed account cannot sign in and its links stop working.
/// </summary>
public class AccountClosureTests
{
    private const string Password = "password123";

    [Fact]
    public async Task A_closed_account_is_erased_after_thirty_days_and_not_before()
    {
        using var h = new TestHarness();
        var user = await Closed(h);
        var other = await Seed(h, "other@example.com");
        await SaveSheet(h, other);

        h.Clock.UtcNow = h.Clock.UtcNow.AddDays(29);
        Assert.Equal(0, (await Purge(h)).Value);
        Assert.True(await h.Db.Users.AnyAsync(u => u.Id == user.Id));

        h.Clock.UtcNow = h.Clock.UtcNow.AddDays(1);
        Assert.Equal(1, (await Purge(h)).Value);
        Assert.False(await h.Db.Users.AnyAsync(u => u.Id == user.Id));
        Assert.False(await h.Db.Transcriptions.AnyAsync(t => t.UserId == user.Id));
        Assert.False(await h.Db.FolderShares.AnyAsync(f => f.UserId == user.Id));
        // One nameless row says the account was deleted, as before; everyone else is untouched.
        Assert.Equal([UserActivity.AccountDeleted],
            await h.Db.UserActivities.Where(a => a.UserId == user.Id).Select(a => a.Name).ToListAsync());
        Assert.Equal(1, await h.Db.Transcriptions.CountAsync(t => t.UserId == other.Id));
    }

    [Fact]
    public async Task A_legal_hold_keeps_the_account_until_it_is_lifted()
    {
        using var h = new TestHarness();
        var user = await Closed(h);
        var admin = await Admin(h);

        var refused = await Hold(h, admin, user, true, "  ");
        Assert.Equal("ADMIN_LEGAL_HOLD_REASON", refused.Error.Code);
        Assert.True((await Hold(h, admin, user, true, "Police request ref 2026/114")).IsSuccess);

        h.Clock.UtcNow = h.Clock.UtcNow.AddDays(90);
        Assert.Equal(0, (await Purge(h)).Value);
        var held = await h.Db.Users.AsNoTracking().SingleAsync(u => u.Id == user.Id);
        Assert.Equal("Police request ref 2026/114", held.LegalHoldReason);
        Assert.True(await h.Db.Transcriptions.AnyAsync(t => t.UserId == user.Id));

        Assert.True((await Hold(h, admin, user, false, null)).IsSuccess);
        Assert.Equal(1, (await Purge(h)).Value);
        Assert.False(await h.Db.Users.AnyAsync(u => u.Id == user.Id));
        Assert.Equal(
            [AdminAuditAction.PlaceLegalHold, AdminAuditAction.LiftLegalHold],
            await h.Db.AdminAuditLogs.OrderBy(a => a.OccurredAtUtc).Select(a => a.Action).ToListAsync());
    }

    [Fact]
    public async Task Only_an_admin_restores_it_and_then_it_signs_in_again()
    {
        using var h = new TestHarness();
        var user = await Closed(h);
        var admin = await Admin(h);

        // Closed: sign-in says so, and an admin's Reactivate is not the way back.
        var login = await Login(h);
        Assert.Equal("AUTH_ACCOUNT_CLOSED", login.Error.Code);
        var reactivate = await new ReactivateUserCommandHandler(h.Db, new StubCurrentUser(admin.Id, UserRole.Admin), h.AuditAs(admin))
            .Handle(new ReactivateUserCommand(user.Id), default);
        Assert.Equal("ADMIN_ACCOUNT_CLOSED", reactivate.Error.Code);

        Assert.True((await Restore(h, admin, user)).IsSuccess);
        var open = await h.Db.Users.AsNoTracking().SingleAsync(u => u.Id == user.Id);
        Assert.Null(open.ClosedAtUtc);
        Assert.True(open.IsActive);
        Assert.True((await Login(h)).IsSuccess);
        Assert.Equal("ADMIN_ACCOUNT_NOT_CLOSED", (await Restore(h, admin, user)).Error.Code);
        Assert.Contains(await h.Db.AdminAuditLogs.Select(a => a.Action).ToListAsync(), a => a == AdminAuditAction.RestoreAccount);

        // Restored, it is no longer erased when the 30 days would have passed.
        h.Clock.UtcNow = h.Clock.UtcNow.AddDays(31);
        Assert.Equal(0, (await Purge(h)).Value);
    }

    [Fact]
    public async Task A_closed_accounts_shared_link_stops_and_comes_back_with_a_restore()
    {
        using var h = new TestHarness();
        var user = await Seed(h);
        var sheetId = await SaveSheet(h, user);
        var sheet = await h.Db.Transcriptions.SingleAsync(t => t.Id == sheetId);
        sheet.Share("share-token-1", h.Clock.UtcNow);
        await h.Db.SaveChangesAsync();
        var read = () => new GetSharedTranscriptionQueryHandler(h.Db).Handle(new GetSharedTranscriptionQuery("share-token-1"), default);
        Assert.True((await read()).IsSuccess);

        await Close(h, user);
        Assert.Equal("SHARE_NOT_FOUND", (await read()).Error.Code);

        var admin = await Admin(h);
        await Restore(h, admin, user);
        Assert.True((await read()).IsSuccess);
    }

    // ---------------------------------------------------------------- helpers

    private static async Task<User> Seed(TestHarness h, string email = "user@example.com")
    {
        var user = User.Create("Test User", email, h.Hasher.Hash(Password), h.Clock.UtcNow);
        h.MarkEmailVerified(user);
        h.Db.Users.Add(user);
        await h.Db.SaveChangesAsync();
        return user;
    }

    private static async Task<User> Admin(TestHarness h)
    {
        var admin = await Seed(h, $"admin-{Guid.NewGuid():N}@example.com");
        admin.PromoteToAdmin();
        await h.Db.SaveChangesAsync();
        return admin;
    }

    private static async Task<Guid> SaveSheet(TestHarness h, User user)
    {
        var saved = await new SaveTranscriptionCommandHandler(h.Db, new StubCurrentUser(user.Id), h.QuotaGate, h.Clock).Handle(
            new SaveTranscriptionCommand("My Song", "C", 120, "4/4", "<score/>",
                [new NoteEventDto(60, 0.0, 1.0, 0, "", "", 0.99)], 0.95, SourceJobId: null), default);
        return saved.Value.Id;
    }

    private static async Task Close(TestHarness h, User user)
    {
        var closed = await new DeleteMyAccountCommandHandler(h.Db, h.Hasher, new StubGoogleTokenValidator(), new StubCurrentUser(user.Id), h.Clock)
            .Handle(new DeleteMyAccountCommand(Password, null), default);
        Assert.True(closed.IsSuccess);
    }

    private static async Task<User> Closed(TestHarness h)
    {
        var user = await Seed(h);
        await SaveSheet(h, user);
        h.Db.FolderShares.Add(FolderShare.Create(user.Id, "Sunday choir", "folder-token-1", h.Clock.UtcNow));
        await h.Db.SaveChangesAsync();
        await Close(h, user);
        return user;
    }

    private static Task<NoteFusion.Shared.Results.Result<int>> Purge(TestHarness h)
        => new PurgeClosedAccountsCommandHandler(h.Db, h.Clock, NullLogger<PurgeClosedAccountsCommandHandler>.Instance)
            .Handle(new PurgeClosedAccountsCommand(), default);

    private static Task<NoteFusion.Shared.Results.Result> Restore(TestHarness h, User admin, User user)
        => new RestoreAccountCommandHandler(h.Db, h.AuditAs(admin), h.Clock).Handle(new RestoreAccountCommand(user.Id), default);

    private static Task<NoteFusion.Shared.Results.Result> Hold(TestHarness h, User admin, User user, bool hold, string? reason)
        => new SetLegalHoldCommandHandler(h.Db, h.AuditAs(admin), h.Clock).Handle(new SetLegalHoldCommand(user.Id, hold, reason), default);

    private static Task<NoteFusion.Shared.Results.Result<NoteFusion.Application.Auth.Dtos.LoginResponse>> Login(TestHarness h)
        => new LoginCommandHandler(h.Db, h.Hasher, h.TokenIssuer, h.Tokens, h.Clock, h.Country, h.Email, h.QuotaGate)
            .Handle(new LoginCommand("user@example.com", Password), default);
}
