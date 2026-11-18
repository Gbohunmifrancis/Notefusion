using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using NoteFusion.Application.Assistant;
using NoteFusion.Application.Assistant.Tools;
using NoteFusion.Application.Common.Ai;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Me.Commands;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Infrastructure.Assistant;
using NoteFusion.Infrastructure.Common;
using NoteFusion.Infrastructure.Persistence;
using NoteFusion.Infrastructure.Transcriptions;
using NoteFusion.Shared.Results;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Assistant;

/// <summary>
/// The turn worker: which queued turns run (one an account, side by side across accounts, four at most), the sweep that
/// fails what stalled and deletes week-old pages (Notes on or off), the bell a new turn rings, and the pages going with their
/// turn or account.
/// The turns run through <see cref="AssistantDependencyInjection.AddAssistant"/>'s own registrations, each in its own scope
/// on a connection of its own (a shared in-memory database), with Claude scripted.
/// </summary>
public class AssistantTurnWorkerTests
{
    private static readonly DateTime Now = new(2026, 11, 11, 12, 0, 0, DateTimeKind.Utc);
    private const string Password = "password123";

    [Fact]
    public async Task One_turn_per_account_runs_at_a_time_and_the_next_waits_its_turn()
    {
        await using var rig = new Rig();
        var ada = rig.Account("ada@example.com");
        var first = rig.Ask(ada, "What is a fe?");
        var second = rig.Ask(ada, "And a ta?");
        var seen = new List<(string Question, AssistantTurnStatus First, AssistantTurnStatus Second, int Used, int Claimed)>();
        rig.Claude.OnChat = async question =>
        {
            // A pass that looks while one of Ada's turns runs starts nothing of hers.
            var claimed = await AssistantWork.RunDueAsync(rig.Scopes, rig.Settings, rig.Clock, default);
            seen.Add((question, (await rig.TurnAsync(first)).Status, (await rig.TurnAsync(second)).Status, await rig.UsedAsync(ada), claimed));
            return Answer("Here it is.");
        };

        var ran = await AssistantWork.RunDueAsync(rig.Scopes, rig.Settings, rig.Clock, default);

        Assert.Equal(2, ran);
        // In order, never both at once, and both hold their credits (two each) until each ends (charged one).
        Assert.Equal(
            [("What is a fe?", AssistantTurnStatus.Running, AssistantTurnStatus.Queued, 4, 0),
             ("And a ta?", AssistantTurnStatus.Answered, AssistantTurnStatus.Running, 3, 0)],
            seen);
        Assert.Equal(AssistantTurnStatus.Answered, (await rig.TurnAsync(second)).Status);
        Assert.Equal(2, await rig.UsedAsync(ada));
    }

    [Fact]
    public async Task Turns_of_two_accounts_run_side_by_side()
    {
        await using var rig = new Rig();
        var hers = rig.Ask(rig.Account("ada@example.com"), "What is a fe?");
        var his = rig.Ask(rig.Account("bola@example.com"), "What is a ta?");
        var both = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var arrived = 0;
        rig.Claude.OnChat = async _ =>
        {
            // Each answer waits for the other turn to have reached Claude: run one after the other, neither would.
            if (Interlocked.Increment(ref arrived) == 2)
                both.SetResult();
            await both.Task.WaitAsync(TimeSpan.FromSeconds(10));
            return Answer("Here it is.");
        };

        var ran = await AssistantWork.RunDueAsync(rig.Scopes, rig.Settings, rig.Clock, default);

        Assert.Equal(2, ran);
        Assert.Equal(AssistantTurnStatus.Answered, (await rig.TurnAsync(hers)).Status);
        Assert.Equal(AssistantTurnStatus.Answered, (await rig.TurnAsync(his)).Status);
    }

