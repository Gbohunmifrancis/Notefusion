using System.Security.Cryptography;
using NoteFusion.Core.Enums;
using NoteFusion.Core.Seedwork;
using NoteFusion.Core.ValueObjects;
using NoteFusion.Shared.Guards;

namespace NoteFusion.Core.Entities;

/// <summary>
/// A login-capable account (PRD §auth). Encapsulates the login lockout, first-login,
/// and per-device push-token rules. Ids are deterministic from the email so a user's
/// data survives a database reset (SbzFarms pattern, kept for the consumer app).
/// </summary>
public class User : BaseEntity
{
    public const int MaxFailedLoginAttempts = 5;
    public static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(30);

    /// <summary>
    /// Guesses allowed against one verification code before it is burned. A six-digit code is a million
    /// possibilities, which sounds ample until you notice there is no rate limiter in front of the API:
    /// this cap and the resend cooldown are the whole of the brute-force defence.
    /// </summary>
    public const int MaxEmailVerificationAttempts = 5;

    /// <summary>
    /// How long a verification code stays usable. Short enough that a code read from a breached mailbox
    /// months later is worthless, long enough to survive a slow mail provider and a user who switches
    /// apps to find it.
    /// </summary>
    public static readonly TimeSpan EmailVerificationLifetime = TimeSpan.FromMinutes(10);

    /// <summary>
    /// The wait between codes for one address. Registration and resend both mail whoever is named, so
    /// without this the sign-up form is a mail-bombing tool pointed at any address the caller likes.
    /// </summary>
    public static readonly TimeSpan EmailVerificationResendCooldown = TimeSpan.FromSeconds(60);

    /// <summary>
    /// How long after one reset link another is refused. Without it, anyone who knows the address could keep
    /// replacing the owner's link with a new one faster than the owner can open their mail.
    /// </summary>
    public static readonly TimeSpan PasswordResetResendCooldown = TimeSpan.FromMinutes(2);

    /// <summary>How long a reset link works.</summary>
    public static readonly TimeSpan PasswordResetLifetime = TimeSpan.FromHours(1);

    /// <summary>
    /// How long the six-digit reset code works (sent beside the link to a WhatsApp number the account opted in). Shorter
    /// than the link: six digits can be guessed where the link's random token cannot.
    /// </summary>
    public static readonly TimeSpan PasswordResetCodeLifetime = TimeSpan.FromMinutes(15);

    /// <summary>Wrong guesses against one reset code before it is burned.</summary>
    public const int MaxPasswordResetCodeAttempts = 5;

    /// <summary>How long the six-digit code emailed to change a signed-in account's password works.</summary>
    public static readonly TimeSpan PasswordChangeCodeLifetime = TimeSpan.FromMinutes(15);

    /// <summary>Wrong guesses against one password-change code before it is burned.</summary>
    public const int MaxPasswordChangeCodeAttempts = 5;

    /// <summary>
    /// The wait between "you already have an account" notices to one address. Registration answers a
    /// taken address exactly as it answers a new one and mails the owner instead, so this is what stops
    /// the sign-up form being used to fill somebody's inbox.
    /// </summary>
    public static readonly TimeSpan AccountExistsNoticeCooldown = TimeSpan.FromMinutes(15);

    private readonly List<RefreshToken> _refreshTokens = [];
    private readonly List<DeviceToken> _deviceTokens = [];

    private User() { } // EF Core

    public string FullName { get; private set; } = string.Empty;
    public string Email { get; private set; } = string.Empty;

    /// <summary>
    /// The inbox <see cref="Email"/> delivers to (<see cref="Mailbox.Canonical"/>): aliases such as
    /// <c>you+1@gmail.com</c> and <c>y.o.u@gmail.com</c> share one. The free transcriptions are counted per
    /// inbox, so a new alias is not a new allowance. Not unique: accounts made before it existed may share
    /// one, and every one of them keeps working. Null only on rows the startup backfill has not reached yet.
    /// </summary>
    public string? CanonicalEmail { get; private set; }
    public string? PhoneNumber { get; private set; }

    /// <summary>
    /// Null for accounts created through Google — those users never set a password,
    /// and a placeholder hash would misrepresent that as "password login available".
    /// Callers must treat null as "password sign-in is not possible for this account".
    /// </summary>
    public string? PasswordHash { get; private set; }

    /// <summary>The Google <c>sub</c> claim, set once a Google account is linked. Null for password-only users.</summary>
    public string? GoogleId { get; private set; }

    /// <summary>Avatar URL — R2 for uploads, or Google's <c>picture</c> claim on first Google sign-in.</summary>
    public string? ProfilePictureUrl { get; private set; }

    public UserRole Role { get; private set; } = UserRole.User;
    public bool IsActive { get; private set; } = true;
    public bool IsFirstLogin { get; private set; }
    public DateTime? LastLoginAt { get; private set; }
    public int FailedLoginAttempts { get; private set; }
    public DateTime? LockoutEndAt { get; private set; }

    /// <summary>
    /// Every token issued before this moment is refused, access tokens included (they are otherwise good for their 15
    /// minutes): set when an admin says a sign-in to their account was not them.
    /// </summary>
    public DateTime? SessionsEndedAtUtc { get; private set; }

    /// <summary>
    /// When the owner closed the account (the app's or the web's "Delete account"). A closed account is shut out at once
    /// (<see cref="IsActive"/> false, every token refused) but kept for <c>AccountClosure.GraceDays</c>, in which only an
    /// admin can restore it; then it is erased, unless a legal hold keeps it. Null while open.
    /// </summary>
    public DateTime? ClosedAtUtc { get; private set; }

