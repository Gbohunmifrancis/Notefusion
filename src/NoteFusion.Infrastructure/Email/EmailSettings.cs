using System.Globalization;
using Microsoft.Extensions.Configuration;
using NoteFusion.Application.Common.Settings;

namespace NoteFusion.Infrastructure.Email;

/// <summary>
/// Email delivery and branding, bound from the <c>Email</c> section / env
/// (<c>Email__ApiKey</c>, <c>Email__FromAddress</c>, …) by <see cref="Resolve"/>.
/// </summary>
public sealed class EmailSettings
{
    /// <summary>
    /// Whether mail is sent through Resend or kept in the log. <see cref="Resolve"/> turns it on when a
    /// key is present, so one secret is the whole setup; <c>Email__UseResend=false</c> keeps a keyed
    /// environment in the log on purpose.
    /// </summary>
    public bool UseResend { get; set; }

    /// <summary>
    /// Resend API key. Env-only — a key in appsettings.json is a key in git history. Sending is
    /// skipped (and warned about) when this is empty, rather than failing every request.
    /// </summary>
    public string ApiKey { get; set; } = string.Empty;

    public string FromName { get; set; } = "NoteFusion";

    /// <summary>
    /// The sender, on the product's verified domain. Resend's sandbox sender (<c>onboarding@resend.dev</c>)
    /// needs no DNS but only delivers to the address that owns the key, so it is a dev-only override.
    /// </summary>
    public string FromAddress { get; set; } = "no-reply@notefusion.studio";

    /// <summary>Where replies land. Null means replies go to <see cref="FromAddress"/>.</summary>
    public string? ReplyTo { get; set; }

    public string SupportEmail { get; set; } = "hello@notefusion.studio";

    /// <summary>Marketing site — the footer and the header logo link here.</summary>
    public string AppUrl { get; set; } = "https://notefusion.studio";

    /// <summary>
    /// Origin the email logo is fetched from — the marketing site, which publishes it at
    /// <c>/email/logo.png</c> (source: <c>web-admin/scripts/make-email-logo.mjs</c>). It used to be the
    /// API's own URL, back when the API served the dashboard bundle out of <c>wwwroot</c>; the dashboard
    /// is a separate Vercel app now and this image is the only asset the API ever needed from it. Mail
    /// clients fetch this over the public internet, so localhost is useless here.
    /// </summary>
    public string AssetBaseUrl { get; set; } = "https://notefusion.studio";

    /// <summary>
    /// The company's name and postal address on one line (<c>Email__PostalAddress</c>), the legal footer marketing mail
    /// carries: the offer emails show it as "NoteFusion · {this}". Blank until the owner sets it; until then the offer
    /// preview and test show a placeholder and the console's Send is refused.
    /// </summary>
    public string PostalAddress { get; set; } = string.Empty;

    /// <summary>
    /// <c>Email__CloudflareAccountId</c>: the Cloudflare account whose Email Service sends the transactional mail (codes,
    /// resets, receipts, security notices, welcome, support). With <see cref="CloudflareApiToken"/> it turns the split on
    /// (<see cref="UseCloudflare"/>); without either, everything goes through Resend as before.
    /// </summary>
    public string CloudflareAccountId { get; set; } = string.Empty;

    /// <summary>
    /// <c>Email__CloudflareApiToken</c>: an API token with the Email Sending send permission. Env-only, never in a file.
    /// </summary>
    public string CloudflareApiToken { get; set; } = string.Empty;

    /// <summary>
    /// Whether transactional mail goes through Cloudflare Email Service: both settings above set, and
    /// <c>Email__UseCloudflare</c> not <c>false</c> (the switch to send everything through Resend again without removing the token).
    /// </summary>
    public bool UseCloudflare { get; set; }

    /// <summary>
    /// <c>Email__PromotionalDomain</c>, e.g. <c>news.notefusion.studio</c>: the domain marketing mail is sent from (offers,
    /// email-library templates, founder notes), verified in Resend, so its reputation is kept apart from the codes' and
    /// receipts'. The sender keeps its own name before the @. Blank: marketing mail goes from the main domain.
    /// </summary>
    public string PromotionalDomain { get; set; } = string.Empty;

