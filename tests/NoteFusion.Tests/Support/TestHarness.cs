using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NoteFusion.Application.Activity;
using NoteFusion.Application.Admin.Services;
using NoteFusion.Application.Auth.Services;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Common.Settings;
using NoteFusion.Application.Transcriptions.Services;
using NoteFusion.Core.Entities;
using NoteFusion.Infrastructure.Common;
using NoteFusion.Infrastructure.Persistence;
using NoteFusion.Infrastructure.Security;
using NoteFusion.Shared.Results;

namespace NoteFusion.Tests.Support;

/// <summary>
/// A self-contained backend fixture for handler tests: a real <see cref="ApplicationDbContext"/> over a
/// private in-memory SQLite database plus the real security services (bcrypt, RSA JWT, token issuer).
/// Using the real components — not mocks — means the tests exercise the same code paths that run in
/// production, including EF change-tracking and the owned-collection mapping.
/// </summary>
public sealed class TestHarness : IDisposable
{
    private readonly SqliteConnection _connection;

    public TestHarness(DateTime? now = null)
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        // With the backing and Notes page clean-ups production composes in, so a test that deletes a sheet, a turn or an
        // account sees its stored files go as they would.
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlite(_connection)
            .AddInterceptors(
                new BackingCleanupInterceptor(Backing), new AssistantUploadCleanupInterceptor(AssistantUploads),
                new SupportPictureCleanupInterceptor(SupportPictures))
            .Options;

        Options = options;
        Db = new ApplicationDbContext(options);
        Db.Database.EnsureCreated();

