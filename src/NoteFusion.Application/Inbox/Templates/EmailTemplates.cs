namespace NoteFusion.Application.Inbox.Templates;

/// <summary>
/// One picture in the email image library: <c>web-site/email/{File}</c>, served at <c>{site}/email/{File}</c>.
/// <paramref name="Width"/>×<paramref name="Height"/> is the file's own size (shown 600 wide in the email).
/// </summary>
public sealed record EmailImage(string Key, string File, int Width, int Height, string Label, string Alt);

/// <summary>
/// A ready-written email the console's Mail can send: its words (all editable before sending except the button), the
/// button, an optional small link under it, and the pictures an admin may choose from (or none).
/// </summary>
/// <param name="Body">Paragraphs split by blank lines; the greeting ("Hi Ada,") is added for each person.</param>
/// <param name="ButtonPath">The button's address on the site, e.g. <c>/app?view=carols</c>.</param>
/// <param name="Images">The library pictures this template allows, the default first.</param>
public sealed record EmailTemplate(
    string Key,
    string Name,
    string Description,
    string Subject,
    string Preheader,
    string Heading,
    string Body,
    string ButtonLabel,
    string ButtonPath,
    IReadOnlyList<string> Images,
    string? LinkLabel = null,
    string? LinkPath = null)
{
    public string? DefaultImage => Images.Count > 0 ? Images[0] : null;

    /// <summary>Whether <paramref name="imageKey"/> may go with this template: one of its own, or none.</summary>
    public bool Allows(string? imageKey) => string.IsNullOrEmpty(imageKey) || Images.Contains(imageKey);
}

/// <summary>
/// The email library: the pictures in <c>web-site/email/</c> and the templates that may use them. The one place both
/// lists live, so the console's picker, the preview and the send all read the same thing, and a picture key from the
/// console is checked here before anything is sent: no address from outside is ever put in an email.
/// </summary>
public static class EmailTemplates
{
    public const string ThousandUsers = "thousand-users";
    public const string CarolsReady = "carols-ready";
    public const string CarolService = "carol-service";
    public const string MerryChristmas = "merry-christmas";

    public static readonly IReadOnlyList<EmailImage> Images =
    [
        new("1k-pop", "1k-pop.jpg", 960, 1200, "1,000: Electric pop",
            "Thank you! 1,000 of you now write music with NoteFusion."),
        new("1k-dots", "1k-dots.jpg", 960, 1200, "1,000: Every dot is you",
            "Every dot is one of you: 1,000 users on NoteFusion."),
        new("1k-playing", "1k-playing.jpg", 960, 1200, "1,000: Now playing",
            "Now playing: 1,000 voices on NoteFusion."),
        new("1k-ticket", "1k-ticket.jpg", 960, 1200, "1,000: Golden ticket",
            "It's a full house: a golden ticket that says Admit 1,000."),
        new("1k-hymn", "1k-hymn.jpg", 960, 1200, "1,000: Hymn 1000",
            "Hymn 1000, A Thousand Thanks, written in Tonic Solfa."),
        new("xmas-carols", "xmas-carols.jpg", 1024, 500, "Carols in Tonic Solfa",
            "Christmas edition: carols in Tonic Solfa, with SATB parts."),
        new("xmas-gold", "xmas-gold.jpg", 1200, 500, "Gold mark with holly",
            "The NoteFusion mark in gold with a sprig of holly."),
        new("xmas-bauble", "xmas-bauble.jpg", 1200, 500, "Red bauble",
            "A red Christmas bauble with the NoteFusion mark."),
        new("xmas-wreath", "xmas-wreath.jpg", 1200, 500, "Wreath",
            "The NoteFusion mark inside a Christmas wreath."),
        new("xmas-candy", "xmas-candy.jpg", 1200, 500, "Candy cane",
            "The NoteFusion mark as a candy cane in the snow."),
        new("xmas-cap", "xmas-cap.jpg", 1200, 440, "Santa hat",
            "The NoteFusion mark in a Santa hat, with snow falling."),
    ];

