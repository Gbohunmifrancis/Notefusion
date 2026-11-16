using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Support;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Infrastructure.Media;
using NoteFusion.Infrastructure.Transcriptions;

namespace NoteFusion.Tests.Support;

/// <summary>
/// The support chat's live touches: "Seen" on each message (the other side has read it), "typing…" both ways, and who is
/// online or when they were last seen.
/// </summary>
public class SupportPresenceTests
{
    private static readonly DateTime Now = new(2026, 11, 16, 15, 0, 0, DateTimeKind.Utc);
    private const string VisitorKey = "ssssssssssssssssssssssssssssssss";

    private sealed class World : IDisposable
    {
        public TestHarness H { get; } = new(Now);
        public InMemoryJobEvents Events { get; } = new();
        public User Admin { get; }

        public World()
        {
            Admin = User.CreateAdmin("Francis Gbohunmi", "francis@notefusion.studio", H.Hasher.Hash("pw"), Now.AddDays(-90));
            H.Db.Users.Add(Admin);
            H.Db.SaveChanges();
        }

        public Guid Id => H.Db.SupportConversations.Single().Id;

        public async Task Say(string body)
            => Assert.True((await new SendSupportMessageCommandHandler(H.Db, new StubCurrentUser(null), H.Clock, Events, H.Push, H.WebPush,
                    new SupportPictureMaker(), H.SupportPictures)
                .Handle(new SendSupportMessageCommand(body, VisitorKey, "site"), default)).IsSuccess);

        public async Task Answer(string body)
            => Assert.True((await new ReplySupportCommandHandler(H.Db, new StubCurrentUser(Admin.Id, UserRole.Admin), H.Clock, Events, H.Push,
                    H.WebPush, new SupportPictureMaker(), H.SupportPictures)
                .Handle(new ReplySupportCommand(Id, body), default)).IsSuccess);

        public async Task<SupportThreadDto> Thread(bool markRead = true)
            => (await new GetSupportThreadQueryHandler(H.Db, new StubCurrentUser(null), H.Clock, Events)
                .Handle(new GetSupportThreadQuery(VisitorKey, markRead), default)).Value;

        public async Task<AdminSupportThreadDto> Console()
            => (await new GetSupportConversationQueryHandler(H.Db, H.Clock, Events).Handle(new GetSupportConversationQuery(Id), default)).Value;

        public Task CustomerTypes()
            => new SupportCustomerTypingCommandHandler(H.Db, new StubCurrentUser(null), H.Clock, Events)
                .Handle(new SupportCustomerTypingCommand(VisitorKey), default);

        public Task AdminTypes()
            => new SupportAdminTypingCommandHandler(H.Db, new StubCurrentUser(Admin.Id, UserRole.Admin), H.Clock, Events)
                .Handle(new SupportAdminTypingCommand(Id), default);

        public Task Presence()
            => new SupportCustomerPresenceCommandHandler(H.Db, new StubCurrentUser(null), H.Clock, Events)
                .Handle(new SupportCustomerPresenceCommand(VisitorKey), default);

        public void Dispose() => H.Dispose();
    }

    private static List<JobEvent> Drain(JobWatch watch)
    {
        var events = new List<JobEvent>();
        while (watch.Events.TryRead(out var e))
            events.Add(e);
        return events;
    }

    [Fact]
    public async Task A_customers_message_is_seen_once_an_admin_opens_the_thread_and_their_open_chat_hears_it()
    {
        using var w = new World();
        await w.Say("Hello?");
        Assert.False((await w.Thread()).Messages.Single().Seen);

        using var chat = w.Events.Watch($"support:{w.Id}", "support:me")!;
        w.H.Clock.UtcNow = Now.AddMinutes(1);
        await w.Console();

        Assert.Contains(Drain(chat), e => e.Name == SupportEvents.Read);
        Assert.True((await w.Thread()).Messages.Single().Seen);
    }