        Clock = new FixedClock(now ?? new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc));
        Hasher = new BcryptPasswordHasher();

        Auth = new AuthSettings();
        Tokens = new SecureTokenGenerator();
        var jwt = new JwtSettings();
        Keys = new RsaKeyProvider(jwt);
        // As the composition root does for a deploy with no Auth__DeletionSecret of its own.
        DeletionSecretFallback.Apply(Auth, Keys);
        Jwt = new JwtTokenService(Keys, jwt, Auth);
        TokenIssuer = new TokenIssuer(Jwt, Tokens, Db, Clock, Auth);
        Email = new RecordingEmailSender();
        Push = new RecordingPushSender();
        WebPush = new RecordingWebPushSender();
        Country = new StubCountryResolver();
        ClientIp = new StubClientIpAddress();
        Device = new StubDeviceFingerprint();
        DeviceRegister = new TrialDeviceRecorder(
            Db, Country, ClientIp, Clock, NullLogger<TrialDeviceRecorder>.Instance);
    }

    public ApplicationDbContext Db { get; }

    /// <summary>
    /// The options <see cref="Db"/> was built from (the same open in-memory connection), for a component that
    /// opens a context of its own, as the email quota does to record a send.
    /// </summary>
    public DbContextOptions<ApplicationDbContext> Options { get; }

    public FixedClock Clock { get; }
    public BcryptPasswordHasher Hasher { get; }
    public RsaKeyProvider Keys { get; }
    public JwtTokenService Jwt { get; }
    public TokenIssuer TokenIssuer { get; }

    /// <summary>Token lifetimes and the reset-link destination, at their configured defaults.</summary>
    public AuthSettings Auth { get; }

    /// <summary>The real generator, so reset and refresh tokens are the same shape they are in production.</summary>
    public SecureTokenGenerator Tokens { get; }

    /// <summary>Records what would have been sent, so a handler test can assert on it without a network.</summary>
    public RecordingEmailSender Email { get; }

    /// <summary>Same, for push. A notice that only emailed is a half-delivered notice.</summary>
    public RecordingPushSender Push { get; }

    /// <summary>Same, for the web app's browsers (web push).</summary>
    public RecordingWebPushSender WebPush { get; }

    /// <summary>Where the caller appears to be. Answers null until a test says otherwise.</summary>
    public StubCountryResolver Country { get; }

    /// <summary>The address the caller appears to come from. Answers null until a test says otherwise.</summary>
    public StubClientIpAddress ClientIp { get; }

    /// <summary>
    /// Which handset the caller is on. Answers null until a test says otherwise, which is the pre-header
    /// install and the per-account-only count.
    /// </summary>
    public StubDeviceFingerprint Device { get; }

    /// <summary>
    /// The trial-device register, on this harness's context, clock, geo stub and address stub. The submit
    /// handler takes an <see cref="ITrialDeviceRecorder"/>, so every free-tier test needs this one.
    /// </summary>
    public TrialDeviceRecorder DeviceRegister { get; }

    public StubClientApp ClientApp { get; } = new();

    /// <summary>The file store the backings kept with sheets go to, in memory, recording what was kept and deleted.</summary>
    public RecordingBackingStorage Backing { get; } = new();

    /// <summary>The store the photos and PDFs sent to Notes go to, in memory, recording what was kept and deleted.</summary>
    public RecordingAssistantUploads AssistantUploads { get; } = new();

    /// <summary>The store the support chat's pictures go to, in memory, recording what was kept and deleted.</summary>
    public RecordingSupportPictureStore SupportPictures { get; } = new();

    /// <summary>The submit handlers' per-subject lock, the same in-process one production registers.</summary>
    public InProcessQuotaGate QuotaGate { get; } = new();

    /// <summary>The activity log's writer, as a request from <paramref name="userId"/> on <paramref name="device"/> would see it.</summary>
    public ActivityRecorder Activity(Guid? userId = null, string? device = null)
        => new(Db, Clock, new StubDeviceFingerprint(device), ClientApp, new StubCurrentUser(userId));

    /// <summary>
    /// An audit logger acting as <paramref name="actor"/>, on this harness's context and clock. Admin
    /// handlers take <see cref="IAuditLogger"/>, so every one of their tests needs this pairing.
    /// </summary>
    public AuditLogger AuditAs(User actor)
        => new(Db, new StubCurrentUser(actor.Id, actor.Role, actor.Email, actor.FullName), ClientIp, Clock);

    /// <summary>
    /// Puts <paramref name="user"/> through email verification without the mail round trip, for the many
    /// tests whose subject is something else entirely and which only need an account that can sign in.
    /// </summary>
    /// <remarks>
    /// Goes through the real issue/consume pair rather than reaching for the flag, because the flag has no
    /// setter — and because a shortcut here would let the production path rot while every test kept
    /// passing. Does not save: the caller is mid-arrangement and owns the commit.
    /// </remarks>
    public void MarkEmailVerified(User user)
    {
        var code = EmailVerificationCodes.Issue(user, Tokens, Clock.UtcNow);
        if (!EmailVerificationCodes.Consume(user, code, Clock.UtcNow))
        {
            throw new InvalidOperationException(
                "A code issued a moment ago was refused — the verification rules have changed under this helper.");
        }
    }

    public void Dispose()
    {
        Db.Dispose();
        Keys.Dispose();
        _connection.Dispose();
    }
}