    public static readonly IReadOnlyList<EmailTemplate> All =
    [
        new(
            ThousandUsers,
            "1,000 users",
            "Thank everyone for being among NoteFusion's first 1,000 users.",
            "1,000 of you. Thank you!",
            "NoteFusion just passed 1,000 users, and you're one of them.",
            "Thank you for being one of our first 1,000",
            "NoteFusion just passed 1,000 users, and you're one of them.\n\n"
            + "Every hymn, choir part and song you've brought us has helped make NoteFusion better. Thank you for trusting us with your music.\n\n"
            + "We're only getting started. Here's to the next thousand.",
            "Open NoteFusion",
            "/app",
            ["1k-pop", "1k-dots", "1k-playing", "1k-ticket", "1k-hymn"]),
        new(
            CarolsReady,
            "Christmas: the carols are ready",
            "The Christmas carols in Tonic Solfa, with four parts for your choir.",
            "The carols are ready to sing",
            "Christmas carols in Tonic Solfa, with every part for your choir.",
            "The carols are ready",
            "Christmas is coming, and the carols are ready in NoteFusion.\n\n"
            + "Open Carols in the web app for 20 Christmas carols in Tonic Solfa, each with soprano, alto, tenor and bass. Pick your choir's key, hear each part on its own and send the tracks to your singers.\n\n"
            + "Silent Night's four parts are free for everyone. Pro members have every carol, and the carol pack is yours to keep.",
            "Open the carols",
            "/app?view=carols",
            ["xmas-carols", "xmas-gold", "xmas-wreath", "xmas-cap"],
            "Browse the carols in Tonic Solfa",
            "/hymns/occasions/christmas"),
        new(
            CarolService,
            "Christmas: learn your part",
            "Help singers learn their part before the carol service.",
            "Learn your part before the carol service",
            "Hear your part loud and the others soft, at a speed that suits you.",
            "Learn your part for the carol service",
            "Carol services are close, and NoteFusion can help your choir learn its parts in time.\n\n"
            + "Open a carol, choose soprano, alto, tenor or bass, and hear your part loud with the others softly underneath. Slow it down while you learn, then bring it up to speed.\n\n"
            + "The solfa for every carol is on our Christmas page too, free to read.",
            "Learn your part",
            "/app?view=carols",
            ["xmas-wreath", "xmas-bauble", "xmas-candy", "xmas-carols"],
            "See the Christmas carols",
            "/hymns/occasions/christmas"),
        new(
            MerryChristmas,
            "Christmas: Merry Christmas",
            "A short Christmas greeting from the team.",
            "Merry Christmas from NoteFusion",
            "Thank you for singing with us this year.",
            "Merry Christmas",
            "From all of us at NoteFusion, merry Christmas.\n\n"
            + "Thank you for every carol, hymn and song you've brought to NoteFusion this year. We hope your services are full of joy and your choir sounds wonderful.\n\n"
            + "See you in the new year.",
            "Open NoteFusion",
            "/app",
            ["xmas-cap", "xmas-gold", "xmas-bauble", "xmas-candy", "xmas-wreath"],
            "Christmas carols in Tonic Solfa",
            "/hymns/occasions/christmas"),
    ];

    public static EmailTemplate? Find(string? key)
        => string.IsNullOrWhiteSpace(key) ? null : All.FirstOrDefault(t => t.Key == key.Trim());

    public static EmailImage? Image(string? key)
        => string.IsNullOrWhiteSpace(key) ? null : Images.FirstOrDefault(i => i.Key == key.Trim());

    /// <summary>A path on the site as a full address (<paramref name="siteUrl"/> + path).</summary>
    public static string SiteLink(string siteUrl, string path) => siteUrl.TrimEnd('/') + path;

    /// <summary>A library picture's public address.</summary>
    public static string ImageUrl(string assetBaseUrl, EmailImage image) => $"{assetBaseUrl.TrimEnd('/')}/email/{image.File}";
}
