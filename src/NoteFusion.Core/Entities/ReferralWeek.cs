using NoteFusion.Core.Seedwork;

namespace NoteFusion.Core.Entities;

/// <summary>
/// One free week of Pro paid to a referrer for every <c>ReferralRewards.PeoplePerWeek</c> invited people counted as real.
/// Numbered from 1 per referrer and unique on (referrer, number), so two runs that both see the tenth person cannot both
/// pay the week. Its time is what the yearly cap counts. Goes with the referrer's account.
/// </summary>
public class ReferralWeek : BaseEntity
{
    private ReferralWeek() { } // EF Core

    public Guid ReferrerId { get; private set; }

    /// <summary>1 for the first week this referrer earned, 2 for the second, and so on.</summary>
    public int Number { get; private set; }

    public DateTime GrantedAtUtc { get; private set; }

    public static ReferralWeek Pay(Guid referrerId, int number, DateTime utcNow)
    {
        if (number < 1) throw new ArgumentOutOfRangeException(nameof(number));
        return new ReferralWeek { ReferrerId = referrerId, Number = number, GrantedAtUtc = utcNow };
    }
}