/// <summary>
/// An <see cref="IBackingStorage"/> in memory: what is stored, under the same per-account folder names the R2 store
/// uses, and what was deleted. <see cref="Refuse"/> stands in for a store that is off or unreachable.
/// </summary>
public sealed class RecordingBackingStorage : IBackingStorage
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte[]> _files = new();

    public IReadOnlyDictionary<string, byte[]> Files => _files;

    public System.Collections.Concurrent.ConcurrentQueue<string> Deleted { get; } = new();

    public System.Collections.Concurrent.ConcurrentQueue<Guid> SweptAccounts { get; } = new();

    public bool Refuse { get; set; }

    public Task<NoteFusion.Shared.Results.Result<string>> SaveAsync(Guid userId, byte[] mp3, CancellationToken ct)
    {
        if (Refuse)
            return Task.FromResult<NoteFusion.Shared.Results.Result<string>>(NoteFusion.Application.Common.Errors.ProviderErrors.Unavailable);
        var key = $"backing/{userId:N}/{Guid.NewGuid():N}.mp3";
        _files[key] = mp3;
        return Task.FromResult<NoteFusion.Shared.Results.Result<string>>(key);
    }

    public Task<NoteFusion.Shared.Results.Result<byte[]>> ReadAsync(string key, CancellationToken ct)
        => Task.FromResult<NoteFusion.Shared.Results.Result<byte[]>>(_files.TryGetValue(key, out var mp3)
            ? mp3
            : NoteFusion.Application.Common.Errors.LibraryErrors.BackingNotFound);

    public Task DeleteAsync(IReadOnlyCollection<string> keys, CancellationToken ct)
    {
        foreach (var key in keys)
        {
            Deleted.Enqueue(key);
            _files.TryRemove(key, out _);
        }
        return Task.CompletedTask;
    }

    public Task DeleteAllForUserAsync(Guid userId, CancellationToken ct)
    {
        SweptAccounts.Enqueue(userId);
        foreach (var key in _files.Keys.Where(k => k.StartsWith($"backing/{userId:N}/", StringComparison.Ordinal)))
            _files.TryRemove(key, out _);
        return Task.CompletedTask;
    }
}

/// <summary>
/// An <see cref="NoteFusion.Application.Assistant.IAssistantUploads"/> in memory: the photos and PDFs sent to Notes, under the
/// same per-account folder names the R2 store uses, and what was deleted.
/// </summary>
public sealed class RecordingAssistantUploads : NoteFusion.Application.Assistant.IAssistantUploads
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte[]> _files = new();

    public IReadOnlyDictionary<string, byte[]> Files => _files;

    public System.Collections.Concurrent.ConcurrentQueue<string> Deleted { get; } = new();

    public System.Collections.Concurrent.ConcurrentQueue<Guid> SweptAccounts { get; } = new();

    /// <summary>Keys the store refuses to delete, as an unreachable or failing R2 would: they are kept and handed back.</summary>
    public System.Collections.Concurrent.ConcurrentDictionary<string, bool> RefuseToDelete { get; } = new();

    public Task<NoteFusion.Shared.Results.Result<string>> SaveAsync(Guid userId, byte[] data, string mediaType, CancellationToken ct)
    {
        var key = $"assistant/{userId:N}/{Guid.NewGuid():N}.{(mediaType == "application/pdf" ? "pdf" : "jpg")}";
        _files[key] = data;
        return Task.FromResult<NoteFusion.Shared.Results.Result<string>>(key);
    }

    public Task<NoteFusion.Shared.Results.Result<byte[]>> ReadAsync(string key, CancellationToken ct)
        => Task.FromResult<NoteFusion.Shared.Results.Result<byte[]>>(_files.TryGetValue(key, out var data)
            ? data
            : NoteFusion.Application.Assistant.AssistantErrors.NotFound);

    public Task<IReadOnlyCollection<string>> DeleteAsync(IReadOnlyCollection<string> keys, CancellationToken ct)
    {
        var kept = new List<string>();
        foreach (var key in keys)
        {
            if (RefuseToDelete.ContainsKey(key))
            {
                kept.Add(key);
                continue;
            }
            Deleted.Enqueue(key);
            _files.TryRemove(key, out _);
        }
        return Task.FromResult<IReadOnlyCollection<string>>(kept);
    }

    public Task DeleteAllForUserAsync(Guid userId, CancellationToken ct)
    {
        SweptAccounts.Enqueue(userId);
        foreach (var key in _files.Keys.Where(k => k.StartsWith($"assistant/{userId:N}/", StringComparison.Ordinal)))
            _files.TryRemove(key, out _);
        return Task.CompletedTask;
    }
}

/// <summary>A controllable clock so lockout/expiry logic is deterministic.</summary>
public sealed class FixedClock : IDateTimeProvider
{
    public FixedClock(DateTime utcNow) => UtcNow = utcNow;
    public DateTime UtcNow { get; set; }
}

