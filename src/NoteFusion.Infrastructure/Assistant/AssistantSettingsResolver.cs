using System.Globalization;
using Microsoft.Extensions.Configuration;
using NoteFusion.Application.Assistant;

namespace NoteFusion.Infrastructure.Assistant;

/// <summary>
/// Reads <see cref="AssistantSettings"/> from the <c>Assistant</c> section by hand, as the support assistant's settings are
/// read: an unset variable arrives as "", and that, a value that does not parse or a negative number keeps the default.
/// Here rather than on the settings class because the Application layer takes no configuration package.
/// </summary>
public static class AssistantSettingsResolver
{
    public static AssistantSettings Resolve(IConfiguration configuration)
    {
        var section = configuration.GetSection("Assistant");
        var d = new AssistantSettings();
        return new AssistantSettings
        {
            Enabled = Switch(section["Enabled"], d.Enabled),
            AdminsOnly = Switch(section["AdminsOnly"], d.AdminsOnly),
            ProMonthly = Count(section["ProMonthly"], d.ProMonthly),
            FreeOnce = Count(section["FreeOnce"], d.FreeOnce),
            PackCredits = Count(section["PackCredits"], d.PackCredits),
            DailyCeiling = Count(section["DailyCeiling"], d.DailyCeiling),
            DeclinedPausesAt = Count(section["DeclinedPausesAt"], d.DeclinedPausesAt),
            MessagesPerDay = Count(section["MessagesPerDay"], d.MessagesPerDay),
            MessageCredits = Count(section["MessageCredits"], d.MessageCredits),
            PageCredits = Count(section["PageCredits"], d.PageCredits),
            LookupCredits = Count(section["LookupCredits"], d.LookupCredits),
            MaxToolRounds = Count(section["MaxToolRounds"], d.MaxToolRounds),
            PageWaitSeconds = Count(section["PageWaitSeconds"], d.PageWaitSeconds),
            UploadDays = Count(section["UploadDays"], d.UploadDays),
            HandwrittenSolfa = Switch(section["HandwrittenSolfa"], d.HandwrittenSolfa),
            InputUsdPerMTok = Price(section["InputUsdPerMTok"], d.InputUsdPerMTok),
            OutputUsdPerMTok = Price(section["OutputUsdPerMTok"], d.OutputUsdPerMTok),
            CacheReadUsdPerMTok = Price(section["CacheReadUsdPerMTok"], d.CacheReadUsdPerMTok),
            CacheWriteUsdPerMTok = Price(section["CacheWriteUsdPerMTok"], d.CacheWriteUsdPerMTok),
        };
    }

    private static bool Switch(string? value, bool fallback) => bool.TryParse(value, out var on) ? on : fallback;

    private static int Count(string? value, int fallback)
        => int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n >= 0 ? n : fallback;

    private static decimal Price(string? value, decimal fallback)
        => decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var usd) && usd >= 0 ? usd : fallback;
}