    /// <summary>
    /// When an admin placed a legal hold (a request from the police, a court or a regulator): while set, the account and
    /// its data are never erased, closed or not. Null when there is none.
    /// </summary>
    public DateTime? LegalHoldAtUtc { get; private set; }

    /// <summary>Why the hold was placed, in the admin's words.</summary>
    public string? LegalHoldReason { get; private set; }

    public const int LegalHoldReasonMaxLength = 300;
    public DateTime CreatedAt { get; private set; }

    /// <summary>
    /// Opaque, cryptographically random token issued on a forgot-password request.
    /// Null when no reset is in flight. The hash is stored, not the plaintext, so
    /// a database breach cannot be used to trigger resets.
    /// </summary>
    public string? PasswordResetTokenHash { get; private set; }

    /// <summary>UTC expiry for the current reset token. Null when no token is set.</summary>
    public DateTime? PasswordResetTokenExpiry { get; private set; }

    /// <summary>
    /// SHA-256 of the six-digit reset code sent to the account's WhatsApp (only when it opted in); null otherwise. It
    /// resets the password as the link does, from the same reset page.
    /// </summary>
    public string? PasswordResetCodeHash { get; private set; }

    /// <summary>UTC expiry of the current reset code. Null when none is outstanding.</summary>
    public DateTime? PasswordResetCodeExpiry { get; private set; }

    /// <summary>Wrong guesses against the current reset code; the code is burned at <see cref="MaxPasswordResetCodeAttempts"/>.</summary>
    public int PasswordResetCodeAttempts { get; private set; }

    /// <summary>
    /// SHA-256 of the six-digit code emailed to the account's own inbox before its password may be changed (the
    /// current password alone is not enough: whoever has it could otherwise lock the owner out). Null when none waits.
    /// </summary>
    public string? PasswordChangeCodeHash { get; private set; }

    /// <summary>UTC expiry of the current password-change code. Null when none is outstanding.</summary>
    public DateTime? PasswordChangeCodeExpiry { get; private set; }

    /// <summary>Wrong guesses against the current password-change code; burned at <see cref="MaxPasswordChangeCodeAttempts"/>.</summary>
    public int PasswordChangeCodeAttempts { get; private set; }

    /// <summary>
    /// Whether the address on this account has been proved to belong to whoever signed up. False until
    /// the emailed code is entered, and password sign-in is refused until it is true.
    /// </summary>
    /// <remarks>
    /// Google-created accounts start true: Google has already proved the address, and
    /// <c>GoogleSignInCommand</c> refuses an identity whose email Google itself has not verified.
    /// </remarks>
    public bool EmailVerified { get; private set; }

    /// <summary>
    /// SHA-256 of the current six-digit code, or null when none is outstanding. Hashed for the same
    /// reason the reset token is: a database read must not hand anyone a working code.
    /// </summary>
    public string? EmailVerificationCodeHash { get; private set; }

    /// <summary>UTC expiry of the current code. Null when none is outstanding.</summary>
    public DateTime? EmailVerificationExpiry { get; private set; }

    /// <summary>
    /// Wrong guesses against the current code. Reset when a new code is issued, and the reason a code
    /// can die before its expiry.
    /// </summary>
    public int EmailVerificationAttempts { get; private set; }

    /// <summary>
    /// When the last code was mailed, which is what the resend cooldown is measured from. Kept even
    /// after the code is consumed, so it cannot be reset by verifying and re-registering.
    /// </summary>
    public DateTime? EmailVerificationSentAtUtc { get; private set; }

    /// <summary>
    /// ISO 3166-1 alpha-2 code for where this account was first seen, or null when it could not be
    /// determined. Drives which billing tier the user is offered, so it is stored rather than derived per
    /// request for two reasons: the offer stays put when the user travels, and we keep a record of why a
    /// given person was shown a given price — which matters the first time someone disputes it.
    /// </summary>
    public string? Country { get; private set; }

    /// <summary>
    /// Which client created the account: "web" or "mobile". Null for accounts that predate the field,
    /// which the dashboard reports as unknown rather than guessing.
    /// </summary>
    public string? SignupSource { get; private set; }

    /// <summary>
    /// When we last emailed this account about a Pro checkout it started and did not finish. Null if
    /// never. Throttles the reminder to one per abandoned attempt and at most one a week.
    /// </summary>
    public DateTime? CheckoutReminderSentAtUtc { get; private set; }

    /// <summary>
    /// When we last emailed this account tips after a transcription of theirs failed. Null if never. Claimed by
    /// a conditional update before the send, so the email goes out at most once a day however many fail.
    /// </summary>
    public DateTime? FailedTranscriptionEmailSentAtUtc { get; private set; }

    /// <summary>
    /// When this address was last told that somebody tried to register it again. Null if never. Claimed
    /// with a conditional update by <c>RegisterCommand</c>, which sends at most one per
    /// <see cref="AccountExistsNoticeCooldown"/>.
    /// </summary>
    public DateTime? AccountExistsNoticeSentAtUtc { get; private set; }

    /// <summary>
    /// When this account last made any signed-in request, to the minute. Null if never seen since
    /// presence was recorded. Written by the API's LastSeenMiddleware with a guarded UPDATE rather than
    /// through this entity; <see cref="MarkSeen"/> is for code that already holds the row.
    /// </summary>
    public DateTime? LastSeenAtUtc { get; private set; }

    /// <summary>
    /// A team or test account: kept out of every analytics figure, count and list in the console, like
    /// an admin. For the founders' own accounts and test sign-ups, which are not admins but would
    /// otherwise top the leaderboard and inflate Pro and active counts.
    /// </summary>
    public bool IsInternal { get; private set; }

