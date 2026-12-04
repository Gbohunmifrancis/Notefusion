namespace NoteFusion.Application.Assistant;

/// <summary>
/// Notes' switches, prices and limits, from the <c>Assistant</c> section (<c>Assistant__Enabled</c>, …), read by hand
/// (<c>Infrastructure/Assistant/AssistantSettingsResolver</c>) so an unset variable, which arrives as "", keeps the
/// default. Phase 1 is off, and for admins only once on.
/// </summary>
public sealed class AssistantSettings
{
    /// <summary>Off by default: every assistant route answers 404 <c>ASSISTANT_OFF</c> and the worker does nothing.</summary>
    public bool Enabled { get; init; }

    /// <summary>Phase 1: only an account the database calls an Admin may use Notes.</summary>
    public bool AdminsOnly { get; init; } = true;

    /// <summary>Pro's credits a calendar month (UTC), a choir member's own included.</summary>
    public int ProMonthly { get; init; } = 100;

    /// <summary>A free account's credits, once ever, per account, inbox and device.</summary>
    public int FreeOnce { get; init; } = 10;

    /// <summary>Credits in one bought pack (a <c>LedgerEntryReason.AssistantCredits</c> ledger credit).</summary>
    public int PackCredits { get; init; } = 100;

    /// <summary>The most credits one account may spend in a UTC day, across every pool.</summary>
    public int DailyCeiling { get; init; } = 40;

    /// <summary>
    /// Requests Claude declined in 24 hours that pause an account's Notes (<see cref="AssistantAbuse"/>); an admin is never
    /// paused. 0 turns the pause off.
    /// </summary>
    public int DeclinedPausesAt { get; init; } = 3;

    /// <summary>Messages one account may send in a UTC day, answered or not, charged or not. 0 turns the cap off.</summary>
    public int MessagesPerDay { get; init; } = 60;

    /// <summary>A message: a chat question or an explanation.</summary>
    public int MessageCredits { get; init; } = 1;

    /// <summary>A message that reads a photo or PDF.</summary>
    public int PageCredits { get; init; } = 3;

    /// <summary>Added when the turn looked something up on Wikipedia, Commons or the web and it returned something.</summary>
    public int LookupCredits { get; init; } = 1;

    /// <summary>Tool rounds one turn may take before it is asked to answer with what it has.</summary>
    public int MaxToolRounds { get; init; } = 6;

    /// <summary>Tool calls one reply may make; any more in that reply are answered with an error and not run.</summary>
    public const int MaxCallsPerReply = 4;

    /// <summary>
    /// What one turn may call of the tools that cost tokens or rows: Wikipedia searches, articles read, Commons searches, web
    /// searches (Exa) and fixes offered. A call past it is answered with an error and not run. (<c>read_page</c> waits for the
    /// page once a turn.)
    /// </summary>
    public const int MaxWikiSearches = 2, MaxWikiPages = 3, MaxPictureSearches = 3, MaxWebSearches = 2, MaxFixOffers = 3;

    /// <summary>How long a turn waits for its page's transcription.</summary>
    public int PageWaitSeconds { get; init; } = 240;

    /// <summary>How long a sent photo or PDF is kept.</summary>
    public int UploadDays { get; init; } = 7;

    /// <summary>The handwritten solfa reader hint (a later phase's beta).</summary>
    public bool HandwrittenSolfa { get; init; }

    /// <summary>What Claude's tokens cost, in US dollars a million, for the console's cost per credit.</summary>
    public decimal InputUsdPerMTok { get; init; } = 4m;

    public decimal OutputUsdPerMTok { get; init; } = 20m;

    public decimal CacheReadUsdPerMTok { get; init; } = 0.2m;

    public decimal CacheWriteUsdPerMTok { get; init; } = 5m;
}