/// <summary>
/// An <see cref="IEmailSender"/> that records calls instead of sending. The real sender is best-effort
/// and swallows failures, so a handler test can only observe intent, not delivery — this captures that
/// intent. Handlers that ignore the result of a send still exercise the call, so a missing send shows up.
/// </summary>
public sealed class RecordingEmailSender : IEmailSender
{
    public List<(string Kind, EmailRecipient To)> Sent { get; } = [];

    public Task SendWelcomeAsync(EmailRecipient to, CancellationToken ct = default)
    {
        Sent.Add(("welcome", to));
        return Task.CompletedTask;
    }

    public Task SendPasswordChangedAsync(EmailRecipient to, CancellationToken ct = default)
    {
        Sent.Add(("password-changed", to));
        return Task.CompletedTask;
    }

    public Task SendAccountAlreadyExistsAsync(EmailRecipient to, CancellationToken ct = default)
    {
        Sent.Add(("account-exists", to));
        return Task.CompletedTask;
    }

    public Task SendWaitlistConfirmationAsync(EmailRecipient to, CancellationToken ct = default)
    {
        Sent.Add(("waitlist-confirmation", to));
        return Task.CompletedTask;
    }

    public Task SendSubscriptionReceiptAsync(EmailRecipient to, SubscriptionReceipt receipt, CancellationToken ct = default)
    {
        Sent.Add(("receipt", to));
        Receipts.Add(receipt);
        return Task.CompletedTask;
    }

    public Task SendPaymentFailedAsync(EmailRecipient to, string planName, CancellationToken ct = default)
    {
        Sent.Add(("payment-failed", to));
        return Task.CompletedTask;
    }

    public Task SendCheckoutAbandonedAsync(EmailRecipient to, string planName, CancellationToken ct = default)
    {
        Sent.Add(("checkout-abandoned", to));
        return Task.CompletedTask;
    }

    public Task SendPasswordResetAsync(EmailRecipient to, string resetUrl, CancellationToken ct = default)
    {
        Sent.Add(("password-reset", to));
        ResetUrls.Add(resetUrl);
        return Task.CompletedTask;
    }

    /// <summary>The password-change codes emailed, in order.</summary>
    public List<string> PasswordChangeCodes { get; } = [];

    public Task SendPasswordChangeCodeAsync(EmailRecipient to, string code, CancellationToken ct = default)
    {
        Sent.Add(("password-change-code", to));
        PasswordChangeCodes.Add(code);
        return Task.CompletedTask;
    }

    /// <summary>The Admin codes emailed, in order: the phone lock's tests type them back.</summary>
    public List<string> AdminCodes { get; } = [];

    public Task SendAdminCodeAsync(EmailRecipient to, string code, bool setup, CancellationToken ct = default)
    {
        Sent.Add((setup ? "admin-code-setup" : "admin-code-unlock", to));
        AdminCodes.Add(code);
        return Task.CompletedTask;
    }

    public Task SendAdminPhoneAddedAsync(EmailRecipient to, string phoneLabel, DateTime atUtc, CancellationToken ct = default)
    {
        Sent.Add(("admin-phone-added", to));
        return Task.CompletedTask;
    }

    public Task SendAdminPasskeyAddedAsync(EmailRecipient to, string passkeyName, DateTime atUtc, CancellationToken ct = default)
    {
        Sent.Add(("admin-passkey-added", to));
        return Task.CompletedTask;
    }

    public Task SendEmailVerificationAsync(EmailRecipient to, string code, CancellationToken ct = default)
    {
        Sent.Add(("email-verification", to));
        VerificationCodes.Add(code);
        return Task.CompletedTask;
    }

    public Task SendSubscriptionExpiringAsync(
        EmailRecipient to, SubscriptionExpiry expiry, CancellationToken ct = default)
    {
        Sent.Add(("subscription-expiring", to));
        Expiring.Add(expiry);
        return Task.CompletedTask;
    }

    public Task SendCustomEmailAsync(
        EmailRecipient to,
        string subject,
        string heading,
        string bodyHtml,
        string? ctaText = null,
        string? ctaUrl = null,
        CancellationToken ct = default)
    {
        Sent.Add(("custom", to));
        CustomEmails.Add((to, subject, heading, bodyHtml, ctaText, ctaUrl));
        return Task.CompletedTask;
    }