    [Fact]
    public async Task Our_answer_is_seen_only_when_the_customer_looks_and_the_console_is_told_then()
    {
        using var w = new World();
        await w.Say("Hello?");
        w.H.Clock.UtcNow = Now.AddMinutes(1);
        await w.Answer("Hi! How can we help?");
        Assert.False((await w.Console()).Messages.Last().Seen);

        using var console = w.Events.Watch("admin:live", "user:admin")!;
        w.H.Clock.UtcNow = Now.AddMinutes(2);
        await w.Thread(markRead: false);   // the button's dot, a hidden tab: not seen
        Assert.False((await w.Console()).Messages.Last().Seen);
        Assert.DoesNotContain(Drain(console), e => e.Name == SupportEvents.ConsoleFeed);

        await w.Thread();
        Assert.Contains(Drain(console), e => e.Name == SupportEvents.ConsoleFeed);
        var shown = await w.Console();
        Assert.True(shown.Messages.Last().Seen);
        Assert.True(shown.Messages.First().Seen);   // and theirs, read by us when we answered

        // Looking again with nothing new from us tells nobody.
        await w.Thread();
        Assert.DoesNotContain(Drain(console), e => e.Name == SupportEvents.ConsoleFeed);
    }

    [Fact]
    public async Task A_customer_typing_is_told_to_the_console_with_the_thread_a_few_seconds_apart_at_most()
    {
        using var w = new World();
        using var console = w.Events.Watch("admin:live", "user:admin")!;
        await w.CustomerTypes();   // no thread yet: nothing to tell
        Assert.Empty(Drain(console));

        await w.Say("Hi");
        Drain(console);
        w.H.Clock.UtcNow = Now.AddSeconds(5);
        await w.CustomerTypes();
        w.H.Clock.UtcNow = Now.AddSeconds(6);
        await w.CustomerTypes();   // within 2.5 s: dropped
        var typing = Assert.Single(Drain(console), e => e.Name == SupportEvents.ConsoleTyping);
        Assert.Equal(new SupportTypingDto(ConversationId: w.Id), typing.Data);

        w.H.Clock.UtcNow = Now.AddSeconds(9);
        await w.CustomerTypes();
        Assert.Single(Drain(console), e => e.Name == SupportEvents.ConsoleTyping);
    }

    [Fact]
    public async Task An_admin_typing_is_told_to_the_customers_open_chat_by_first_name_and_to_no_one_when_it_is_closed()
    {
        using var w = new World();
        await w.Say("Hi");
        await w.AdminTypes();   // nobody looking: nothing published, nothing read

        using var chat = w.Events.Watch($"support:{w.Id}", "support:me")!;
        w.H.Clock.UtcNow = Now.AddSeconds(10);
        await w.AdminTypes();
        var typing = Assert.Single(Drain(chat));
        Assert.Equal((SupportEvents.Typing, new SupportTypingDto(Name: "Francis")), (typing.Name, typing.Data));
    }

    [Fact]
    public async Task The_console_sees_the_customer_online_while_their_chat_is_open_in_sight_and_last_seen_after()
    {
        using var w = new World();
        await w.Say("Hi");

        using (w.Events.Watch($"support:{w.Id}", "support:hidden-tab", away: true))
            Assert.False((await w.Console()).CustomerOnline);   // a tab in the background is not someone looking

        using (w.Events.Watch($"support:{w.Id}", "support:me"))
            Assert.True((await w.Console()).CustomerOnline);

        w.H.Clock.UtcNow = Now.AddMinutes(7);
        await w.Presence();   // their chat closed
        var shown = await w.Console();
        Assert.False(shown.CustomerOnline);
        Assert.Equal(Now.AddMinutes(7), shown.CustomerLastSeenAtUtc);
    }

    [Fact]
    public async Task The_customer_sees_the_team_online_while_an_admin_used_the_console_in_the_last_five_minutes()
    {
        using var w = new World();
        Assert.Equal((false, (DateTime?)null), ((await w.Thread()).TeamOnline, (await w.Thread()).TeamLastSeenAtUtc));

        w.Admin.MarkSeen(Now.AddMinutes(-3));
        w.H.Db.SaveChanges();
        var thread = await w.Thread();
        Assert.Equal((true, (DateTime?)Now.AddMinutes(-3)), (thread.TeamOnline, thread.TeamLastSeenAtUtc));

        w.H.Clock.UtcNow = Now.AddHours(2);
        thread = await w.Thread();
        Assert.Equal((false, (DateTime?)Now.AddMinutes(-3)), (thread.TeamOnline, thread.TeamLastSeenAtUtc));
    }
}
