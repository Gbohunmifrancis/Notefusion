using Microsoft.EntityFrameworkCore;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Assistant;

/// <summary>Notes' tables: what a turn may be charged, what a long question is cut to, and what goes with the account.</summary>
public class AssistantEntityTests
{
    private static readonly DateTime Now = new(2026, 11, 11, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void A_turn_cannot_be_charged_more_than_it_held()
    {
        var turn = AssistantTurn.Queue(Guid.NewGuid(), Guid.NewGuid(), 0, "Why fe?", AssistantCreditPool.Pro, held: 2, "low", null, Now);
        turn.Start(Now);
        turn.Answer("{}", charged: 5, Now);
        Assert.Equal(2, turn.CreditsCharged);
        Assert.Equal(AssistantTurnStatus.Answered, turn.Status);
    }

    [Fact]
    public void A_failed_turn_is_charged_nothing()
    {
        var turn = AssistantTurn.Queue(Guid.NewGuid(), Guid.NewGuid(), 0, "Why fe?", AssistantCreditPool.Free, held: 1, "low", null, Now);
        turn.Start(Now);
        turn.Fail("AI_OFF", Now.AddSeconds(3));
        Assert.Equal(0, turn.CreditsCharged);
        Assert.Equal("AI_OFF", turn.ErrorCode);
        Assert.Equal(AssistantTurnStatus.Failed, turn.Status);
        Assert.Equal(Now.AddSeconds(3), turn.EndedAtUtc);
    }

    [Fact]
    public void Text_is_clipped_to_2000_characters()
    {
        var turn = AssistantTurn.Queue(Guid.NewGuid(), Guid.NewGuid(), 0, new string('a', 2500), AssistantCreditPool.Free, 1, "low", null, Now);
        Assert.Equal(2000, turn.Text.Length);
    }

    [Fact]
    public async Task The_assistant_tables_are_created_and_deleted_with_the_account()
    {
        using var h = new TestHarness(Now);
        var user = User.Create("Ada", "ada@example.com", h.Hasher.Hash("password123"), Now);
        h.Db.Users.Add(user);
        var conversation = AssistantConversation.Start(user.Id, null, Now);
        var turn = AssistantTurn.Queue(conversation.Id, user.Id, 0, "Why fe?", AssistantCreditPool.Pro, 1, "low", "dev", Now);
        var proposal = AssistantProposal.Offer(turn.Id, user.Id, Guid.NewGuid(), "[]", "Fix the key", Now);
        h.Db.AssistantConversations.Add(conversation);
        h.Db.AssistantTurns.Add(turn);
        h.Db.AssistantProposals.Add(proposal);
        await h.Db.SaveChangesAsync();

        h.Db.Users.Remove(user);
        await h.Db.SaveChangesAsync();

        Assert.False(await h.Db.AssistantConversations.AnyAsync());
        Assert.False(await h.Db.AssistantTurns.AnyAsync());
        Assert.False(await h.Db.AssistantProposals.AnyAsync());
    }
}
