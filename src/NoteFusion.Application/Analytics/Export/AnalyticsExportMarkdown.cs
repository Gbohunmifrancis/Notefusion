using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using NoteFusion.Application.Analytics.Dtos;

namespace NoteFusion.Application.Analytics.Export;

/// <summary>
/// The export's Markdown writer: a short line, a two-column table of facts, or a table of rows capped at a count with
/// "N more not shown". Every cell goes through <see cref="Cell"/>, so a pipe or a line break in a label cannot break a
/// table, and a long label is cut.
/// </summary>
internal sealed class ExportMarkdown
{
    /// <summary>The longest a cell may be; a page path or a search past it is cut with an ellipsis.</summary>
    public const int MaxCell = 120;

    private readonly StringBuilder _text = new();

    public ExportMarkdown Line(string text = "")
    {
        _text.Append(text).Append('\n');
        return this;
    }

    /// <summary>A heading inside a section (level 3), with the blank lines Markdown wants around it.</summary>
    public ExportMarkdown Sub(string title) => Line().Line($"### {title}").Line();

    /// <summary>Measure and value, one row each: the section's headline figures.</summary>
    public ExportMarkdown Facts(params (string Label, string Value)[] facts)
        => Table(["Measure", "Value"], facts.Select(f => new[] { f.Label, f.Value }), facts.Length);

    /// <summary>
    /// A table of <paramref name="rows"/>, at most <paramref name="max"/> of them; the rest are counted under it. An empty
    /// list says "None in this window." instead of an empty table.
    /// </summary>
    public ExportMarkdown Table(IReadOnlyList<string> headers, IEnumerable<IReadOnlyList<string>> rows, int max = 25)
    {
        var all = rows.ToList();
        if (all.Count == 0)
            return Line("None in this window.");

        _text.Append("| ").Append(string.Join(" | ", headers.Select(Cell))).Append(" |\n");
        _text.Append('|').Append(string.Concat(headers.Select(_ => "---|"))).Append('\n');
        foreach (var row in all.Take(max))
            _text.Append("| ").Append(string.Join(" | ", row.Select(Cell))).Append(" |\n");
        if (all.Count > max)
            Line().Line($"{all.Count - max} more not shown.");
        return this;
    }

    /// <summary>A count list (label and count) as a two-column table, most first as the query gave it.</summary>
    public ExportMarkdown Counts(string labelHeader, IEnumerable<CategoryCountDto> counts, int max = 25)
        => Table([labelHeader, "Count"], counts.Select(c => new[] { c.Label, Fmt.N(c.Count) }), max);

    public override string ToString() => _text.ToString();

    private static string Cell(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return "–";
        var flat = value.Replace("\r", " ").Replace("\n", " ").Replace("|", "\\|").Trim();
        return flat.Length <= MaxCell ? flat : flat[..(MaxCell - 1)] + "…";
    }
}

/// <summary>How the export writes numbers: invariant culture, thousands separated, rates as percentages.</summary>
internal static class Fmt
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static string N(int value) => value.ToString("N0", Inv);

    public static string N(long value) => value.ToString("N0", Inv);

    /// <summary>A number with up to <paramref name="digits"/> decimals, or "–" when there is none.</summary>
    public static string D(double? value, int digits = 1) => value is { } v && double.IsFinite(v) ? Math.Round(v, digits).ToString("0.##########", Inv) : "–";

    /// <summary>A 0–1 rate as a percentage with one decimal, or "–" when it is undefined.</summary>
    public static string Pct(double? rate) => rate is { } r && double.IsFinite(r) ? (r * 100).ToString("0.0", Inv) + "%" : "–";

    /// <summary>A share of a whole as a percentage, or "–" when the whole is zero.</summary>
    public static string Share(int part, int whole) => whole == 0 ? "–" : Pct(part / (double)whole);

    /// <summary>"12 (previous 9, +33.3%)": the window's count against the one before.</summary>
    public static string Change(int now, int previous)
    {
        var change = previous == 0 ? "" : $", {(now >= previous ? "+" : "−")}{Math.Abs((now - previous) * 100.0 / previous).ToString("0.0", Inv)}%";
        return $"{N(now)} (previous {N(previous)}{change})";
    }

    /// <summary>"12.3% (previous 10.1%)" for rates, "–" parts when undefined.</summary>
    public static string PctChange(double? now, double? previous) => $"{Pct(now)} (previous {Pct(previous)})";

    public static string Date(DateOnly date) => date.ToString("yyyy-MM-dd", Inv);

    public static string Date(DateTime date) => date.ToString("yyyy-MM-dd", Inv);

    /// <summary>An amount in minor units as "NGN 75,000.00"; currencies are never added together.</summary>
    public static string Money(CurrencyAmountDto amount) => $"{amount.Currency} {(amount.AmountMinor / 100m).ToString("N2", Inv)}";

    public static string Money(IEnumerable<CurrencyAmountDto> amounts)
    {
        var parts = amounts.Select(Money).ToList();
        return parts.Count == 0 ? "none" : string.Join("; ", parts);
    }

    public static string YesNo(bool value) => value ? "yes" : "no";
}

/// <summary>
/// The safety net under the export's allowlist: every section is built from chosen aggregate fields, and this masks
/// anything that still looks like an email address, an account id (a GUID) or a long random token (a share link's) in
/// case one rode in on a label.
/// </summary>
public static partial class AnalyticsExportScrub
{
    public const string EmailMask = "[email removed]";
    public const string IdMask = "[id removed]";
    public const string TokenMask = "[token removed]";

    [GeneratedRegex(@"[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}", RegexOptions.CultureInvariant)]
    private static partial Regex Email();

    [GeneratedRegex(@"\b[0-9a-fA-F]{8}-?[0-9a-fA-F]{4}-?[0-9a-fA-F]{4}-?[0-9a-fA-F]{4}-?[0-9a-fA-F]{12}\b", RegexOptions.CultureInvariant)]
    private static partial Regex Guid();

    /// <summary>A run of 24+ letters, digits or '_' holding both a digit and a letter: a token or key, never a hyphenated slug.</summary>
    [GeneratedRegex(@"(?<![A-Za-z0-9_])(?=[A-Za-z0-9_]*[0-9])(?=[A-Za-z0-9_]*[A-Za-z])[A-Za-z0-9_]{24,}(?![A-Za-z0-9_])", RegexOptions.CultureInvariant)]
    private static partial Regex Token();

    public static string Scrub(string text)
    {
        text = Email().Replace(text, EmailMask);
        text = Guid().Replace(text, IdMask);
        return Token().Replace(text, TokenMask);
    }
}
