using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Assistant;
using NoteFusion.Application.Common.Ai;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Assistant;

/// <summary>
/// Notes' misuse rules and the admins' hand on them: an account paused while Claude has declined three of its requests in 24
/// hours (never an admin, and never again from the declined requests an admin cleared), blocked by an admin with a reason, and
/// the admins' reading of only the requests Claude declined, each read and change in the audit log.
/// </summary>
public class AssistantAbuseTests
{
    private static readonly DateTime Now = new(2026, 11, 11, 12, 0, 0, DateTimeKind.Utc);
    private static readonly AssistantSettings On = new() { Enabled = true, AdminsOnly = false };
    private static readonly string Declined = AiErrors.Declined.Code;

    [Fact]
    public async Task Three_declined_requests_in_24_hours_pause_a_member_until_the_oldest_is_a_day_old()
    {
        using var rig = new Rig();
        var ada = rig.Member("Ada Obi", "ada@example.com");
        var hers = rig.Conversation(ada, "Hymns");
        rig.Turn(hers, "One", Now.AddHours(-20), Declined);
        rig.Turn(hers, "Two", Now.AddHours(-10), Declined);
        // Failures of any other kind, and answers, are not declined requests.
        rig.Turn(hers, "Broke", Now.AddHours(-3), "AI_FAILED");
        rig.Turn(hers, "Stalled", Now.AddHours(-2), AssistantErrors.Stalled.Code);
        rig.Turn(hers, "Fine", Now.AddHours(-2), failedWith: null);

        var two = await rig.StateAsync(ada);
        Assert.Equal((false, (DateTime?)null, 2), (two.Paused, two.PausedUntilUtc, two.DeclinedToday));

        rig.Turn(hers, "Three", Now.AddHours(-1), Declined);
        var three = await rig.StateAsync(ada);

        Assert.Equal((true, (DateTime?)Now.AddHours(4), 3, false, (string?)null),
            (three.Paused, three.PausedUntilUtc, three.DeclinedToday, three.Blocked, three.Reason));
        // Every message of the UTC day, whatever came of it ("One" was yesterday's).
        Assert.Equal(5, three.MessagesToday);

        // The oldest a day old, the pause is over by itself; a day on, nothing is counted.
        var later = await rig.StateAsync(ada, Now.AddHours(4));
        Assert.Equal((false, 2), (later.Paused, later.DeclinedToday));
        var nextDay = await rig.StateAsync(ada, Now.AddDays(1));
        Assert.Equal((false, 0, 0), (nextDay.Paused, nextDay.DeclinedToday, nextDay.MessagesToday));

        // DeclinedPausesAt 0 turns the pause off.
        Assert.False((await rig.StateAsync(ada, settings: new AssistantSettings { DeclinedPausesAt = 0 })).Paused);
    }

    [Fact]
    public async Task An_admin_is_never_paused_but_can_be_blocked()
    {
        using var rig = new Rig();
        var femi = rig.Admin("Femi Ade", "femi@example.com");
        var other = rig.Admin("Bola Ade", "bola@example.com");
        var his = rig.Conversation(femi);
        for (var i = 0; i < 4; i++)
            rig.Turn(his, $"Declined {i}", Now.AddHours(-i - 1), Declined);

        var state = await rig.StateAsync(femi);
        Assert.Equal((false, 4), (state.Paused, state.DeclinedToday));

        Assert.True((await rig.BlockAsync(other, femi.Id, "Testing the block")).IsSuccess);
        var blocked = await rig.StateAsync(femi);
        Assert.Equal((true, false, "Testing the block"), (blocked.Blocked, blocked.Paused, blocked.Reason));
    }