    public List<(EmailRecipient To, string Subject, string Heading, string BodyHtml, string? CtaText, string? CtaUrl)> CustomEmails { get; } = [];

    public string SendingDomain => "notefusion.studio";

    public List<OutgoingLetter> Letters { get; } = [];

    /// <summary>Addresses the email service "refuses", for the compose tests.</summary>
    public HashSet<string> RefuseLettersTo { get; } = [];

    public Task<Result> SendLetterAsync(OutgoingLetter letter, CancellationToken ct = default)
    {
        if (RefuseLettersTo.Contains(letter.To.Email))
            return Task.FromResult(Result.Failure(Error.Failure("EMAIL_DELIVERY_FAILED", "the email service refused it.")));
        Sent.Add(("letter", letter.To));
        Letters.Add(letter);
        return Task.FromResult(Result.Success());
    }

    public List<(EmailRecipient To, NoteFusion.Application.Support.SupportFollowUpEmail Email)> SupportFollowUps { get; } = [];

    public Task SendSupportFollowUpAsync(EmailRecipient to, NoteFusion.Application.Support.SupportFollowUpEmail email, CancellationToken ct = default)
    {
        Sent.Add(("SupportFollowUp", to));
        SupportFollowUps.Add((to, email));
        return Task.CompletedTask;
    }

    public List<(EmailRecipient To, NoteFusion.Application.Admin.Advisor.AdvisorFollowUpEmail Email)> AdvisorFollowUps { get; } = [];

    /// <summary>What the next Advisor follow-up answers: success, or a failure such as the quota's hold.</summary>
    public Result AdvisorFollowUpResult { get; set; } = Result.Success();

    public Task<Result> SendAdvisorFollowUpAsync(EmailRecipient to, NoteFusion.Application.Admin.Advisor.AdvisorFollowUpEmail email, CancellationToken ct = default)
    {
        if (AdvisorFollowUpResult.IsFailure)
            return Task.FromResult(AdvisorFollowUpResult);
        Sent.Add(("AdvisorFollowUp", to));
        AdvisorFollowUps.Add((to, email));
        return Task.FromResult(Result.Success());
    }

    public Task SendTranscriptionFailedAsync(EmailRecipient to, bool onPro, CancellationToken ct = default)
    {
        Sent.Add((onPro ? "transcription-failed-pro" : "transcription-failed", to));
        return Task.CompletedTask;
    }

    /// <summary>
    /// The expiry payloads, kept apart from <see cref="Sent"/> because the renew-vs-lapse wording and the
    /// day count are the part worth asserting on — the recipient alone does not distinguish them.
    /// </summary>
    public List<SubscriptionExpiry> Expiring { get; } = [];

    /// <summary>
    /// The receipt payloads, for the same reason: whether a purchase has a renewal date at all is the
    /// difference between a subscription receipt and a lifetime one, and <see cref="Sent"/> cannot show it.
    /// </summary>
    public List<SubscriptionReceipt> Receipts { get; } = [];

    /// <summary>
    /// The reset links, kept because <em>where</em> a reset link points is the security-relevant half of
    /// sending one — the recipient alone cannot show that the destination is ours.
    /// </summary>
    public List<string> ResetUrls { get; } = [];

    /// <summary>
    /// The plaintext verification codes, which is the only place a test can see one: the handler stores
    /// nothing but a hash, so the code that was mailed is otherwise unrecoverable — exactly as intended
    /// in production, and exactly why a test that wants to enter the right code has to read it here.
    /// </summary>
    public List<string> VerificationCodes { get; } = [];

    /// <summary>The founder's outreach notes, with what each said; <see cref="OutreachFails"/> makes delivery fail.</summary>
    public List<(EmailRecipient To, NoteFusion.Application.Outreach.OutreachEmail Email)> Outreach { get; } = [];