    [Fact]
    public async Task No_more_than_four_turns_run_at_once()
    {
        await using var rig = new Rig();
        var turns = Enumerable.Range(1, 5).Select(i => rig.Ask(rig.Account($"singer{i}@example.com"), $"Question {i}?")).ToList();
        var four = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int arrived = 0, running = 0, most = 0;
        rig.Claude.OnChat = async _ =>
        {
            var now = Interlocked.Increment(ref running);
            InterlockedMax(ref most, now);
            // The first four wait together a moment, long enough for a fifth to arrive if it were let in.
            if (Interlocked.Increment(ref arrived) == 4)
            {
                await Task.Delay(300);
                four.SetResult();
            }
            await four.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Interlocked.Decrement(ref running);
            return Answer("Here it is.");
        };

        var ran = await AssistantWork.RunDueAsync(rig.Scopes, rig.Settings, rig.Clock, default);

        Assert.Equal(5, ran);
        Assert.Equal(4, most);
        foreach (var turn in turns)
            Assert.Equal(AssistantTurnStatus.Answered, (await rig.TurnAsync(turn)).Status);
    }

    [Fact]
    public async Task A_turn_left_running_for_twenty_five_minutes_fails_and_costs_nothing()
    {
        await using var rig = new Rig();
        var (ada, bola, chi, dayo) = (rig.Account("ada@example.com"), rig.Account("bola@example.com"),
            rig.Account("chi@example.com"), rig.Account("dayo@example.com"));
        // A turn's own run is stopped at twenty minutes, so one still running at twenty-five has stalled.
        var stuck = rig.Ask(ada, "Stuck?", at: Now.AddMinutes(-30), startedAt: Now.AddMinutes(-26));
        var busy = rig.Ask(bola, "Busy?", at: Now.AddMinutes(-25), startedAt: Now.AddMinutes(-24));
        // Queued for over an hour (the worker off, say): released too, so its held credits come back.
        var forgotten = rig.Ask(chi, "Never ran?", at: Now.AddMinutes(-61));
        var waiting = rig.Ask(dayo, "Waiting?", at: Now.AddMinutes(-59));
        Assert.Equal(2, await rig.UsedAsync(ada));
        using var adaWatches = rig.Events.Watch(AssistantEvents.Key(rig.ConversationOf(ada)), "ada")!;
        using var bolaWatches = rig.Events.Watch(AssistantEvents.Key(rig.ConversationOf(bola)), "bola")!;

        await using var db = rig.Db();
        var swept = await AssistantWork.SweepAsync(db, rig.Uploads, rig.Settings, rig.Clock, default, rig.Events);

        Assert.Equal(2, swept);
        // A client watching a released turn's conversation is told at once; one watching a turn still running is not.
        Assert.True(adaWatches.Events.TryRead(out var told));
        Assert.Equal(AssistantEvents.Turn, told.Name);
        Assert.False(bolaWatches.Events.TryRead(out _));
        foreach (var turn in new[] { stuck, forgotten })
        {
            var row = await rig.TurnAsync(turn);
            Assert.Equal(AssistantTurnStatus.Failed, row.Status);
            Assert.Equal(AssistantErrors.Stalled.Code, row.ErrorCode);
            Assert.Equal(0, row.CreditsCharged);
            Assert.Null(row.Stage);
            Assert.Equal(Now, row.EndedAtUtc);
        }
        Assert.Equal(0, await rig.UsedAsync(ada));
        Assert.Equal(0, await rig.UsedAsync(chi));
        Assert.Equal(AssistantTurnStatus.Running, (await rig.TurnAsync(busy)).Status);
        Assert.Equal(AssistantTurnStatus.Queued, (await rig.TurnAsync(waiting)).Status);
        Assert.Equal(2, await rig.UsedAsync(bola));
    }