    [Fact]
    public async Task A_cleared_pause_does_not_come_back_from_the_same_declined_requests()
    {
        using var rig = new Rig();
        var femi = rig.Admin("Femi Ade", "femi@example.com");
        var ada = rig.Member("Ada Obi", "ada@example.com");
        var hers = rig.Conversation(ada);
        for (var i = 0; i < 3; i++)
            rig.Turn(hers, $"Declined {i}", Now.AddHours(-i - 1), Declined);
        Assert.True((await rig.StateAsync(ada)).Paused);

        Assert.True((await rig.ClearAsync(femi, ada.Id)).IsSuccess);

        var cleared = await rig.StateAsync(ada);
        Assert.Equal((false, 0), (cleared.Paused, cleared.DeclinedToday));
        var row = await rig.H.Db.AssistantRestrictions.AsNoTracking().SingleAsync();
        Assert.Equal((ada.Id, false, (DateTime?)Now, femi.Id, Now), (row.UserId, row.Blocked, row.ClearedDeclinesAtUtc, row.SetByUserId, row.SetAtUtc));

        // Only requests declined after the clear count towards the next pause.
        rig.Turn(hers, "Again", Now.AddMinutes(1), Declined);
        rig.Turn(hers, "And again", Now.AddMinutes(2), Declined);
        var two = await rig.StateAsync(ada, Now.AddMinutes(3));
        Assert.Equal((false, 2), (two.Paused, two.DeclinedToday));
        rig.Turn(hers, "Third time", Now.AddMinutes(3), Declined);
        var again = await rig.StateAsync(ada, Now.AddMinutes(4));
        Assert.Equal((true, (DateTime?)Now.AddMinutes(1).AddDays(1)), (again.Paused, again.PausedUntilUtc));
    }

    [Fact]
    public async Task A_declined_request_still_counts_once_its_conversation_is_deleted()
    {
        using var rig = new Rig();
        var ada = rig.Member("Ada Obi", "ada@example.com");
        var hers = rig.Conversation(ada, "Gone");
        var turns = Enumerable.Range(1, 3).Select(i => rig.Turn(hers, $"Declined {i}", Now.AddHours(-i), Declined)).ToList();

        // As the delete does it: the conversation hidden and each turn's words cleared.
        hers.Delete(Now);
        turns.ForEach(t => t.Scrub());
        rig.H.Db.SaveChanges();

        var row = await rig.H.Db.AssistantTurns.AsNoTracking().FirstAsync();
        Assert.Equal(("", Declined), (row.Text, row.ErrorCode));
        Assert.True((await rig.StateAsync(ada)).Paused);
    }

    [Fact]
    public async Task Block_unblock_and_clear_write_audit_rows_and_every_route_answers_an_unknown_account_404()
    {
        using var rig = new Rig();
        var femi = rig.Admin("Femi Ade", "femi@example.com");
        var ada = rig.Member("Ada Obi", "ada@example.com");

        Assert.True((await rig.BlockAsync(femi, ada.Id, "  Spamming the chat  ")).IsSuccess);
        var row = await rig.H.Db.AssistantRestrictions.AsNoTracking().SingleAsync();
        Assert.Equal((ada.Id, true, "Spamming the chat", femi.Id, Now), (row.UserId, row.Blocked, row.Reason, row.SetByUserId, row.SetAtUtc));

        // A reason is 1 to 300 characters: anything else is refused and nothing written.
        foreach (var bad in new[] { "", "   ", new string('x', 301) })
        {
            var refused = await rig.BlockAsync(femi, ada.Id, bad);
            Assert.Equal((AssistantErrors.ValidationCode, ErrorType.Validation), (refused.Error.Code, refused.Error.Type));
        }
        rig.H.Clock.UtcNow = Now.AddMinutes(1);
        Assert.True((await rig.BlockAsync(femi, ada.Id, new string('x', 300))).IsSuccess);

        rig.H.Clock.UtcNow = Now.AddMinutes(5);
        Assert.True((await rig.UnblockAsync(femi, ada.Id)).IsSuccess);
        // Unblocking an account that is not blocked changes nothing and writes nothing.
        Assert.True((await rig.UnblockAsync(femi, ada.Id)).IsSuccess);
        row = await rig.H.Db.AssistantRestrictions.AsNoTracking().SingleAsync();
        Assert.Equal((false, (string?)null, Now.AddMinutes(5)), (row.Blocked, row.Reason, row.SetAtUtc));

        rig.H.Clock.UtcNow = Now.AddMinutes(6);
        Assert.True((await rig.ClearAsync(femi, ada.Id)).IsSuccess);

        var audit = await rig.H.Db.AdminAuditLogs.AsNoTracking().OrderBy(a => a.OccurredAtUtc).ToListAsync();
        Assert.Equal(
            [AdminAuditAction.BlockNotes, AdminAuditAction.BlockNotes, AdminAuditAction.UnblockNotes, AdminAuditAction.ClearNotesPause],
            audit.Select(a => a.Action));
        Assert.All(audit, a => Assert.Equal((femi.Id, (Guid?)ada.Id, "ada@example.com"), (a.ActorUserId, a.TargetUserId, a.TargetEmail)));
        Assert.Equal("Spamming the chat", audit[0].Note);

        var nobody = Guid.NewGuid();
        Assert.Equal("USER_NOT_FOUND", (await rig.BlockAsync(femi, nobody, "Spam")).Error.Code);
        Assert.Equal("USER_NOT_FOUND", (await rig.UnblockAsync(femi, nobody)).Error.Code);
        Assert.Equal("USER_NOT_FOUND", (await rig.ClearAsync(femi, nobody)).Error.Code);
        Assert.Equal("USER_NOT_FOUND", (await rig.DeclinedAsync(femi, nobody)).Error.Code);
        Assert.Equal(ErrorType.NotFound, (await rig.DeclinedAsync(femi, nobody)).Error.Type);
        Assert.Equal(1, await rig.H.Db.AssistantRestrictions.AsNoTracking().CountAsync());
        Assert.Equal(4, await rig.H.Db.AdminAuditLogs.AsNoTracking().CountAsync());
    }