    /// <summary>When set, outreach sends report this failure instead of success (and are still recorded).</summary>
    public string? OutreachFails { get; set; }

    /// <summary>When set, outreach sends report exactly this error (e.g. the provider-unavailable one).</summary>
    public NoteFusion.Shared.Results.Error? OutreachError { get; set; }

    public Task<NoteFusion.Shared.Results.Result> SendOutreachAsync(
        EmailRecipient to, NoteFusion.Application.Outreach.OutreachEmail email, CancellationToken ct = default)
    {
        Sent.Add(("outreach", to));
        Outreach.Add((to, email));
        if (OutreachError is { } refused)
            return Task.FromResult(NoteFusion.Shared.Results.Result.Failure(refused));
        return Task.FromResult(OutreachFails is { } error
            ? NoteFusion.Shared.Results.Result.Failure(NoteFusion.Shared.Results.Error.Failure("EMAIL_DELIVERY_FAILED", error))
            : NoteFusion.Shared.Results.Result.Success());
    }

    /// <summary>The offer emails, with what each said and whether it was an admin's test; <see cref="OfferError"/> makes delivery fail.</summary>
    public List<(EmailRecipient To, NoteFusion.Application.Offers.OfferEmailContent Email, bool Test)> Offers { get; } = [];

    /// <summary>When set, offer sends report exactly this error (and are still recorded).</summary>
    public NoteFusion.Shared.Results.Error? OfferError { get; set; }

    public Task<NoteFusion.Shared.Results.Result> SendOfferAsync(
        EmailRecipient to, NoteFusion.Application.Offers.OfferEmailContent email, bool test = false, CancellationToken ct = default)
    {
        Sent.Add((test ? "offer-test" : "offer", to));
        Offers.Add((to, email, test));
        return Task.FromResult(OfferError is { } refused
            ? NoteFusion.Shared.Results.Result.Failure(refused)
            : NoteFusion.Shared.Results.Result.Success());
    }

    /// <summary>The email library templates sent, with what each said and its kind; <see cref="AnnouncementError"/> makes delivery fail.</summary>
    public List<(EmailRecipient To, NoteFusion.Application.Inbox.Templates.AnnouncementEmail Email, NoteFusion.Core.Enums.EmailKind Kind)> Announcements { get; } = [];

    /// <summary>When set, template sends report exactly this error (and are still recorded).</summary>
    public NoteFusion.Shared.Results.Error? AnnouncementError { get; set; }

    public Task<NoteFusion.Shared.Results.Result> SendAnnouncementAsync(
        EmailRecipient to, NoteFusion.Application.Inbox.Templates.AnnouncementEmail email, NoteFusion.Core.Enums.EmailKind kind, CancellationToken ct = default)
    {
        Sent.Add(("announcement", to));
        Announcements.Add((to, email, kind));
        return Task.FromResult(AnnouncementError is { } refused
            ? NoteFusion.Shared.Results.Result.Failure(refused)
            : NoteFusion.Shared.Results.Result.Success());
    }
}

/// <summary>
/// An <see cref="IPushSender"/> that records calls instead of delivering. Same reasoning as
/// <see cref="RecordingEmailSender"/>: pushes are fire-and-forget, so intent is all a handler test can see.
/// </summary>
public sealed class RecordingWebPushSender : IWebPushSender
{
    public List<(Guid UserId, WebPushNotification Notification)> Sent { get; } = [];

    /// <summary>What went to admin consoles (audience "console"), apart from the web app's pushes in <see cref="Sent"/>.</summary>
    public List<(Guid UserId, WebPushNotification Notification)> SentToConsole { get; } = [];

    public Task<WebPushReport> SendAsync(Guid userId, WebPushNotification notification, CancellationToken ct = default, string audience = "app")
    {
        (audience == "console" ? SentToConsole : Sent).Add((userId, notification));
        return Task.FromResult(new WebPushReport(false, 1, 1, 0, 0, 0));
    }
}