    public void SetInternal(bool isInternal) => IsInternal = isInternal;

    public void MarkSeen(DateTime utcNow)
    {
        if (LastSeenAtUtc is null || utcNow > LastSeenAtUtc) LastSeenAtUtc = utcNow;
    }


    /// <summary>First value wins, like <see cref="RecordCountry"/>: the source is where the account was born.</summary>
    public void RecordSignupSource(string? source)
    {
        if (SignupSource is not null || string.IsNullOrWhiteSpace(source)) return;
        var s = source.Trim().ToLowerInvariant();
        if (s is "web" or "mobile") SignupSource = s;
    }

    /// <summary>
    /// How this account likes to practise (<c>Application/Practice</c>): null until the singer picks one on the
    /// Practice screen, and changeable any time. A style, not an age.
    /// </summary>
    public PracticeTrack? PracticeTrack { get; private set; }

    /// <param name="track">The style chosen.</param>
    /// <param name="utcNow">
    /// When; the first choice starts the practice reminders' schedule (<see cref="PracticeRemindersSinceUtc"/>), since
    /// choosing a track turns them on for someone who has not practised yet.
    /// </param>
    public void ChoosePracticeTrack(PracticeTrack track, DateTime? utcNow = null)
    {
        if (PracticeTrack is null && utcNow is { } now)
            PracticeRemindersSinceUtc ??= now;
        PracticeTrack = track;
    }

    /// <summary>
    /// The lowest note the singer held comfortably (MIDI), read by the range finder (<c>POST /api/practice/range</c>);
    /// null until measured. Measured, never scored: it guides, it marks nothing.
    /// </summary>
    public int? VoiceRangeLowMidi { get; private set; }

    /// <summary>The highest note the singer held comfortably (MIDI); null until measured.</summary>
    public int? VoiceRangeHighMidi { get; private set; }

    /// <summary>
    /// Keeps one end of the singer's range as just measured. A reading that meets or crosses the other end clears that
    /// end (it is measured again), so the range kept is always low below high.
    /// </summary>
    public void MeasureVoiceRange(bool low, int midi)
    {
        Guard.InRange(midi, 0, 127);
        if (low)
        {
            VoiceRangeLowMidi = midi;
            if (VoiceRangeHighMidi <= midi)
                VoiceRangeHighMidi = null;
        }
        else
        {
            VoiceRangeHighMidi = midi;
            if (VoiceRangeLowMidi >= midi)
                VoiceRangeLowMidi = null;
        }
    }

    /// <summary>
    /// Practice placed in the singer's range (<c>Application/Practice/VoiceFit</c>): once both ends are measured, the
    /// path's drills and the modes' exercises come in keys whose notes the range holds. On unless the singer turns it off.
    /// </summary>
    public bool PracticeInRange { get; private set; } = true;

    /// <summary>
    /// "Learn my part" starts on the part the range suggests (<see cref="VoiceRangeLowMidi"/>…): the clients read it and
    /// choose that part where none is remembered. Off unless the singer turns it on.
    /// </summary>
    public bool LearnPartFromRange { get; private set; }

    /// <summary>
    /// "Help improve NoteFusion": while on, this account's recordings are held a short while after they are sent and kept a
    /// month when its owner says a result was off or close, for the engine's private test set (<see cref="EngineSample"/>).
    /// On unless its owner turns it off (<see cref="HelpImproveChangedAtUtc"/> says they chose); turning it off deletes what was kept.
    /// </summary>
    public bool HelpImprove { get; private set; } = true;

    public DateTime? HelpImproveChangedAtUtc { get; private set; }

    public void SetHelpImprove(bool on, DateTime utcNow)
    {
        if (HelpImprove == on)
            return;
        HelpImprove = on;
        HelpImproveChangedAtUtc = utcNow;
    }

    /// <summary>
    /// "Tips for you" turned off by its owner: Home's one suggestion card (<c>GET /api/me/tip</c>) is then never offered,
    /// on the phone or the web. Off is the stored word so every account that never chose has them on.
    /// </summary>
    public bool TipsOff { get; private set; }

    public void SetTips(bool on) => TipsOff = !on;

    /// <summary>The range card's two switches; a null leaves that one as it is.</summary>
    public void SetRangeSettings(bool? practiceInRange, bool? learnPartFromRange)
    {
        PracticeInRange = practiceInRange ?? PracticeInRange;
        LearnPartFromRange = learnPartFromRange ?? LearnPartFromRange;
    }

    // ── Practice reminders (Application/Practice/Reminders) ─────────────────

    /// <summary>
    /// The IANA zone (or fixed offset) the account's clients last sent as <c>X-Time-Zone</c>, written when it
    /// changes. The practice reminder sweep reads the singer's day and hour in it; null reads as Africa/Lagos.
    /// </summary>
    public string? TimeZone { get; private set; }

    /// <summary>
    /// The practice reminder switch as the singer set it; null when they never touched it, which means on once
    /// they have practised or chosen a track (<c>PracticeReminderRules.IsOn</c>).
    /// </summary>
    public bool? PracticeRemindersOn { get; private set; }

    /// <summary>The local hour of the day's reminder, 8–21; null means the default, 19:00.</summary>
    public int? PracticeReminderHour { get; private set; }

    /// <summary>The phone app's notification sound switch, synced; null means on. Off sends reminders silently.</summary>
    public bool? PracticeReminderSound { get; private set; }

    /// <summary>
    /// When reminders were last started: switched on, or a track first chosen. A lapsed (or never started) singer's
    /// decaying schedule counts from this or their last practice, whichever is later.
    /// </summary>
    public DateTime? PracticeRemindersSinceUtc { get; private set; }