    [Fact]
    public async Task The_declined_read_is_only_the_declined_requests_words_newest_first_a_deleted_ones_as_removed()
    {
        using var rig = new Rig();
        var femi = rig.Admin("Femi Ade", "femi@example.com");
        var ada = rig.Member("Ada Obi", "ada@example.com");
        // Named, as the runner names it, after its first answered question: words Claude did not decline.
        var hymns = rig.Conversation(ada, "Why does Abide with Me modulate in bar nine?", Now.AddDays(-2));
        rig.Turn(hymns, "Why does Abide with Me modulate in bar nine?", Now.AddHours(-5), failedWith: null);
        var first = rig.Turn(hymns, "Something it would not do", Now.AddHours(-2), Declined);
        rig.Turn(hymns, "A request that broke", Now.AddHours(-1), "AI_FAILED");
        var newest = rig.Turn(hymns, "Something else it would not do", Now.AddMinutes(-30), Declined);
        var gone = rig.Conversation(ada, "Deleted one");
        var removed = rig.Turn(gone, "Words she deleted", Now.AddHours(-3), Declined);
        gone.Delete(Now);
        removed.Scrub();
        rig.H.Db.SaveChanges();
        rig.Turn(hymns, "Too old to show", Now.AddDays(-31), Declined);
        var bola = rig.Member("Bola Ade", "bola@example.com");
        rig.Turn(rig.Conversation(bola), "Not hers", Now.AddHours(-1), Declined);

        var read = await rig.DeclinedAsync(femi, ada.Id);

        Assert.True(read.IsSuccess, read.IsFailure ? read.Error.Message : null);
        Assert.Equal(
            [(newest.Id, Now.AddMinutes(-30), Now.AddDays(-2), "Something else it would not do", false),
             (first.Id, Now.AddHours(-2), Now.AddDays(-2), "Something it would not do", false),
             (removed.Id, Now.AddHours(-3), Now.AddDays(-40), (string?)null, true)],
            read.Value.Select(d => (d.TurnId, d.AtUtc, d.ConversationStartedAtUtc, d.Text, d.Removed)));
        var json = JsonSerializer.Serialize(read.Value);
        // No title (it is an answered question's words), no answered question, no answer.
        foreach (var never in new[] { "Abide", "modulate", "bar nine", "Yes.", "broke", "Words she deleted", "Deleted one", "Too old", "Not hers" })
            Assert.DoesNotContain(never, json);
        Assert.DoesNotContain("itle", json);

        var audit = await rig.H.Db.AdminAuditLogs.AsNoTracking().SingleAsync();
        Assert.Equal((AdminAuditAction.ReadNotesDeclined, femi.Id, (Guid?)ada.Id), (audit.Action, audit.ActorUserId, audit.TargetUserId));

        // At most the newest 50.
        var chi = rig.Member("Chi Eze", "chi@example.com");
        var his = rig.Conversation(chi, "Lots");
        for (var i = 0; i < 55; i++)
            rig.Turn(his, $"Declined {i}", Now.AddMinutes(-i - 1), Declined);
        var many = (await rig.DeclinedAsync(femi, chi.Id)).Value;
        Assert.Equal(50, many.Count);
        Assert.Equal("Declined 0", many[0].Text);
        Assert.Equal("Declined 49", many[^1].Text);
    }