    /// <summary>
    /// Binds the <c>Email</c> section and then accepts the key under every name it has been deployed
    /// as: <c>Email__ApiKey</c>, <c>Resend__ApiKey</c> (what the deploy wrote for months while the
    /// app only read the first, so no mail ever left) and the plain <c>RESEND_API_KEY</c>. A key with
    /// no explicit <c>Email__UseResend</c> turns delivery on. <c>Resend__From</c> fills the sender when
    /// <c>Email__FromAddress</c> is unset.
    /// </summary>
    public static EmailSettings Resolve(IConfiguration configuration)
    {
        // Read by hand rather than bound: the deploy writes every variable whether or not its secret
        // exists, so an unset one arrives as "" — which the binder refuses for the bool and would
        // write over a string default.
        var section = configuration.GetSection("Email");
        var defaults = new EmailSettings();
        var email = new EmailSettings
        {
            ApiKey = FirstSet(section["ApiKey"], configuration["Resend:ApiKey"], configuration["RESEND_API_KEY"]),
            FromName = FirstSet(section["FromName"], defaults.FromName),
            FromAddress = FirstSet(section["FromAddress"], configuration["Resend:From"], defaults.FromAddress),
            ReplyTo = FirstSet(section["ReplyTo"]) is { Length: > 0 } replyTo ? replyTo : null,
            SupportEmail = FirstSet(section["SupportEmail"], defaults.SupportEmail),
            AppUrl = FirstSet(section["AppUrl"], defaults.AppUrl),
            AssetBaseUrl = FirstSet(section["AssetBaseUrl"], defaults.AssetBaseUrl),
            PostalAddress = FirstSet(section["PostalAddress"]),
            CloudflareAccountId = FirstSet(section["CloudflareAccountId"]),
            CloudflareApiToken = FirstSet(section["CloudflareApiToken"]),
            PromotionalDomain = FirstSet(section["PromotionalDomain"]).TrimStart('@').ToLowerInvariant(),
        };
        email.UseCloudflare = email.CloudflareAccountId.Length > 0 && email.CloudflareApiToken.Length > 0
            && !(bool.TryParse(section["UseCloudflare"], out var useCloudflare) && !useCloudflare);
        email.UseResend = bool.TryParse(section["UseResend"], out var explicitUse)
            ? explicitUse
            : email.ApiKey.Length > 0;
        return email;
    }

    /// <summary>
    /// The sending quota from the same section (<c>Email__DailyLimit</c>, <c>Email__WeeklyLimit</c>,
    /// <c>Email__MonthlyLimit</c>, <c>Email__OptionalShare</c>, <c>Email__SignUpShare</c>, <c>Email__AccountShare</c>), read by hand for the same reason as
    /// <see cref="Resolve"/>. A blank or unreadable value keeps the default; a limit of zero or less turns that
    /// window off; a share outside 0–1 keeps the default. With Cloudflare sending the transactional mail the streams are
    /// split (<see cref="EmailQuotaSettings.SplitStreams"/>) and <c>Email__TransactionalDailyLimit</c> and
    /// <c>Email__TransactionalMonthlyLimit</c> are its windows.
    /// </summary>
    public static EmailQuotaSettings ResolveQuota(IConfiguration configuration)
    {
        var section = configuration.GetSection("Email");
        var defaults = new EmailQuotaSettings();
        return new EmailQuotaSettings
        {
            SplitStreams = Resolve(configuration).UseCloudflare,
            TransactionalDailyLimit = Limit(section["TransactionalDailyLimit"], defaults.TransactionalDailyLimit),
            TransactionalMonthlyLimit = Limit(section["TransactionalMonthlyLimit"], defaults.TransactionalMonthlyLimit),
            DailyLimit = Limit(section["DailyLimit"], defaults.DailyLimit),
            WeeklyLimit = Limit(section["WeeklyLimit"], defaults.WeeklyLimit),
            MonthlyLimit = Limit(section["MonthlyLimit"], defaults.MonthlyLimit),
            OptionalShare = Share(section["OptionalShare"], defaults.OptionalShare),
            SignUpShare = Share(section["SignUpShare"], defaults.SignUpShare),
            AccountShare = Share(section["AccountShare"], defaults.AccountShare),
        };

        static double Share(string? value, double fallback)
            => double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var share) && share is >= 0 and <= 1
                ? share
                : fallback;

        static int? Limit(string? value, int? fallback)
            => int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var limit)
                ? (limit > 0 ? limit : null)
                : fallback;
    }

    private static string FirstSet(params string?[] values)
        => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim() ?? string.Empty;
}