    [Fact]
    public async Task An_answer_that_comes_after_the_sweep_failed_its_turn_is_dropped_and_charges_nothing()
    {
        await using var rig = new Rig();
        var ada = rig.Account("ada@example.com");
        var turn = rig.Ask(ada, "What is a fe?");
        rig.Claude.OnChat = async _ =>
        {
            // Claude is so slow that the sweep finds the turn running for over twenty-five minutes and fails it.
            rig.Clock.UtcNow = Now.AddMinutes(26);
            await using var db = rig.Db();
            Assert.Equal(1, await AssistantWork.SweepAsync(db, rig.Uploads, rig.Settings, rig.Clock, default));
            return Answer("A fe is fah raised a semitone.");
        };

        Assert.Equal(1, await AssistantWork.RunDueAsync(rig.Scopes, rig.Settings, rig.Clock, default));

        var row = await rig.TurnAsync(turn);
        Assert.Equal(AssistantTurnStatus.Failed, row.Status);
        Assert.Equal(AssistantErrors.Stalled.Code, row.ErrorCode);
        Assert.Equal(0, row.CreditsCharged);
        Assert.Null(row.AnswerJson);
        Assert.Equal(Now.AddMinutes(26), row.EndedAtUtc);
        Assert.Equal(0, await rig.UsedAsync(ada));
        await using var check = rig.Db();
        Assert.Equal("", (await check.AssistantConversations.AsNoTracking().SingleAsync()).Title);
    }

    [Fact]
    public async Task A_turn_whose_run_throws_is_failed_uncharged_and_the_others_still_run()
    {
        await using var rig = new Rig();
        var ada = rig.Account("ada@example.com");
        var hers = rig.Ask(ada, "What is a fe?");
        var his = rig.Ask(rig.Account("bola@example.com"), "What is a ta?");
        rig.Events.Broken = AssistantEvents.Key(rig.ConversationOf(ada));

        var ran = await AssistantWork.RunDueAsync(rig.Scopes, rig.Settings, rig.Clock, default);

        Assert.Equal(2, ran);
        var row = await rig.TurnAsync(hers);
        Assert.Equal(AssistantTurnStatus.Failed, row.Status);
        Assert.Equal(AssistantErrors.Stalled.Code, row.ErrorCode);
        Assert.Equal(0, row.CreditsCharged);
        Assert.Equal(0, await rig.UsedAsync(ada));
        Assert.Equal(AssistantTurnStatus.Answered, (await rig.TurnAsync(his)).Status);
    }

    [Fact]
    public async Task A_turn_that_runs_past_its_deadline_is_failed_uncharged_and_the_next_one_runs()
    {
        await using var rig = new Rig();
        var ada = rig.Account("ada@example.com");
        var stuck = rig.Ask(ada, "Stuck?");
        var next = rig.Ask(ada, "And then?");
        rig.Claude.OnChat = async question =>
        {
            // Claude never answers this one in time.
            if (question == "Stuck?")
                await Task.Delay(TimeSpan.FromSeconds(30), rig.Claude.Token);
            return Answer("Here it is.");
        };

        var ran = await AssistantWork.RunDueAsync(rig.Scopes, rig.Settings, rig.Clock, default, turnDeadline: TimeSpan.FromMilliseconds(300));

        Assert.Equal(2, ran);
        var row = await rig.TurnAsync(stuck);
        Assert.Equal((AssistantTurnStatus.Failed, AssistantErrors.Stalled.Code, 0), (row.Status, row.ErrorCode, row.CreditsCharged));
        Assert.Null(row.AnswerJson);
        // Not a shutdown: the worker goes on, and the account's next turn is answered.
        Assert.Equal(AssistantTurnStatus.Answered, (await rig.TurnAsync(next)).Status);
        Assert.Equal(1, await rig.UsedAsync(ada));
        Assert.Equal(TimeSpan.FromMinutes(20), AssistantWork.TurnDeadline);
        Assert.True(AssistantWork.TurnDeadline < AssistantWork.StalledAfter);
    }

    [Fact]
    public async Task A_turn_stopped_by_shutdown_is_failed_uncharged_and_nothing_more_starts()
    {
        await using var rig = new Rig();
        var ada = rig.Account("ada@example.com");
        var stopped = rig.Ask(ada, "Stopped?");
        var next = rig.Ask(ada, "And then?");
        using var shutdown = new CancellationTokenSource();
        rig.Claude.OnChat = async _ =>
        {
            shutdown.Cancel();
            await Task.Delay(TimeSpan.FromSeconds(30), rig.Claude.Token);
            return Answer("Here it is.");
        };

        try
        {
            await AssistantWork.RunDueAsync(rig.Scopes, rig.Settings, rig.Clock, shutdown.Token);
        }
        catch (OperationCanceledException)
        {
            // A look under way when the stop came ends with it; the turn it ran is failed all the same.
        }

        var row = await rig.TurnAsync(stopped);
        Assert.Equal((AssistantTurnStatus.Failed, AssistantErrors.Stalled.Code, 0), (row.Status, row.ErrorCode, row.CreditsCharged));
        Assert.Equal(AssistantTurnStatus.Queued, (await rig.TurnAsync(next)).Status);
        Assert.Equal(1, rig.Claude.Chats);
    }