    [Fact]
    public async Task The_flags_list_accounts_with_a_declined_request_in_30_days_or_a_restriction()
    {
        using var rig = new Rig();
        var femi = rig.Admin("Femi Ade", "femi@example.com");
        var ada = rig.Member("Ada Obi", "ada@example.com");
        var hers = rig.Conversation(ada);
        rig.Turn(hers, "Old", Now.AddDays(-10), Declined);
        for (var i = 0; i < 3; i++)
            rig.Turn(hers, $"Declined {i}", Now.AddHours(-i - 1), Declined);
        var bola = rig.Member("Bola Ade", "bola@example.com");
        Assert.True((await rig.BlockAsync(femi, bola.Id, "Abusive messages")).IsSuccess);
        var chi = rig.Member("Chi Eze", "chi@example.com");
        rig.Turn(rig.Conversation(chi), "Long ago", Now.AddDays(-31), Declined);
        var dayo = rig.Member("Dayo Ola", "dayo@example.com");
        rig.Turn(rig.Conversation(dayo), "Fine", Now.AddHours(-1), "AI_FAILED");
        var his = rig.Conversation(femi);
        for (var i = 0; i < 3; i++)
            rig.Turn(his, $"Mine {i}", Now.AddHours(-i - 1), Declined);

        var flags = await new GetAssistantFlagsQueryHandler(rig.H.Db, rig.H.Clock, On).Handle(new GetAssistantFlagsQuery(), default);

        Assert.True(flags.IsSuccess);
        var byId = flags.Value.ToDictionary(f => f.UserId);
        // Chi's only declined request is over 30 days old and Dayo's failure was no refusal: neither is listed.
        Assert.Equal(new[] { ada.Id, bola.Id, femi.Id }.Order(), flags.Value.Select(f => f.UserId).Order());
        // The paused member comes first.
        Assert.Equal(ada.Id, flags.Value[0].UserId);
        Assert.Equal(
            ("Ada Obi", "ada@example.com", 3, 4, (DateTime?)Now.AddHours(-1), true, (DateTime?)Now.AddHours(21), false, (string?)null),
            (byId[ada.Id].Name, byId[ada.Id].Email, byId[ada.Id].Declined24h, byId[ada.Id].Declined30d, byId[ada.Id].LastDeclinedAtUtc,
             byId[ada.Id].Paused, byId[ada.Id].PausedUntilUtc, byId[ada.Id].Blocked, byId[ada.Id].Reason));
        Assert.Equal((0, 0, (DateTime?)null, false, true, "Abusive messages"),
            (byId[bola.Id].Declined24h, byId[bola.Id].Declined30d, byId[bola.Id].LastDeclinedAtUtc, byId[bola.Id].Paused, byId[bola.Id].Blocked, byId[bola.Id].Reason));
        // An admin is listed with what Claude declined, and never paused.
        Assert.Equal((3, false), (byId[femi.Id].Declined24h, byId[femi.Id].Paused));
        // No text of any request is in the list.
        Assert.DoesNotContain("Declined 0", JsonSerializer.Serialize(flags.Value));
    }

