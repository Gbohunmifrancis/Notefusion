using System.Globalization;
using Microsoft.Extensions.Configuration;
using NoteFusion.Application.Music;

namespace NoteFusion.Infrastructure.Music;

/// <summary>
/// Reads <see cref="MusicSettings"/> from the <c>Music</c> section by hand, as Notes' settings are read: an unset variable arrives
/// as "", and that, a value that does not parse or a negative number keeps the default. Both switches stay off until set.
/// </summary>
public static class MusicSettingsResolver
{
    public static MusicSettings Resolve(IConfiguration configuration)
    {
        var section = configuration.GetSection("Music");
        var d = new MusicSettings();
        return new MusicSettings
        {
            Enabled = Switch(section["Enabled"], d.Enabled),
            AllowDownload = Switch(section["AllowDownload"], d.AllowDownload),
            ProSongsPerMonth = Count(section["ProSongsPerMonth"], d.ProSongsPerMonth),
            ProGroovesPerMonth = Count(section["ProGroovesPerMonth"], d.ProGroovesPerMonth),
            AtOnce = Count(section["AtOnce"], d.AtOnce),
            SongsPerDay = Count(section["SongsPerDay"], d.SongsPerDay),
        };
    }

    private static bool Switch(string? value, bool fallback) => bool.TryParse(value, out var on) ? on : fallback;

    private static int Count(string? value, int fallback)
        => int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n >= 0 ? n : fallback;
}