    [Fact]
    public async Task A_conflict_on_its_answer_save_still_ends_the_turn_uncharged()
    {
        await using var rig = new Rig(interceptors: [new ConflictOnAnswer()]);
        var ada = rig.Account("ada@example.com");
        var turn = rig.Ask(ada, "What is a fe?");

        Assert.Equal(1, await AssistantWork.RunDueAsync(rig.Scopes, rig.Settings, rig.Clock, default));

        // The conflict was another row's, not the turn's: the turn is not left running.
        var row = await rig.TurnAsync(turn);
        Assert.Equal(AssistantTurnStatus.Failed, row.Status);
        Assert.Equal(AssistantErrors.Stalled.Code, row.ErrorCode);
        Assert.Equal(0, row.CreditsCharged);
        Assert.Equal(0, await rig.UsedAsync(ada));
    }

    [Fact]
    public async Task A_page_is_forgotten_only_once_its_file_is_deleted()
    {
        await using var rig = new Rig();
        var ada = rig.Account("ada@example.com");
        var first = rig.Ask(ada, "Is this right?", at: Now.AddDays(-9), page: "job-1", answered: true);
        var second = rig.Ask(ada, "And this one?", at: Now.AddDays(-8), page: "job-2", answered: true);
        var (firstKey, secondKey) = (first.PageUploadKey!, second.PageUploadKey!);

        // The file store's breaker is open: this run is skipped, nothing deleted or forgotten.
        await using (var db = rig.Db())
            Assert.Equal(0, await AssistantWork.DeleteOldPagesAsync(db, rig.Uploads, rig.Settings, rig.Clock, default,
                new Down(OutboundProviders.FileStore)));
        Assert.Empty(rig.Uploads.Deleted);
        Assert.Equal(firstKey, (await rig.TurnAsync(first)).PageUploadKey);

        // The store deletes one and refuses the other: only the deleted one is forgotten.
        rig.Uploads.RefuseToDelete[firstKey] = true;
        await using (var db = rig.Db())
            Assert.Equal(1, await AssistantWork.DeleteOldPagesAsync(db, rig.Uploads, rig.Settings, rig.Clock, default,
                new Down(OutboundProviders.Email)));
        Assert.Equal(firstKey, (await rig.TurnAsync(first)).PageUploadKey);
        Assert.True(rig.Uploads.Files.ContainsKey(firstKey));
        Assert.Null((await rig.TurnAsync(second)).PageUploadKey);

        // The next run deletes and forgets it.
        rig.Uploads.RefuseToDelete.Clear();
        await using (var db = rig.Db())
            Assert.Equal(1, await AssistantWork.DeleteOldPagesAsync(db, rig.Uploads, rig.Settings, rig.Clock, default));
        var gone = await rig.TurnAsync(first);
        Assert.Null(gone.PageUploadKey);
        Assert.Null(gone.PageJobId);
        Assert.Empty(rig.Uploads.Files);
        Assert.Equal([secondKey, firstKey], rig.Uploads.Deleted);
    }

