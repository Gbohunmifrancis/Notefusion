using NoteFusion.Core.Enums;

namespace NoteFusion.Application.Admin.Advisor;

/// <summary>One thing that moved a score, and by how much (log-odds), shown so a score is never a black box.</summary>
public sealed record ScoreDriver(string Label, double Weight);

/// <summary>
/// The Advisor's scores, worked out in code from <see cref="PersonFacts"/> (never by Claude, which only explains and
/// writes): how likely a person without a membership is to pay within 30 days, and how likely a member is to buy again
/// when their period ends (nothing renews by itself, Google Play aside). Each is a weighted sum of plain signals in
/// log-odds; <see cref="AdvisorCalibration"/> then turns it into a chance from what happened to the people it scored a
/// month back.
/// </summary>
public static class AdvisorScoring
{
    /// <summary>A member's period this close is a decision coming.</summary>
    public const int EndingSoonDays = 14;

    /// <summary>The renewal rate assumed before enough periods have ended to measure one.</summary>
    public const double DefaultRenewalRate = 0.35;

    /// <summary>Google Play renews by itself until the member cancels.</summary>
    public const double GooglePlayRenewal = 0.9;

    public static double Sigmoid(double x) => 1 / (1 + Math.Exp(-x));

    public static double Logit(double p)
    {
        var q = Math.Clamp(p, 0.01, 0.99);
        return Math.Log(q / (1 - q));
    }

    /// <summary>Where the account stands, one word the page and Claude both use.</summary>
    public static string Stage(PersonFacts f, DateTime asOf)
    {
        if (f.IsMember(asOf))
            return f.DaysToEnd(asOf) <= EndingSoonDays ? "member_ending" : "member";
        if (f.Membership is { } m && (asOf - m.EndsUtc).TotalDays <= 60)
            return "lapsed";
        if (f.DaysSinceUnpaidCheckout is <= 14)
            return "checkout_left";
        if (f.ReachedFreeLimit30)
            return "at_limit";
        if (f.DaysSinceSignup <= 7)
            return "new";
        return f.ActiveDays14 > 0 ? "active_free" : "quiet";
    }

    /// <summary>The log-odds that someone without a running membership pays for anything within 30 days, and why.</summary>
    public static (double Logit, IReadOnlyList<ScoreDriver> Drivers) Pay(PersonFacts f)
    {
        var d = new List<ScoreDriver>();
        if (f.DaysSinceUnpaidCheckout is { } c)
            d.Add(new(c <= 3 ? "Opened a checkout in the last 3 days" : c <= 14 ? "Opened a checkout in the last 2 weeks" : "Opened a checkout this month",
                c <= 3 ? 2.4 : c <= 14 ? 1.6 : 0.8));
        if (f.ReachedFreeLimit30)
            d.Add(new("Used up a free week this month", 1.3));
        if (f.Payments > 0)
            d.Add(new("Has paid before", 1.0));
        if (f.ActiveDays14 > 0)
            d.Add(new($"Active {f.ActiveDays14} of the last 14 days", 0.18 * Math.Min(f.ActiveDays14, 10)));
        else
            d.Add(new("Not seen in the last 14 days", -1.0));
        if (f.Finished30 > 0)
            d.Add(new($"{f.Finished30} transcription{(f.Finished30 == 1 ? "" : "s")} this month", 0.08 * Math.Min(f.Finished30, 12)));
        if (f.KeptSheets >= 3)
            d.Add(new("Keeps sheets in the library", 0.3));
        if (f.Practice14 >= 3)
            d.Add(new("Practises", 0.4));
        if (f.FromMetaAd)
            d.Add(new("Came from an ad", 0.2));
        if (f.Failed30 >= 2 && f.Failed30 * 2 >= f.Jobs30)
            d.Add(new("Most transcriptions failed", -0.6));
        if (f.OffVerdicts30 > 0 && f.SpotOnVerdicts30 == 0)
            d.Add(new("Called results off or close", -0.3));
        if (f.ExitReasons.Contains(CheckoutExitReason.TooExpensive))
            d.Add(new("Said it costs too much", -0.3));
        if (f.ExitReasons.Contains(CheckoutExitReason.JustLooking))
            d.Add(new("Said they were just looking", -0.4));
        if (f.ExitReasons.Any(r => r is CheckoutExitReason.Currency or CheckoutExitReason.CardDeclined or CheckoutExitReason.Slow))
            d.Add(new("Wanted to pay but the payment got in the way", 0.3));
        return (-4.2 + d.Sum(x => x.Weight), d);
    }

