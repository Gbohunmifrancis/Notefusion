using NoteFusion.Core.Seedwork;

namespace NoteFusion.Core.Entities;

/// <summary>
/// One run of Live Tonic Solfa (Pro, the web app's live view): the microphone read in the member's browser, metered here.
/// A session is given its seconds when it starts (at most a session's length and what is left of the day) and counts on
/// the server's clock, from its start to its latest beat, never past what it was given; the day's use is the sum of its
/// sessions on the member's local day. Starting one ends any other of the account's, so two tabs cannot run at once.
/// Nothing of the sound is stored: only the times. Gone with the account.
/// </summary>
public class LiveSolfaSession : BaseEntity
{
    private LiveSolfaSession() { } // EF Core

    public Guid UserId { get; private set; }

    /// <summary>The member's calendar day the session started on, in their time zone: the day its seconds count against.</summary>
    public DateOnly LocalDate { get; private set; }

    public DateTime StartedAtUtc { get; private set; }

    /// <summary>The seconds this session may run: a session's length, or less when the day has less left.</summary>
    public int AllowedSeconds { get; private set; }

    /// <summary>Seconds used: from the start to the latest beat, at most <see cref="AllowedSeconds"/>.</summary>
    public int Seconds { get; private set; }

    public DateTime LastBeatAtUtc { get; private set; }

    /// <summary>When it ended: stopped, run out, or replaced by a newer session. Null while it runs.</summary>
    public DateTime? EndedAtUtc { get; private set; }

    public bool Running => EndedAtUtc is null;

    public bool RunOut => Seconds >= AllowedSeconds;

    public static LiveSolfaSession Start(Guid userId, DateOnly localDate, int allowedSeconds, DateTime utcNow)
    {
        if (allowedSeconds <= 0)
            throw new ArgumentOutOfRangeException(nameof(allowedSeconds), "A session needs seconds to run.");
        return new LiveSolfaSession
        {
            UserId = userId,
            LocalDate = localDate,
            StartedAtUtc = utcNow,
            LastBeatAtUtc = utcNow,
            AllowedSeconds = allowedSeconds,
        };
    }

    /// <summary>Counts the time to <paramref name="utcNow"/>, on the server's clock; a session that has ended counts no more.</summary>
    public void Beat(DateTime utcNow)
    {
        if (!Running || utcNow <= LastBeatAtUtc)
            return;
        LastBeatAtUtc = utcNow;
        var elapsed = (int)Math.Ceiling((utcNow - StartedAtUtc).TotalSeconds);
        Seconds = Math.Min(AllowedSeconds, Math.Max(Seconds, elapsed));
        if (RunOut)
            EndedAtUtc = utcNow;
    }

    public void End(DateTime utcNow)
    {
        if (!Running)
            return;
        Beat(utcNow);
        EndedAtUtc ??= utcNow;
    }
}