    [Fact]
    public async Task Pages_older_than_seven_days_are_deleted_and_forgotten()
    {
        await using var rig = new Rig();
        var ada = rig.Account("ada@example.com");
        var old = rig.Ask(ada, "Is this right?", at: Now.AddDays(-8), page: "job-old", answered: true);
        var recent = rig.Ask(ada, "And this one?", at: Now.AddDays(-6), page: "job-recent", answered: true);
        var oldKey = old.PageUploadKey!;

        await using var db = rig.Db();
        var swept = await AssistantWork.SweepAsync(db, rig.Uploads, rig.Settings, rig.Clock, default);

        Assert.Equal(1, swept);
        Assert.Equal([oldKey], rig.Uploads.Deleted);
        Assert.Equal([recent.PageUploadKey!], rig.Uploads.Files.Keys);
        var gone = await rig.TurnAsync(old);
        Assert.Null(gone.PageUploadKey);
        Assert.Null(gone.PageJobId);
        Assert.Null(gone.PageMediaType);
        Assert.Equal(AssistantTurnStatus.Answered, gone.Status);
        var kept = await rig.TurnAsync(recent);
        Assert.Equal(recent.PageUploadKey, kept.PageUploadKey);
        Assert.Equal("job-recent", kept.PageJobId);
    }

    [Fact]
    public async Task With_Notes_off_the_worker_runs_no_turn_but_still_deletes_week_old_pages()
    {
        await using var rig = new Rig(enabled: false);
        var ada = rig.Account("ada@example.com");
        var old = rig.Ask(ada, "Is this right?", at: Now.AddDays(-8), page: "job-old", answered: true);
        var oldKey = old.PageUploadKey!;
        var waiting = rig.Ask(ada, "And now?");
        var heartbeats = new WorkerHeartbeatTracker(rig.Clock);
        var worker = new AssistantTurnWorker(rig.Scopes, rig.Settings, rig.Clock, NullLogger<AssistantTurnWorker>.Instance, heartbeats)
        {
            FirstRunDelay = TimeSpan.Zero,
        };

        await worker.StartAsync(default);
        try
        {
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (heartbeats.GetAll().Count < 2 && DateTime.UtcNow < deadline)
                await Task.Delay(50);
        }
        finally
        {
            await worker.StopAsync(default);
        }

        Assert.False(rig.Settings.Enabled);
        var gone = await rig.TurnAsync(old);
        Assert.Null(gone.PageUploadKey);
        Assert.Null(gone.PageJobId);
        Assert.Equal([oldKey], rig.Uploads.Deleted);
        Assert.Empty(rig.Uploads.Files);
        // Off means no answers: the queued question is neither run nor (under an hour old) released.
        Assert.Equal(AssistantTurnStatus.Queued, (await rig.TurnAsync(waiting)).Status);
        Assert.Equal(0, rig.Claude.Chats);
        // Each sweep reports under its own name, and the turn loop (off) under none.
        Assert.Equal(
            [(AssistantTurnWorker.PagesHeartbeat, "Healthy"), (AssistantTurnWorker.StalledHeartbeat, "Healthy")],
            heartbeats.GetAll().Select(h => (h.WorkerName, h.Status)));
    }

    [Fact]
    public async Task Saving_a_turn_rings_the_assistant_worker()
    {
        using var h = new TestHarness(Now);
        var signals = new WorkSignals();
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>(h.Options)
            .AddInterceptors(new WorkSignalInterceptor(signals, new InMemoryJobEvents()))
            .Options);
        var user = User.Create("Ada Obi", "ada@example.com", "hash", Now);
        var conversation = AssistantConversation.Start(user.Id, null, Now);
        db.Users.Add(user);
        db.AssistantConversations.Add(conversation);
        await db.SaveChangesAsync();
        Assert.False(await signals.WaitAsync(Work.AssistantTurns, TimeSpan.FromMilliseconds(50), default));

        var turn = AssistantTurn.Queue(conversation.Id, user.Id, 0, "What is a fe?", AssistantCreditPool.Free, 2, "low", null, Now);
        db.AssistantTurns.Add(turn);
        await db.SaveChangesAsync();
        Assert.True(await signals.WaitAsync(Work.AssistantTurns, TimeSpan.FromSeconds(1), default));