    /// <summary>Changes what is given, leaves the rest. Switching reminders on restarts their schedule.</summary>
    public void SetPracticeReminders(bool? enabled, int? hour, bool? sound, DateTime utcNow)
    {
        if (enabled is { } on)
        {
            if (on && PracticeRemindersOn != true)
                PracticeRemindersSinceUtc = utcNow;
            PracticeRemindersOn = on;
        }
        if (hour is { } h)
            PracticeReminderHour = h;
        if (sound is { } s)
            PracticeReminderSound = s;
    }

    /// <summary>
    /// When this free account used its one four-part harmony: the taste of the Pro feature that most
    /// often sends people to the plans. Null while it is still available. Pro accounts never spend it.
    /// </summary>
    public DateTime? FreeHarmonyUsedAtUtc { get; private set; }

    /// <summary>Spends the free harmony; false when it was already spent, so it is used exactly once.</summary>
    public bool UseFreeHarmony(DateTime utcNow)
    {
        if (FreeHarmonyUsedAtUtc is not null) return false;
        FreeHarmonyUsedAtUtc = utcNow;
        return true;
    }

    // ── Referrals (Application/Referrals) ──────────────────────────────

    /// <summary>An invite code is eight letters and numbers (see <c>ReferralRewards</c>).</summary>
    public const int ReferralCodeLength = 8;

    /// <summary>
    /// This account's invite code: the eight letters and numbers a singer shares, so a choir member who
    /// signs up with it is counted as theirs. Null until the account first opens its referrals (the status
    /// query mints one then), so accounts made before referrals existed get one without a backfill.
    /// </summary>
    public string? ReferralCode { get; private set; }

    /// <summary>
    /// The account whose invite code this account signed up with. Null for everyone who came another way.
    /// Set once, at sign-up, and never changed: one account can only ever have been invited by one person.
    /// </summary>
    public Guid? ReferredByUserId { get; private set; }

    /// <summary>
    /// When this invited account was counted as a real person towards its referrer's rewards (every
    /// <c>ReferralRewards.PeoplePerWeek</c> counted people earn a free week of Pro, and the choir's month counts them too).
    /// Null while not counted: counting waits <c>ReferralChecks.WaitDays</c> after sign-up and for every check to pass, and
    /// this is the claim that stops a second run counting it again.
    /// </summary>
    public DateTime? ReferralCountedAtUtc { get; private set; }

    /// <summary>
    /// When this invited account's first transcription that counted finished (a first finish, charged, not a stand-in
    /// preview or a low-accuracy pass). One of the checks before the account counts towards its referrer.
    /// </summary>
    public DateTime? ReferralTranscribedAtUtc { get; private set; }

    /// <summary>
    /// True for an invited account counted before the rule of ten: its referrer was already paid a week for it alone, so it
    /// still counts towards the choir's month but not towards another week.
    /// </summary>
    public bool ReferralPaidOnOldRule { get; private set; }

    /// <summary>The longest reason an admin can give for freezing an account's invite code.</summary>
    public const int ReferralFrozenReasonMaxLength = 300;

    /// <summary>
    /// When an admin froze this account's invite code. While frozen, no one new is attributed to it, none of its invited
    /// accounts is counted and no week is paid; unfreezing lets those still inside their window be counted again.
    /// </summary>
    public DateTime? ReferralFrozenAtUtc { get; private set; }

    /// <summary>Why the code was frozen, as the admin wrote it.</summary>
    public string? ReferralFrozenReason { get; private set; }

    /// <summary>Takes the invite code minted for this account.</summary>
    public void SetReferralCode(string code) => ReferralCode = Guard.NotNullOrWhiteSpace(code);

    /// <summary>
    /// Records who invited this account. First wins, and an account cannot be its own referrer: a second
    /// call, or the account's own id, leaves the first attribution standing. Returns false when nothing changed.
    /// </summary>
    public bool AttributeReferral(Guid referrerUserId)
    {
        if (ReferredByUserId is not null || referrerUserId == Id) return false;
        ReferredByUserId = referrerUserId;
        return true;
    }

    /// <summary>Counts this invited account towards its referrer; false when it was already counted.</summary>
    public bool MarkReferralCounted(DateTime utcNow)
    {
        if (ReferralCountedAtUtc is not null) return false;
        ReferralCountedAtUtc = utcNow;
        return true;
    }

    /// <summary>Notes this invited account's first transcription that counted; false when one was already noted.</summary>
    public bool MarkReferralTranscribed(DateTime utcNow)
    {
        if (ReferralTranscribedAtUtc is not null) return false;
        ReferralTranscribedAtUtc = utcNow;
        return true;
    }

    /// <summary>Freezes this account's invite code; false when it was already frozen.</summary>
    public bool FreezeReferrals(string reason, DateTime utcNow)
    {
        if (ReferralFrozenAtUtc is not null) return false;
        ReferralFrozenAtUtc = utcNow;
        ReferralFrozenReason = Guard.NotNullOrWhiteSpace(reason);
        return true;
    }

    /// <summary>Unfreezes this account's invite code; false when it was not frozen.</summary>
    public bool UnfreezeReferrals()
    {
        if (ReferralFrozenAtUtc is null) return false;
        ReferralFrozenAtUtc = null;
        ReferralFrozenReason = null;
        return true;
    }

    public IReadOnlyCollection<RefreshToken> RefreshTokens => _refreshTokens.AsReadOnly();
    public IReadOnlyCollection<DeviceToken> DeviceTokens => _deviceTokens.AsReadOnly();

