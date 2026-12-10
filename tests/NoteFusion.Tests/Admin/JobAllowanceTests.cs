using NoteFusion.Application.Activity.Queries;
using NoteFusion.Application.Admin;
using NoteFusion.Application.Admin.Queries;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Core.Solfa;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Admin;

/// <summary>
/// The console's label for what paid for each transcription on an account (<see cref="JobAllowance"/>): the month's
/// free take, a locked one, one unlocked with a credit, or under the old rules a trial, a week's free one or a bought one.
/// </summary>
public class JobAllowanceTests
{
    private static readonly DateTime Now = new(2026, 12, 10, 9, 0, 0, DateTimeKind.Utc);

    private static JobAllowance.Facts F(
        SongAccess access = SongAccess.Legacy, bool wasPro = false, bool trial = false, bool bought = false,
        TranscriptionJobKind kind = TranscriptionJobKind.Upload, bool written = false, bool songTrim = false,
        bool charged = false, bool songCredit = false, bool waived = false, bool creditUnlocked = false,
        bool settled = true, bool result = true)
        => new(access, wasPro, trial, bought, kind, written, songTrim, charged, songCredit, waived, creditUnlocked, settled, result);

    [Fact]
    public void Pay_per_song_takes_say_free_locked_or_unlocked()
    {
        Assert.Equal(JobAllowance.FreeTake, JobAllowance.Of(F(SongAccess.FreePart, charged: true)));
        Assert.Equal(JobAllowance.FreeTake, JobAllowance.Of(F(SongAccess.FreePart, settled: false, result: false)));
        Assert.Equal(JobAllowance.NotCounted, JobAllowance.Of(F(SongAccess.FreePart, result: false)));
        Assert.Equal(JobAllowance.FreeTakeUnlocked, JobAllowance.Of(F(SongAccess.FreePart, charged: true, creditUnlocked: true)));

        Assert.Equal(JobAllowance.Locked, JobAllowance.Of(F(SongAccess.Locked)));
        Assert.Equal(JobAllowance.Locked, JobAllowance.Of(F(SongAccess.Locked, settled: false, result: false)));
        Assert.Equal(JobAllowance.NotCounted, JobAllowance.Of(F(SongAccess.Locked, result: false)));
        Assert.Equal(JobAllowance.Unlocked, JobAllowance.Of(F(SongAccess.Locked, creditUnlocked: true)));

        // A read under the floor is shown whole and free, and a paid unlock of one hands its credit back.
        Assert.Equal(JobAllowance.Rough, JobAllowance.Of(F(SongAccess.Locked, waived: true, creditUnlocked: true)));
        Assert.Equal(JobAllowance.Rough, JobAllowance.Of(F(SongAccess.FreePart, waived: true)));

        Assert.Equal(JobAllowance.Pro, JobAllowance.Of(F(SongAccess.Whole, wasPro: true)));
        Assert.Equal(JobAllowance.Whole, JobAllowance.Of(F(SongAccess.Whole)));
    }

    [Fact]
    public void Old_rules_say_trial_weekly_bought_or_preview()
    {
        Assert.Equal(JobAllowance.Pro, JobAllowance.Of(F(wasPro: true, songCredit: true)));
        Assert.Equal(JobAllowance.Trial, JobAllowance.Of(F(trial: true, charged: true)));
        Assert.Equal(JobAllowance.Bought, JobAllowance.Of(F(bought: true, charged: true)));
        Assert.Equal(JobAllowance.WeeklyFree, JobAllowance.Of(F(charged: true)));
        Assert.Equal(JobAllowance.LinkPreview, JobAllowance.Of(F(kind: TranscriptionJobKind.Link, songCredit: true)));
        Assert.Equal(JobAllowance.LowAccuracy, JobAllowance.Of(F(trial: true, waived: true)));

        // Failed, lost, or answered with the store's preview: nothing was spent.
        Assert.Equal(JobAllowance.NotCounted, JobAllowance.Of(F(trial: true, result: false)));
        Assert.Equal(JobAllowance.NotCounted, JobAllowance.Of(F(kind: TranscriptionJobKind.Link)));
        Assert.Equal(JobAllowance.NotCounted, JobAllowance.Of(F()));
    }

    [Fact]
    public void A_written_song_and_a_songs_trim_are_their_own()
    {
        Assert.Equal(JobAllowance.WrittenSong, JobAllowance.Of(F(SongAccess.Whole, written: true)));
        Assert.Equal(JobAllowance.SongTrim, JobAllowance.Of(F(SongAccess.Locked, songTrim: true)));
    }

    [Fact]
    public async Task The_account_page_and_the_log_carry_each_jobs_label()
    {
        using var h = new TestHarness(Now);
        var user = User.Create("Ada Obi", "ada@example.com", "hash", Now.AddDays(-3));
        h.Db.Users.Add(user);

        var free = TranscriptionJob.Record("job-free", user.Id, Now.AddHours(-3), "phone-a");
        free.StampAccess(SongAccess.FreePart);
        free.Settle("{}", Now.AddHours(-3));
        free.ConsumeTrial(Now.AddHours(-3));
        var locked = TranscriptionJob.Record("job-locked", user.Id, Now.AddHours(-2), "phone-a");
        locked.StampAccess(SongAccess.Locked);
        locked.Settle("{}", Now.AddHours(-2));
        h.Db.TranscriptionJobs.AddRange(free, locked);

        var request = new TranscriptionLog.Request(TranscriptionLog.AccountOrigin, user.Id, "phone-a", "app", "upload", "melody");
        h.Db.TranscriptionLogs.AddRange(
            TranscriptionLog.Accept("job-free", request, Now.AddHours(-3)),
            TranscriptionLog.Accept("job-locked", request, Now.AddHours(-2)),
            TranscriptionLog.Refuse(request, "Too many today", Now.AddHours(-1)));
        h.Db.Transcriptions.Add(new Transcription(
            user.Id, "Kept", KeyParser.Parse("C major").Value, 100, "4/4", "<x/>", [], 0.9, "job-free"));
        await h.Db.SaveChangesAsync();

        var log = (await new GetTranscriptionLogQueryHandler(h.Db).Handle(new GetTranscriptionLogQuery(UserId: user.Id), default)).Value;
        Assert.Equal(
            [null, JobAllowance.Locked, JobAllowance.FreeTake],
            log.Page.Items.Select(r => r.Allowance).ToArray());

        var account = (await new GetUserAccountQueryHandler(h.Db, h.Clock).Handle(new GetUserAccountQuery(user.Id), default)).Value;
        Assert.Equal(JobAllowance.FreeTake, Assert.Single(account.RecentTranscriptions).Allowance);
    }
}
