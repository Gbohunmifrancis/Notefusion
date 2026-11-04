using NoteFusion.Application.Common;
using NoteFusion.Core.Entities;

namespace NoteFusion.Tests.Support;

/// <summary>
/// For tests about what comes after the trial (the free week, bought transcriptions, the link preview): an account
/// whose trial (<see cref="FreeTrial"/>) is already spent, two months ago, so it touches no week or address window.
/// </summary>
public static class TrialFixtures
{
    /// <summary>
    /// Records the account's <see cref="FreeTrial.Transcriptions"/> trial transcriptions as spent, on
    /// <paramref name="device"/> (the account's own phone, <see cref="StubDeviceFingerprint.OwnPhone"/>, when none is named).
    /// </summary>
    public static void SpendTrial(TestHarness h, Guid userId, string? device = null)
    {
        var at = h.Clock.UtcNow.AddDays(-60);
        for (var i = 0; i < FreeTrial.Transcriptions; i++)
        {
            var job = TranscriptionJob.Record($"trial-{userId:N}-{i}", userId, at, device ?? StubDeviceFingerprint.OwnPhone(userId));
            job.StartTrial(null);
            job.ConsumeTrial(at.AddMinutes(1));
            h.Db.TranscriptionJobs.Add(job);
        }
        h.Db.SaveChanges();
    }
}
