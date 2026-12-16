namespace NoteFusion.Core.Notation;

/// <summary>
/// "Move the bar line": where bar 1 starts is not stored apart from the notes. As the worker writes a pickup (its
/// <c>pickup_beats</c>, already in every <c>start_beat</c>), a sheet's bar lines fall at beat 0, one bar, two bars…, and
/// the first note sits somewhere in [0, one bar): at 0 the tune starts on bar 1, later it starts with a pickup. Moving the
/// bar line is moving every note (melody, parts, chords) by one and the same number of beats, its pitches, lengths and
/// order untouched, and the recording's beat clock with them so the backing stays in step. The clients make the move
/// (<c>web-site/assets/bar-line.js</c> ↔ <c>mobile/src/lib/barLine.ts</c>, the same tests) and send it; this checks it and
/// moves the clock the same way.
/// </summary>
public static class BarLine
{
    /// <summary>The finest move there is: a sixteenth, a quarter of a beat (every bar is a whole number of them).</summary>
    public const double Grain = 0.25;

    /// <summary>The furthest a move may go either way, in beats.</summary>
    public const double MaxMove = 96;

    private const double Eps = 1e-6;

    /// <summary>Quarter-note beats in a bar of <paramref name="timeSignature"/> ("6/8" is three, "12/8" six); 4 if unreadable.</summary>
    public static double BeatsPerBar(string? timeSignature)
    {
        var parts = (timeSignature ?? "4/4").Split('/');
        return parts.Length == 2 && int.TryParse(parts[0], out var n) && int.TryParse(parts[1], out var d) && n > 0 && d > 0
            ? n * 4.0 / d
            : 4;
    }

    /// <summary>
    /// True when moving every note <paramref name="move"/> beats is a move the clients make: a whole number of sixteenths,
    /// within <see cref="MaxMove"/>, that leaves the first note inside the first bar of <paramref name="timeSignature"/>
    /// (no empty bar before the tune, no note before beat 0).
    /// </summary>
    public static bool IsMove(IEnumerable<double> starts, string timeSignature, double move)
    {
        if (!double.IsFinite(move) || Math.Abs(move) > MaxMove)
            return false;
        if (Math.Abs(move / Grain - Math.Round(move / Grain)) > Eps)
            return false;
        var list = starts.ToList();
        if (list.Count == 0)
            return move == 0;
        var first = list.Min() + move;
        return first > -Eps && first < BeatsPerBar(timeSignature) - Eps;
    }

    /// <summary>A beat moved, rounded off the float dust (a millionth) so the notes stay on their grid.</summary>
    public static double Shift(double beat, double move) => Math.Round((beat + move) * 1e6) / 1e6;

    /// <summary>
    /// The recording's clock for notes moved <paramref name="move"/> beats: notation beat j now is what beat j − move
    /// was. With beat times (entry i the audio time of beat i, the clients' backing clock) they are read again on the
    /// same mapping, interpolated between entries and carried on with the first or last interval beyond them, and as many
    /// as the notes need; without, beat 0 moves by the tempo's beats.
    /// </summary>
    public static (double? Origin, List<double>? Times) MoveClock(double? origin, IReadOnlyList<double>? times, double tempo, double move)
    {
        if (move == 0)
            return (origin, times is null ? null : [.. times]);
        var spb = 60.0 / (double.IsFinite(tempo) && tempo > 0 ? tempo : 120);
        if (times is not { Count: >= 2 } t || !Increasing(t))
            return (origin is { } o ? Round(o - move * spb) : null, times is null ? null : [.. times]);
        double TimeOf(double beat)
        {
            var last = t.Count - 1;
            if (beat <= 0) return t[0] + beat * (t[1] - t[0]);
            if (beat >= last) return t[last] + (beat - last) * (t[last] - t[last - 1]);
            var i = (int)Math.Floor(beat);
            return t[i] + (beat - i) * (t[i + 1] - t[i]);
        }
        var count = Math.Max(2, (int)Math.Ceiling(t.Count - 1 + move - Eps) + 1);
        var moved = Enumerable.Range(0, count).Select(j => Round(TimeOf(j - move))).ToList();
        return (moved[0], moved);
    }

    private static bool Increasing(IReadOnlyList<double> t)
    {
        for (var i = 0; i < t.Count; i++)
            if (!double.IsFinite(t[i]) || (i > 0 && !(t[i] > t[i - 1])))
                return false;
        return true;
    }

    private static double Round(double seconds) => Math.Round(seconds * 1e6) / 1e6;
}