    /// <summary>Generates a deterministic GUID from the normalized email so user IDs persist across database resets.</summary>
    public static Guid GenerateDeterministicId(string email)
    {
        var normalized = NormalizeEmail(email);
        using var md5 = System.Security.Cryptography.MD5.Create();
        var hash = md5.ComputeHash(System.Text.Encoding.UTF8.GetBytes(normalized));
        return new Guid(hash);
    }

    /// <summary>Creates the seeded admin (used only from the database seeder).</summary>
    public static User CreateAdmin(string fullName, string email, string passwordHash, DateTime utcNow)
        => new()
        {
            Id = GenerateDeterministicId(email),
            FullName = Guard.NotNullOrWhiteSpace(fullName),
            Email = NormalizeEmail(email),
            CanonicalEmail = Mailbox.Canonical(NormalizeEmail(email)),
            PasswordHash = Guard.NotNullOrWhiteSpace(passwordHash),
            Role = UserRole.Admin,
            IsActive = true,
            IsFirstLogin = false,
            // Nobody is going to mail the seeded admin a code, and an admin locked out of the console
            // is a deploy that cannot be administered.
            EmailVerified = true,
            CreatedAt = utcNow
        };

    /// <summary>Creates a regular user during sign-up.</summary>
    public static User Create(string fullName, string email, string passwordHash, DateTime utcNow)
        => new()
        {
            Id = GenerateDeterministicId(email),
            FullName = Guard.NotNullOrWhiteSpace(fullName),
            Email = NormalizeEmail(email),
            CanonicalEmail = Mailbox.Canonical(NormalizeEmail(email)),
            PasswordHash = Guard.NotNullOrWhiteSpace(passwordHash),
            Role = UserRole.User,
            IsActive = true,
            IsFirstLogin = false,
            // Unverified, and no tokens are issued until it is: anyone can type any address into a
            // sign-up form, so until the code comes back this account is only a claim.
            EmailVerified = false,
            CreatedAt = utcNow
        };

    /// <summary>
    /// Creates a user from a validated Google identity. No password is set, so
    /// <see cref="PasswordHash"/> stays null until the user explicitly sets one.
    /// </summary>
    public static User CreateFromGoogle(
        string fullName, string email, string googleId, string? profilePictureUrl, DateTime utcNow)
        => new()
        {
            Id = GenerateDeterministicId(email),
            FullName = Guard.NotNullOrWhiteSpace(fullName),
            Email = NormalizeEmail(email),
            CanonicalEmail = Mailbox.Canonical(NormalizeEmail(email)),
            GoogleId = Guard.NotNullOrWhiteSpace(googleId),
            ProfilePictureUrl = profilePictureUrl,
            Role = UserRole.User,
            IsActive = true,
            IsFirstLogin = false,
            // Google proved the address, and the caller has already refused any identity Google itself
            // marks unverified. Mailing a code to confirm what an identity provider just confirmed
            // would be a step with nothing behind it.
            EmailVerified = true,
            CreatedAt = utcNow
        };

    /// <summary>
    /// Grants this account the administrator role. Separate from <see cref="CreateAdmin"/>, which only
    /// covers the account that does not exist yet: an admin is often someone who already signed up as a
    /// user, and re-creating them would orphan their transcriptions. Returns false when the account was
    /// already an admin, so the caller can avoid a pointless write.
    /// </summary>
    public bool PromoteToAdmin()
    {
        if (Role == UserRole.Admin) return false;

        Role = UserRole.Admin;
        return true;
    }

    /// <summary>
    /// Removes the administrator role, pairing with <see cref="PromoteToAdmin"/>. Returns false when the
    /// account was not an admin, so a repeated click costs no write.
    /// </summary>
    /// <remarks>
    /// Nothing here stops the last admin demoting themselves out of the console — that is a rule about the
    /// whole set of accounts, which this entity cannot see, so the command layer holds it.
    /// </remarks>
    public bool DemoteFromAdmin()
    {
        if (Role == UserRole.User) return false;

        Role = UserRole.User;
        return true;
    }

    /// <summary>
    /// Bars the account from signing in. Returns false when it was already suspended.
    /// </summary>
    /// <remarks>
    /// This one flag is the whole enforcement: login, Google sign-in and refresh all already refuse an
    /// inactive account. What it does <em>not</em> do is invalidate an access token already in the user's
    /// hands — those are self-contained JWTs, valid until they expire — so a caller that means "cut this
    /// account off" must also revoke the refresh tokens, and whatever tells the operator it worked has to
    /// name that remaining window rather than imply an instant cut-off.
    /// </remarks>
    public bool Suspend()
    {
        if (!IsActive) return false;

        IsActive = false;
        return true;
    }

    /// <summary>Restores a suspended account. Returns false when it was already active.</summary>
    /// <remarks>
    /// Sign-in works again immediately; the revoked refresh tokens are not resurrected, so every device
    /// signs in once more. That is the honest outcome — an un-revoked token is one an attacker may have
    /// taken a copy of.
    /// </remarks>
    public bool Reactivate()
    {
        if (IsActive) return false;

        IsActive = true;
        return true;
    }

