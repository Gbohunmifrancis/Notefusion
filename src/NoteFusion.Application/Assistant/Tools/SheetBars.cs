using System.Globalization;

namespace NoteFusion.Application.Assistant.Tools;

/// <summary>
/// Bars numbered exactly as the web's "Fix a note" numbers them (<c>beatsPerBar</c> and <c>barCounter</c> in
/// <c>web-site/assets/sheet-edit.js</c>, pinned by <c>web-site/tests/fixtures/bar-numbers.json</c>): a first bar the
/// tune enters part-way through is the pickup, bar 0, and bar 1 is the first full one, as a hymn book counts.
/// </summary>
public static class SheetBars
{
    /// <summary>Beats in a bar: numerator × 4 / denominator; 4 when the signature is empty or unreadable.</summary>
    public static double BeatsPerBar(string? timeSignature)
    {
        var parts = (string.IsNullOrEmpty(timeSignature) ? "4/4" : timeSignature).Split('/');
        var top = Number(parts[0]);
        var bottom = parts.Length > 1 ? Number(parts[1]) : 0;
        return top != 0 && bottom != 0 ? top * 4 / bottom : 4;
    }

    /// <summary>The bar number of a note starting at a beat, given every note's start beat.</summary>
    public static Func<double, int> Counter(IReadOnlyList<double> startBeats, double perBar)
    {
        var first = startBeats.Count == 0 ? 0 : startBeats.Min();
        var baseBar = Math.Floor(first / perBar + 1e-9);
        var pickup = first - baseBar * perBar > 1e-9;
        return start => (int)(Math.Floor(start / perBar + 1e-9) - baseBar + (pickup ? 0 : 1));
    }

    // JavaScript's Number(): blanks and junk are 0 (or NaN), which the caller treats alike.
    private static double Number(string text)
        => double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) ? n : 0;
}