    /// <summary>
    /// The log-odds that a member buys again when the period ends (Google Play's own renewal aside, which is
    /// <see cref="GooglePlayRenewal"/> until cancelled), from the measured <paramref name="baseRate"/>.
    /// </summary>
    public static (double Logit, IReadOnlyList<ScoreDriver> Drivers) Renew(PersonFacts f, double baseRate)
    {
        var d = new List<ScoreDriver>();
        if (f.Membership is { ViaGooglePlay: true, Canceled: false })
        {
            d.Add(new("Google Play renews it by itself", 0));
            return (Logit(GooglePlayRenewal), d);
        }
        if (f.Membership is { Paid: false })
            d.Add(new("A gift, never paid for", -1.0));
        if (f.Membership is { Canceled: true })
            d.Add(new("Cancelled in Google Play", -1.5));
        if (f.ActiveDays14 == 0)
            d.Add(new("Not seen in the last 14 days", -0.9));
        else
            d.Add(new($"Active {f.ActiveDays14} of the last 14 days", 0.12 * (Math.Min(f.ActiveDays14, 10) - 3)));
        if (f.ActiveDays14 > f.ActiveDaysPrev14 && f.ActiveDays14 > 0)
            d.Add(new("Using it more than the 2 weeks before", 0.3));
        else if (f.ActiveDaysPrev14 >= 2 && f.ActiveDays14 * 2 < f.ActiveDaysPrev14)
            d.Add(new("Using it much less than the 2 weeks before", -0.5));
        if (f.Payments >= 2)
            d.Add(new("Has bought again before", 0.6));
        if (f.Failed30 >= 2)
            d.Add(new($"{f.Failed30} failed transcriptions this month", -0.4));
        if (f.OffVerdicts30 >= 2 || f.LowRatings60 > 0)
            d.Add(new("Unhappy with results or the app", -0.4));
        if (f.Practice14 >= 3)
            d.Add(new("Practises", 0.4));
        if (f.Membership is { Interval: BillingInterval.Yearly })
            d.Add(new("On a yearly plan", 0.2));
        return (Logit(baseRate) + d.Sum(x => x.Weight), d);
    }

    /// <summary>What has gone wrong for them or held them back, in plain words, worst first.</summary>
    public static IReadOnlyList<string> PainPoints(PersonFacts f, DateTime asOf)
    {
        var p = new List<string>();
        if (f.Failed30 > 0)
            p.Add($"{f.Failed30} of {f.Jobs30} transcription{(f.Jobs30 == 1 ? "" : "s")} failed this month"
                  + (f.FailureCodes.Count > 0 ? $" ({string.Join(", ", f.FailureCodes)})" : ""));
        foreach (var r in f.ExitReasons)
            p.Add("Left a checkout: " + r switch
            {
                CheckoutExitReason.Currency => "the price wasn't in their currency",
                CheckoutExitReason.CardDeclined => "their card was declined",
                CheckoutExitReason.Slow => "the page was slow or didn't load",
                CheckoutExitReason.TooExpensive => "it costs too much",
                CheckoutExitReason.JustLooking => "just looking",
                _ => "something else",
            });
        if (f.DaysSinceUnpaidCheckout is { } c && f.ExitReasons.Count == 0)
            p.Add($"Opened a checkout{(f.CheckoutPlan is { } plan ? $" for {plan}" : "")} {Ago(c)} and didn't pay");
        if (f.OffVerdicts30 > 0)
            p.Add($"Called {f.OffVerdicts30} result{(f.OffVerdicts30 == 1 ? "" : "s")} off or close");
        if (f.LowRatings60 > 0)
            p.Add("Rated the app 3 stars or fewer");
        if (f.ReachedFreeLimit30 && !f.IsMember(asOf))
            p.Add("Ran out of free transcriptions");
        if (f.SupportMessages30 > 0)
            p.Add($"Wrote to support {f.SupportMessages30} time{(f.SupportMessages30 == 1 ? "" : "s")} this month");
        if (f.IsMember(asOf) && f.ActiveDaysPrev14 >= 2 && f.ActiveDays14 * 2 < f.ActiveDaysPrev14)
            p.Add("Using it much less than before");
        if (f.DaysSinceSignup <= 14 && f.Finished30 == 0)
            p.Add("Hasn't had a transcription come out yet");
        return p;
    }

    public static string Ago(int days) => days switch
    {
        0 => "today",
        1 => "yesterday",
        _ => $"{days} days ago",
    };
}

/// <summary>A score band and what happened to the people in it a month back.</summary>
public sealed record AdvisorBand(double Low, double High, int People, int Paid, double Rate);

/// <summary>
/// Turns a raw score into a chance from what actually happened: the people scored a month back are split into bands by
/// their raw chance, and each band's chance is how many of them did pay, pulled toward the raw chance by
/// <see cref="Prior"/> people's worth where a band is thin, and never lower than the band under it.
/// </summary>
public sealed class AdvisorCalibration
{
    public const double Prior = 4;

    public static readonly double[] Edges = [0, 0.02, 0.05, 0.15, 0.35, 1.0001];

    public AdvisorCalibration(IReadOnlyList<AdvisorBand> bands) => Bands = bands;

    public IReadOnlyList<AdvisorBand> Bands { get; }

    /// <summary>No history: every chance is the raw one.</summary>
    public static AdvisorCalibration None { get; } = new([]);

    public static AdvisorCalibration Fit(IReadOnlyCollection<(double Raw, bool Paid)> scored)
    {
        var bands = new List<AdvisorBand>();
        var floor = 0.0;
        for (var i = 0; i < Edges.Length - 1; i++)
        {
            var (lo, hi) = (Edges[i], Edges[i + 1]);
            var inBand = scored.Where(s => s.Raw >= lo && s.Raw < hi).ToList();
            var mid = inBand.Count > 0 ? inBand.Average(s => s.Raw) : (lo + Math.Min(hi, 1)) / 2;
            var paid = inBand.Count(s => s.Paid);
            var rate = Math.Max(floor, (paid + Prior * mid) / (inBand.Count + Prior));
            floor = rate;
            bands.Add(new AdvisorBand(lo, Math.Min(hi, 1), inBand.Count, paid, rate));
        }
        return new AdvisorCalibration(bands);
    }

    public double Apply(double raw)
    {
        foreach (var b in Bands)
            if (raw >= b.Low && raw < b.High + (b.High >= 1 ? 1 : 0))
                return b.Rate;
        return raw;
    }
}