    /// <summary>
    /// Links a Google account to an existing password account, so both routes reach the
    /// same user. Callers must have confirmed Google verified the email first — linking on
    /// an unverified email would let anyone claiming that address take over the account.
    /// </summary>
    /// <remarks>
    /// Google's assurance also verifies the address here. The discarded password is the part worth
    /// explaining: a password on an <em>unverified</em> account was chosen by whoever typed the address
    /// into the sign-up form, who may not be the person now proving they own it. Keeping it would leave
    /// that stranger a working credential on someone else's account, so the account becomes Google-only
    /// until its real owner sets a password through the reset flow.
    /// </remarks>
    public void LinkGoogleAccount(string googleId)
    {
        GoogleId = Guard.NotNullOrWhiteSpace(googleId);

        if (!EmailVerified)
        {
            PasswordHash = null;
        }

        EmailVerified = true;

        // A code still waiting from the sign-up form must not outlive the verification Google just gave: it
        // was mailed to whoever typed the address, and a correct guess would sign them in to this account.
        EmailVerificationCodeHash = null;
        EmailVerificationExpiry = null;
    }

    /// <summary>Adopts Google's avatar only when the user has no picture of their own to lose.</summary>
    public void SetProfilePictureIfMissing(string? url)
    {
        if (string.IsNullOrWhiteSpace(ProfilePictureUrl))
        {
            ProfilePictureUrl = url;
        }
    }

    /// <summary>Replaces the avatar (R2 upload, or null to clear it).</summary>
    public void SetProfilePicture(string? url) => ProfilePictureUrl = url;

    /// <summary>
    /// Records where this account was first observed, once. First observation wins on purpose: it makes
    /// this safe to call on every sign-in — which is what backfills accounts created before we resolved
    /// countries at all, and accounts whose lookup failed the first time — while guaranteeing a user who
    /// travels, or who signs in over a VPN, is never silently re-priced. Blank or malformed input is
    /// ignored rather than stored: "unknown" and "wrong" are not the same, and only the first is safe.
    /// Returns true when the value was actually taken, so a caller can skip a pointless write.
    /// </summary>
    public bool RecordCountry(string? isoAlpha2)
    {
        if (Country is not null) return false;

        var code = isoAlpha2?.Trim().ToUpperInvariant();
        if (code is null || code.Length != 2 || !code.All(char.IsAsciiLetterUpper)) return false;

        Country = code;
        return true;
    }

    public bool IsLockedOut(DateTime utcNow) => LockoutEndAt.HasValue && LockoutEndAt.Value > utcNow;

    public void RecordSuccessfulLogin(DateTime utcNow)
    {
        FailedLoginAttempts = 0;
        LockoutEndAt = null;
        LastLoginAt = utcNow;
    }

    /// <summary>
    /// A session refreshed its tokens. Only the time is recorded: a refresh proves nothing about the password,
    /// so it must not clear failed attempts or lift a lockout someone else's guessing set.
    /// </summary>
    public void RecordSessionRefresh(DateTime utcNow) => LastLoginAt = utcNow;

    /// <summary>Increments the failed-attempt counter and locks the account once the threshold is hit.</summary>
    public void RecordFailedLogin(DateTime utcNow)
    {
        FailedLoginAttempts++;
        if (FailedLoginAttempts >= MaxFailedLoginAttempts)
        {
            LockoutEndAt = utcNow.Add(LockoutDuration);
            FailedLoginAttempts = 0;
        }
    }

    /// <summary>Ends every session at once: no token issued before <paramref name="utcNow"/> is accepted again.</summary>
    public void EndSessions(DateTime utcNow) => SessionsEndedAtUtc = utcNow;

    /// <summary>
    /// Closes the account at its owner's request: shut out at once (inactive, every token issued before now refused) and
    /// kept until it is erased or an admin restores it. False when it was closed already.
    /// </summary>
    public bool Close(DateTime utcNow)
    {
        if (ClosedAtUtc is not null) return false;
        ClosedAtUtc = utcNow;
        IsActive = false;
        SessionsEndedAtUtc = utcNow;
        return true;
    }

    /// <summary>
    /// An admin's restore of a closed account: open and able to sign in again (its old sessions stay ended). False when it
    /// was not closed.
    /// </summary>
    public bool Restore()
    {
        if (ClosedAtUtc is null) return false;
        ClosedAtUtc = null;
        IsActive = true;
        return true;
    }

    /// <summary>Places a legal hold, or replaces its reason. While held the account is never erased.</summary>
    public void PlaceLegalHold(string reason, DateTime utcNow)
    {
        var why = Guard.NotNullOrWhiteSpace(reason).Trim();
        LegalHoldReason = why.Length > LegalHoldReasonMaxLength ? why[..LegalHoldReasonMaxLength] : why;
        LegalHoldAtUtc ??= utcNow;
    }

    /// <summary>Lifts the legal hold. False when there was none.</summary>
    public bool LiftLegalHold()
    {
        if (LegalHoldAtUtc is null) return false;
        LegalHoldAtUtc = null;
        LegalHoldReason = null;
        return true;
    }

    public void ChangePassword(string newPasswordHash, DateTime utcNow)
    {
        PasswordHash = Guard.NotNullOrWhiteSpace(newPasswordHash);
        IsFirstLogin = false;

        // A reset link sent before this change must not be able to overwrite the password just chosen.
        PasswordResetTokenHash = null;
        PasswordResetTokenExpiry = null;
        ClearPasswordResetCode();
        ClearPasswordChangeCode();
    }

    /// <summary>Stores the hash of a fresh password-change code, valid for <see cref="PasswordChangeCodeLifetime"/>.</summary>
    public void SetPasswordChangeCode(string codeHash, DateTime utcNow)
    {
        PasswordChangeCodeHash = Guard.NotNullOrWhiteSpace(codeHash);
        PasswordChangeCodeExpiry = utcNow.Add(PasswordChangeCodeLifetime);
        PasswordChangeCodeAttempts = 0;
    }

    /// <summary>No password-change code outstanding.</summary>
    public void ClearPasswordChangeCode()
    {
        PasswordChangeCodeHash = null;
        PasswordChangeCodeExpiry = null;
        PasswordChangeCodeAttempts = 0;
    }