public sealed class RecordingPushSender : IPushSender
{
    public List<(IReadOnlyList<Guid> Recipients, PushMessage Message)> Sent { get; } = [];

    public Task SendAsync(
        IReadOnlyList<Guid> recipientUserIds, PushMessage message, CancellationToken ct = default)
    {
        Sent.Add((recipientUserIds, message));
        return Task.CompletedTask;
    }

    /// <summary>Sends to named devices (the practice reminders), with what each was told.</summary>
    public List<(IReadOnlyList<string> Tokens, PushMessage Message)> DeviceSends { get; } = [];

    /// <summary>When set, device sends report this: a failure, or a breaker's refusal (<see cref="PushDelivery.Unavailable"/>).</summary>
    public PushDelivery? DeviceOutcome { get; set; }

    public Task<PushDelivery> SendToDevicesAsync(
        IReadOnlyList<string> tokens, PushMessage message, CancellationToken ct = default)
    {
        DeviceSends.Add((tokens, message));
        return Task.FromResult(DeviceOutcome ?? PushDelivery.Ok(tokens.Count));
    }
}

/// <summary>
/// An <see cref="ICountryResolver"/> that answers whatever a test sets, and null by default — which is the
/// state every account created before geolocation existed is in, and what production answers whenever the
/// lookup is switched off or fails. Defaulting to a country would leave "we do not know" untested, and that
/// is the case the pricing rules have to handle gracefully.
/// </summary>
public sealed class StubCountryResolver : ICountryResolver
{
    public string? Country { get; set; }

    /// <summary>
    /// How many times it was asked. The point of persisting the country is that a returning user costs no
    /// lookup, and only a call count can show that.
    /// </summary>
    public int Calls { get; private set; }

    public Task<string?> ResolveAsync(CancellationToken ct = default)
    {
        Calls++;
        return Task.FromResult(Country);
    }
}

/// <summary>
/// An <see cref="NoteFusion.Application.Support.ISupportPictureStore"/> in memory: the support chat's pictures under the same
/// folder names the R2 store uses, and what was deleted. <see cref="Refuse"/> stands in for a store that is off or unreachable.
/// </summary>
public sealed class RecordingSupportPictureStore : NoteFusion.Application.Support.ISupportPictureStore
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte[]> _files = new();

    public IReadOnlyDictionary<string, byte[]> Files => _files;

    public System.Collections.Concurrent.ConcurrentQueue<string> Deleted { get; } = new();

    public System.Collections.Concurrent.ConcurrentQueue<string> SweptFolders { get; } = new();

    public bool Refuse { get; set; }

    public Task<NoteFusion.Shared.Results.Result<string>> SaveAsync(string folder, byte[] jpeg, CancellationToken ct)
    {
        if (Refuse)
            return Task.FromResult<NoteFusion.Shared.Results.Result<string>>(NoteFusion.Application.Support.SupportErrors.PictureUnavailable);
        var key = $"support/{folder}/{Guid.NewGuid():N}.jpg";
        _files[key] = jpeg;
        return Task.FromResult<NoteFusion.Shared.Results.Result<string>>(key);
    }

    public Task<NoteFusion.Shared.Results.Result<byte[]>> ReadAsync(string key, CancellationToken ct)
        => Task.FromResult<NoteFusion.Shared.Results.Result<byte[]>>(_files.TryGetValue(key, out var jpeg)
            ? jpeg
            : NoteFusion.Application.Support.SupportErrors.PictureNotFound);

    public Task DeleteAsync(IReadOnlyCollection<string> keys, CancellationToken ct)
    {
        foreach (var key in keys)
        {
            Deleted.Enqueue(key);
            _files.TryRemove(key, out _);
        }
        return Task.CompletedTask;
    }

    public Task DeleteFolderAsync(string folder, CancellationToken ct)
    {
        SweptFolders.Enqueue(folder);
        foreach (var key in _files.Keys.Where(k => k.StartsWith($"support/{folder}/", StringComparison.Ordinal)))
            _files.TryRemove(key, out _);
        return Task.CompletedTask;
    }
}
