using Microsoft.Extensions.Configuration;

namespace NoteFusion.Application.Common;

/// <summary>
/// Pay per song: a free account's take is read in full, but it sees only its first <see cref="FreeSeconds"/> (the free
/// part), or nothing past its day's <see cref="LockedPerDay"/>, until it spends a song credit. The switch is
/// <c>Pricing__PayPerSong</c>, off until the clients can show it.
/// </summary>
public static class PayPerSong
{
    /// <summary>How much of a free account's recording its free part shows, in seconds.</summary>
    public const int FreeSeconds = 30;

    /// <summary>How many free parts a free account is shown in a day; the next takes are locked.</summary>
    public const int LockedPerDay = 3;

    /// <summary>Whether pay per song is on (<c>Pricing:PayPerSong</c>, default false).</summary>
    public static bool On(IConfiguration configuration) => bool.TryParse(configuration["Pricing:PayPerSong"], out var on) && on;
}

/// <summary>Section <c>Pricing</c>: <c>Pricing__PayPerSong</c> turns pay per song on.</summary>
public sealed class PricingSettings
{
    public bool PayPerSong { get; set; }
}