    /// <summary>
    /// Spends the password-change code when <paramref name="codeHash"/> matches it. False for a code that is wrong,
    /// expired, burned or absent, one answer for all four; a wrong one counts, and the
    /// <see cref="MaxPasswordChangeCodeAttempts"/>th burns it.
    /// </summary>
    public bool SpendPasswordChangeCode(string codeHash, DateTime utcNow)
    {
        if (PasswordChangeCodeHash is null
            || PasswordChangeCodeExpiry is null
            || PasswordChangeCodeExpiry.Value < utcNow
            || PasswordChangeCodeAttempts >= MaxPasswordChangeCodeAttempts)
            return false;

        if (!CryptographicOperations.FixedTimeEquals(
                System.Text.Encoding.ASCII.GetBytes(PasswordChangeCodeHash), System.Text.Encoding.ASCII.GetBytes(codeHash)))
        {
            PasswordChangeCodeAttempts++;
            return false;
        }

        ClearPasswordChangeCode();
        return true;
    }

    /// <summary>
    /// Stores a hashed reset token valid for one hour. The caller supplies the hash;
    /// the plaintext is returned to the user via email and never persisted.
    /// </summary>
    public void SetPasswordResetToken(string tokenHash, DateTime utcNow)
    {
        PasswordResetTokenHash = Guard.NotNullOrWhiteSpace(tokenHash);
        PasswordResetTokenExpiry = utcNow.Add(PasswordResetLifetime);
        // A code sent with an earlier link goes with it; the caller issues a new one beside this link when it sends one.
        ClearPasswordResetCode();
    }

    /// <summary>Whether a reset link went out within <see cref="PasswordResetResendCooldown"/>.</summary>
    public bool PasswordResetRecentlySent(DateTime utcNow)
        => PasswordResetTokenHash is not null
            && PasswordResetTokenExpiry is { } expiry
            && expiry - utcNow > PasswordResetLifetime - PasswordResetResendCooldown;

    /// <summary>
    /// Verifies the token hash, resets the password, and invalidates the token.
    /// Returns false when the token does not match or has expired.
    /// </summary>
    public bool ConsumePasswordResetToken(string tokenHash, string newPasswordHash, DateTime utcNow)
    {
        if (PasswordResetTokenHash is null
            || PasswordResetTokenExpiry is null
            || PasswordResetTokenExpiry.Value < utcNow
            || PasswordResetTokenHash != tokenHash)
        {
            return false;
        }

        PasswordHash = Guard.NotNullOrWhiteSpace(newPasswordHash);
        PasswordResetTokenHash = null;
        PasswordResetTokenExpiry = null;
        ClearPasswordResetCode();
        IsFirstLogin = false;

        // The mailbox's owner chose a new password, so a lockout someone else's guesses set on the old one
        // no longer stands between them and it.
        FailedLoginAttempts = 0;
        LockoutEndAt = null;

        // Receiving the reset link proves the mailbox, which is the same thing the six-digit code
        // proves — so an account that resets its password is verified by that alone. Without this, a
        // new user who never entered their code and then reset their password would be left resetting
        // it forever: the new password works, and login still refuses them.
        EmailVerified = true;
        EmailVerificationCodeHash = null;
        EmailVerificationExpiry = null;
        return true;
    }

    /// <summary>
    /// Stores the hash of a six-digit reset code, valid for <see cref="PasswordResetCodeLifetime"/>, with a fresh count of
    /// guesses. Issued beside a reset link (<see cref="SetPasswordResetToken"/>), never alone.
    /// </summary>
    public void SetPasswordResetCode(string codeHash, DateTime utcNow)
    {
        PasswordResetCodeHash = Guard.NotNullOrWhiteSpace(codeHash);
        PasswordResetCodeExpiry = utcNow.Add(PasswordResetCodeLifetime);
        PasswordResetCodeAttempts = 0;
    }

    /// <summary>No reset code outstanding (a new link went without one, its message did not go, or a password was set).</summary>
    public void ClearPasswordResetCode()
    {
        PasswordResetCodeHash = null;
        PasswordResetCodeExpiry = null;
        PasswordResetCodeAttempts = 0;
    }

    /// <summary>
    /// Checks a reset code and, on a match, sets the new password: the code and the link are both spent, and the lockout
    /// lifted, as with the link. False for a code that is wrong, expired, burned or absent, one answer for all four; a
    /// wrong one counts, and the <see cref="MaxPasswordResetCodeAttempts"/>th burns the code.
    /// </summary>
    /// <remarks>
    /// Unlike the link it does not mark the address verified: the code went to WhatsApp, which proves the phone, not the inbox.
    /// </remarks>
    public bool ConsumePasswordResetCode(string codeHash, string newPasswordHash, DateTime utcNow)
    {
        if (PasswordResetCodeHash is null
            || PasswordResetCodeExpiry is null
            || PasswordResetCodeExpiry.Value < utcNow
            || PasswordResetCodeAttempts >= MaxPasswordResetCodeAttempts)
        {
            return false;
        }

        if (!string.Equals(PasswordResetCodeHash, codeHash, StringComparison.Ordinal))
        {
            PasswordResetCodeAttempts++;
            if (PasswordResetCodeAttempts >= MaxPasswordResetCodeAttempts)
            {
                PasswordResetCodeHash = null;
                PasswordResetCodeExpiry = null;
            }

            return false;
        }

        PasswordHash = Guard.NotNullOrWhiteSpace(newPasswordHash);
        PasswordResetTokenHash = null;
        PasswordResetTokenExpiry = null;
        ClearPasswordResetCode();
        IsFirstLogin = false;
        FailedLoginAttempts = 0;
        LockoutEndAt = null;
        return true;
    }