    [Fact]
    public void The_new_codes_and_words_are_as_agreed()
    {
        Assert.Equal(("ASSISTANT_BLOCKED", ErrorType.Forbidden), (AssistantErrors.Blocked.Code, AssistantErrors.Blocked.Type));
        Assert.Equal("Notes is switched off on your account. If you think that's a mistake, chat with us.", AssistantErrors.Blocked.Message);
        Assert.Equal(("ASSISTANT_PAUSED", ErrorType.Forbidden), (AssistantErrors.Paused.Code, AssistantErrors.Paused.Type));
        Assert.Equal("Notes is paused on your account for now. If you think that's a mistake, chat with us.", AssistantErrors.Paused.Message);
        Assert.Equal(("AI_DECLINED", "That request was declined."), (AiErrors.Declined.Code, AiErrors.Declined.Message));
        // The turn keeps the code through a delete's scrub under the same name.
        Assert.Equal(AssistantTurn.DeclinedCode, AiErrors.Declined.Code);
        Assert.Equal((3, 60), (new AssistantSettings().DeclinedPausesAt, new AssistantSettings().MessagesPerDay));
    }

    private sealed class Rig : IDisposable
    {
        public TestHarness H { get; } = new(Now);

        public User Admin(string name, string email) => Add(User.CreateAdmin(name, email, "hash", Now.AddDays(-30)));

        public User Member(string name, string email) => Add(User.Create(name, email, "hash", Now.AddDays(-30)));

        private User Add(User user)
        {
            H.Db.Users.Add(user);
            H.Db.SaveChanges();
            return user;
        }

        public AssistantConversation Conversation(User user, string title = "", DateTime? startedAt = null)
        {
            var conversation = AssistantConversation.Start(user.Id, null, startedAt ?? Now.AddDays(-40));
            if (title.Length > 0)
                conversation.Rename(title);
            H.Db.AssistantConversations.Add(conversation);
            H.Db.SaveChanges();
            return conversation;
        }

        /// <summary>A turn queued at <paramref name="at"/>: failed with <paramref name="failedWith"/>, or answered when it is null.</summary>
        public AssistantTurn Turn(AssistantConversation conversation, string text, DateTime at, string? failedWith)
        {
            var index = H.Db.AssistantTurns.AsNoTracking().Count(t => t.ConversationId == conversation.Id);
            var turn = AssistantTurn.Queue(conversation.Id, conversation.UserId, index, text, AssistantCreditPool.Free, 2, "low", null, at);
            turn.Start(at);
            if (failedWith is null)
                turn.Answer("""{"answer":"Yes.","bars":[],"pictures":[],"proposals":[],"sources":[],"followUps":[]}""", 1, at);
            else
                turn.Fail(failedWith, at.AddSeconds(5));
            H.Db.AssistantTurns.Add(turn);
            H.Db.SaveChanges();
            return turn;
        }

        public Task<AssistantRestrictionState> StateAsync(User user, DateTime? now = null, AssistantSettings? settings = null)
            => AssistantAbuse.StateAsync(H.Db, user.Id, settings ?? On, now ?? Now, default);

        private static StubCurrentUser Caller(User admin) => new(admin.Id, admin.Role, admin.Email, admin.FullName);

        public Task<Result> BlockAsync(User admin, Guid userId, string reason)
            => new BlockAssistantCommandHandler(H.Db, Caller(admin), H.AuditAs(admin), H.Clock)
                .Handle(new BlockAssistantCommand(userId, reason), default);

        public Task<Result> UnblockAsync(User admin, Guid userId)
            => new UnblockAssistantCommandHandler(H.Db, Caller(admin), H.AuditAs(admin), H.Clock)
                .Handle(new UnblockAssistantCommand(userId), default);

        public Task<Result> ClearAsync(User admin, Guid userId)
            => new ClearAssistantPauseCommandHandler(H.Db, Caller(admin), H.AuditAs(admin), H.Clock)
                .Handle(new ClearAssistantPauseCommand(userId), default);

        public Task<Result<IReadOnlyList<AssistantDeclinedDto>>> DeclinedAsync(User admin, Guid userId)
            => new GetAssistantDeclinedQueryHandler(H.Db, H.Clock, H.AuditAs(admin))
                .Handle(new GetAssistantDeclinedQuery(userId), default);

        public void Dispose() => H.Dispose();
    }
}