        // A turn moving on is an edit: nobody is woken for that.
        turn.Start(Now);
        await db.SaveChangesAsync();
        Assert.False(await signals.WaitAsync(Work.AssistantTurns, TimeSpan.FromMilliseconds(50), default));
    }

    [Fact]
    public async Task Deleting_an_account_deletes_its_Notes_uploads()
    {
        using var h = new TestHarness(Now);
        var user = User.Create("Ada Obi", "ada@example.com", h.Hasher.Hash(Password), Now.AddDays(-30));
        var other = User.Create("Bola Ade", "bola@example.com", h.Hasher.Hash(Password), Now.AddDays(-30));
        h.Db.Users.AddRange(user, other);
        await h.Db.SaveChangesAsync();
        await h.AssistantUploads.SaveAsync(user.Id, [1, 2, 3], "image/jpeg", default);
        // A page no turn names any more (its own delete failed once) goes with the account too.
        await h.AssistantUploads.SaveAsync(user.Id, [4, 5, 6], "application/pdf", default);
        var theirs = (await h.AssistantUploads.SaveAsync(other.Id, [7, 8, 9], "image/jpeg", default)).Value;

        var closed = await new DeleteMyAccountCommandHandler(h.Db, h.Hasher, new StubGoogleTokenValidator(), new StubCurrentUser(user.Id), h.Clock)
            .Handle(new DeleteMyAccountCommand(Password, null), default);

        Assert.True(closed.IsSuccess);
        Assert.Empty(h.AssistantUploads.SweptAccounts); // closed, kept for the grace period
        await ClosedAccounts.EraseAfterGraceAsync(h);
        Assert.Equal([user.Id], h.AssistantUploads.SweptAccounts);
        Assert.Equal([theirs], h.AssistantUploads.Files.Keys);
    }

    [Fact]
    public async Task Deleting_a_turn_deletes_the_page_it_carried()
    {
        using var h = new TestHarness(Now);
        var user = User.Create("Ada Obi", "ada@example.com", "hash", Now);
        var conversation = AssistantConversation.Start(user.Id, null, Now);
        h.Db.Users.Add(user);
        h.Db.AssistantConversations.Add(conversation);
        var key = (await h.AssistantUploads.SaveAsync(user.Id, [1, 2, 3], "image/jpeg", default)).Value;
        var withPage = AssistantTurn.Queue(conversation.Id, user.Id, 0, "Is this right?", AssistantCreditPool.Free, 4, "medium", null, Now);
        withPage.AttachPage("job-1", key, "image/jpeg");
        var plain = AssistantTurn.Queue(conversation.Id, user.Id, 1, "Thanks.", AssistantCreditPool.Free, 2, "low", null, Now);
        h.Db.AssistantTurns.AddRange(withPage, plain);
        await h.Db.SaveChangesAsync();

        h.Db.AssistantTurns.RemoveRange(withPage, plain);
        await h.Db.SaveChangesAsync();

        Assert.Equal([key], h.AssistantUploads.Deleted);
        Assert.Empty(h.AssistantUploads.Files);
        Assert.Empty(h.AssistantUploads.SweptAccounts);
    }

    [Fact]
    public async Task Notes_is_registered_with_a_page_store_that_keeps_nothing_until_R2_is_set_up()
    {
        static IServiceProvider Build(Dictionary<string, string?> values)
            => new ServiceCollection()
                .AddLogging()
                .AddSingleton<IDateTimeProvider>(new FixedClock(Now))
                .AddAssistant(new ConfigurationBuilder().AddInMemoryCollection(values).Build())
                .BuildServiceProvider();

        var local = Build([]);
        var r2 = Build(new()
        {
            ["R2:UseR2"] = "true", ["R2:AccountId"] = "account", ["R2:AccessKeyId"] = "key-id",
            ["R2:SecretAccessKey"] = "secret", ["R2:BucketName"] = "media", ["R2:PublicBaseUrl"] = "https://media.example",
        });

        Assert.False(local.GetRequiredService<AssistantSettings>().Enabled);
        Assert.IsType<AssistantTurnWorker>(Assert.Single(local.GetServices<IHostedService>()));
        var nowhere = local.GetRequiredService<IAssistantUploads>();
        Assert.IsType<LoggingAssistantUploads>(nowhere);
        Assert.Equal(ProviderErrors.Unavailable, (await nowhere.SaveAsync(Guid.NewGuid(), [1], "image/jpeg", default)).Error);
        Assert.IsType<R2AssistantUploads>(r2.GetRequiredService<IAssistantUploads>());
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int seen;
        while ((seen = Volatile.Read(ref target)) < value && Interlocked.CompareExchange(ref target, value, seen) != seen)
        {
        }
    }

    private static Result<ClaudeReply> Answer(string text)
    {
        var json = new JsonObject
        {
            ["answer"] = text,
            ["bars"] = new JsonArray(),
            ["pictures"] = new JsonArray(),
            ["proposals"] = new JsonArray(),
            ["sources"] = new JsonArray(),
            ["followUps"] = new JsonArray(),
        }.ToJsonString();
        return new ClaudeReply("end_turn", new JsonArray(new JsonObject { ["type"] = "text", ["text"] = json }), new ClaudeUsage(100, 20, 0, 0));
    }

    /// <summary>
    /// The worker's world: Notes registered as production registers it (<see cref="AssistantDependencyInjection.AddAssistant"/>),
    /// with Claude, the event stream, Wikipedia and the page store as fakes, over a shared in-memory database that each scope
    /// opens a connection of its own to.
    /// </summary>
    private sealed class Rig : IAsyncDisposable
    {
        private readonly string _database = $"Data Source=notes-worker-{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
        private readonly SqliteConnection _keeper;
        private readonly ServiceProvider _services;
        private readonly Dictionary<Guid, Guid> _conversations = [];

        public Rig(bool enabled = true, IInterceptor[]? interceptors = null)
        {
            _keeper = new SqliteConnection(_database);
            _keeper.Open();
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["Assistant:Enabled"] = enabled ? "true" : "false" })
                .Build();
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddDbContext<ApplicationDbContext>(o => o.UseSqlite(_database).AddInterceptors(interceptors ?? []));
            services.AddScoped<IApplicationDbContext>(sp => sp.GetRequiredService<ApplicationDbContext>());
            services.AddAssistant(configuration);
            services.AddSingleton<IDateTimeProvider>(Clock);
            services.AddSingleton<IClaude>(Claude);
            services.AddSingleton<IJobEvents>(Events);
            services.AddSingleton<IReference>(new NoReference());
            services.AddSingleton<IAssistantUploads>(Uploads);
            _services = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
            Settings = _services.GetRequiredService<AssistantSettings>();
            using var db = Db();
            db.Database.EnsureCreated();
        }

        public FixedClock Clock { get; } = new(Now);
        public RigClaude Claude { get; } = new();
        public RigEvents Events { get; } = new();
        public RecordingAssistantUploads Uploads { get; } = new();
        public AssistantSettings Settings { get; }
        public IServiceScopeFactory Scopes => _services.GetRequiredService<IServiceScopeFactory>();

        /// <summary>A context of the test's own on the same database.</summary>
        public ApplicationDbContext Db() => new(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(_database).Options);

        /// <summary>A free account with one conversation.</summary>
        public User Account(string email)
        {
            using var db = Db();
            var user = User.Create("Ada Obi", email, "hash", Now.AddDays(-30));
            var conversation = AssistantConversation.Start(user.Id, null, Now.AddHours(-2));
            db.Users.Add(user);
            db.AssistantConversations.Add(conversation);
            db.SaveChanges();
            _conversations[user.Id] = conversation.Id;
            return user;
        }

        public Guid ConversationOf(User user) => _conversations[user.Id];

        /// <summary>A turn in the account's conversation, queued at <paramref name="at"/> (now); started, answered or with a page as asked.</summary>
        public AssistantTurn Ask(User user, string text, DateTime? at = null, DateTime? startedAt = null, string? page = null, bool answered = false)
        {
            using var db = Db();
            var conversation = _conversations[user.Id];
            var index = db.AssistantTurns.Count(t => t.ConversationId == conversation);
            var queued = at ?? Now;
            var turn = AssistantTurn.Queue(conversation, user.Id, index, text, AssistantCreditPool.Free,
                AssistantCredits.HoldFor(page is not null, Settings), AssistantTurnRunner.EffortFor(page is not null), null, queued);
            if (page is not null)
                turn.AttachPage(page, Uploads.SaveAsync(user.Id, [1, 2, 3], "image/jpeg", default).Result.Value, "image/jpeg");
            if (startedAt is { } started)
            {
                turn.Start(started);
                turn.SetStage("Reading the page…");
            }
            if (answered)
            {
                turn.Start(queued);
                turn.Answer("""{"answer":"Yes.","bars":[],"pictures":[],"proposals":[],"sources":[],"followUps":[]}""", 1, queued);
            }
            db.AssistantTurns.Add(turn);
            db.SaveChanges();
            return turn;
        }

        public async Task<AssistantTurn> TurnAsync(AssistantTurn turn)
        {
            await using var db = Db();
            return await db.AssistantTurns.AsNoTracking().SingleAsync(t => t.Id == turn.Id);
        }

        /// <summary>The account's free credits used: what answered turns were charged and what queued or running ones hold.</summary>
        public async Task<int> UsedAsync(User user)
        {
            await using var db = Db();
            return (await AssistantCredits.ReadAsync(db, Clock, Settings, user.Id, null, default)).AllowanceUsed;
        }

        public async ValueTask DisposeAsync()
        {
            await _services.DisposeAsync();
            _keeper.Dispose();
        }
    }

    /// <summary>Claude answering each chat by the question it is about (the newest message's last text).</summary>
    private sealed class RigClaude : IClaude
    {
        public Func<string, Task<Result<ClaudeReply>>> OnChat { get; set; } = _ => Task.FromResult(Answer("Here it is."));

        private int _chats;

        public bool Ready => true;

        /// <summary>How many chats it was sent.</summary>
        public int Chats => Volatile.Read(ref _chats);

        /// <summary>The token the newest chat was sent with (the turn's: its deadline and the shutdown).</summary>
        public CancellationToken Token { get; private set; }

        public Task<Result<string>> AskAsync(ClaudeAsk ask, CancellationToken ct) => throw new NotSupportedException();

        public Task<Result<ClaudeReply>> ChatAsync(ClaudeChat chat, CancellationToken ct)
        {
            Interlocked.Increment(ref _chats);
            Token = ct;
            return OnChat((string)chat.Messages[^1]!["content"]!.AsArray()[^1]!["text"]!);
        }
    }

    /// <summary>The live event stream, broken for one key when a test says so, as a bug in it would be.</summary>
    private sealed class RigEvents : IJobEvents
    {
        private readonly InMemoryJobEvents _inner = new();

        public string? Broken { get; set; }

        public JobWatch? Watch(string jobId, string watcher, bool away = false) => _inner.Watch(jobId, watcher, away);

        public bool IsWatched(string jobId) => _inner.IsWatched(jobId);

        public int Publish(string jobId, JobEvent jobEvent)
            => jobId == Broken ? throw new InvalidOperationException("The event stream broke.") : _inner.Publish(jobId, jobEvent);
    }

    /// <summary>The providers whose breakers are open.</summary>
    private sealed class Down(params string[] providers) : IProviderHealth
    {
        public bool IsUnavailable(string provider) => providers.Contains(provider);
    }

    /// <summary>The database refusing a save that answers a turn, as a conflict on another row in that save would.</summary>
    private sealed class ConflictOnAnswer : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context!.ChangeTracker.Entries<AssistantTurn>()
                .Any(e => e.State == EntityState.Modified && e.Entity.Status == AssistantTurnStatus.Answered))
                throw new DbUpdateConcurrencyException("Another row in the save changed underneath it.");
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    /// <summary>Wikipedia and Commons, unreachable: none of these turns looks anything up.</summary>
    private sealed class NoReference : IReference
    {
        public Task<Result<IReadOnlyList<WikiHit>>> SearchAsync(string query, CancellationToken ct)
            => Task.FromResult(Result.Failure<IReadOnlyList<WikiHit>>(AiErrors.Busy));

        public Task<Result<WikiPage>> PageAsync(string title, CancellationToken ct)
            => Task.FromResult(Result.Failure<WikiPage>(AiErrors.Busy));

        public Task<Result<IReadOnlyList<Picture>>> PicturesAsync(string subject, CancellationToken ct)
            => Task.FromResult(Result.Failure<IReadOnlyList<Picture>>(AiErrors.Busy));
    }
}