    /// <summary>
    /// Stores the hash of a freshly minted verification code and starts its clock. The caller supplies
    /// the hash; the six digits themselves are emailed and never persisted.
    /// </summary>
    /// <remarks>
    /// Resets the attempt counter, because the guesses were spent against the old code — carrying them
    /// forward would mean a user who mistyped twice gets three tries on a code they have only just
    /// received. <see cref="EmailVerificationSentAtUtc"/> is what the resend cooldown reads.
    /// </remarks>
    public void SetEmailVerificationCode(string codeHash, DateTime utcNow)
    {
        EmailVerificationCodeHash = Guard.NotNullOrWhiteSpace(codeHash);
        EmailVerificationExpiry = utcNow.Add(EmailVerificationLifetime);
        EmailVerificationAttempts = 0;
        EmailVerificationSentAtUtc = utcNow;
    }

    /// <summary>
    /// Whether enough time has passed since the last code to send another. False means the caller should
    /// silently do nothing — telling an anonymous caller they are on cooldown would confirm the address
    /// is registered.
    /// </summary>
    public bool CanResendEmailVerification(DateTime utcNow)
        => EmailVerificationSentAtUtc is null
            || utcNow - EmailVerificationSentAtUtc.Value >= EmailVerificationResendCooldown;

    /// <summary>
    /// Checks a code and, on a match, marks the address verified. Returns false for a code that is
    /// wrong, expired, exhausted, or absent — one answer for all four, so the caller cannot leak which.
    /// </summary>
    /// <remarks>
    /// A miss increments the attempt counter and, on reaching
    /// <see cref="MaxEmailVerificationAttempts"/>, destroys the code outright. Merely refusing further
    /// guesses would leave a live code sitting there for the ten minutes an attacker needs to request a
    /// resend and keep going; burning it forces them back through the cooldown for every five tries.
    /// </remarks>
    public bool ConsumeEmailVerificationCode(string codeHash, DateTime utcNow)
    {
        // A verified address has nothing left to prove; a code that somehow outlived verification is not a way in.
        if (EmailVerified
            || EmailVerificationCodeHash is null
            || EmailVerificationExpiry is null
            || EmailVerificationExpiry.Value < utcNow
            || EmailVerificationAttempts >= MaxEmailVerificationAttempts)
        {
            return false;
        }

        if (EmailVerificationCodeHash != codeHash)
        {
            EmailVerificationAttempts++;
            if (EmailVerificationAttempts >= MaxEmailVerificationAttempts)
            {
                EmailVerificationCodeHash = null;
                EmailVerificationExpiry = null;
            }

            return false;
        }

        EmailVerified = true;
        EmailVerificationCodeHash = null;
        EmailVerificationExpiry = null;
        EmailVerificationAttempts = 0;
        return true;
    }

    /// <summary>Self-service profile update (name + optional phone). Email and role are not user-editable.</summary>
    public void UpdateProfile(string fullName, string? phoneNumber)
    {
        FullName = Guard.NotNullOrWhiteSpace(fullName);
        PhoneNumber = phoneNumber;
    }

    /// <summary>
    /// Sets <see cref="CanonicalEmail"/> from <see cref="Email"/>, for rows made before the column existed.
    /// Returns false when it already held that value, so a backfill can skip the write.
    /// </summary>
    public bool RefreshCanonicalEmail()
    {
        var canonical = Mailbox.Canonical(Email);
        if (CanonicalEmail == canonical) return false;
        CanonicalEmail = canonical;
        return true;
    }

    public void AddRefreshToken(RefreshToken token) => _refreshTokens.Add(token);

    /// <summary>Registers or refreshes a device push token (expo push token, PRD §push).</summary>
    /// <param name="appBuild">
    /// The build this device is running. Re-registration is how the server learns a device has
    /// updated, so this is recorded on the refresh path too, not only on first registration.
    /// </param>
    /// <param name="serverReminders">
    /// Whether the app's code on this device takes its practice reminders from the server (and has stopped
    /// scheduling its own); see <see cref="DeviceToken.ServerReminders"/>.
    /// </param>
    public void RegisterDeviceToken(
        string tokenValue, string platform, int appBuild, DateTime utcNow, bool serverReminders = false, bool tipPushes = false,
        bool tipWhatsApp = false)
    {
        var existing = _deviceTokens.FirstOrDefault(t => t.Token == tokenValue);
        if (existing is not null)
        {
            existing.ReportBuild(appBuild, utcNow, serverReminders, tipPushes, tipWhatsApp);
            return;
        }

        _deviceTokens.Add(DeviceToken.Create(Id, tokenValue, platform, appBuild, utcNow, serverReminders, tipPushes, tipWhatsApp));
    }

    /// <summary>
    /// Drops a device push token, so the server stops sending to it. Deleting rather than
    /// flagging keeps <see cref="DeviceToken"/> a plain record of "somewhere we can reach you":
    /// the client re-registers whenever the user turns notifications back on.
    /// </summary>
    /// <returns><c>true</c> when a token was removed; <c>false</c> when there was nothing to remove.</returns>
    public bool RemoveDeviceToken(string tokenValue)
    {
        var existing = _deviceTokens.FirstOrDefault(t => t.Token == tokenValue);
        if (existing is null)
            return false;

        _deviceTokens.Remove(existing);
        return true;
    }

    private static string NormalizeEmail(string email) => Guard.NotNullOrWhiteSpace(email).Trim().ToLowerInvariant();
}
