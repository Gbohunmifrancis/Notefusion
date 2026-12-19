using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Entities.Billing;

namespace NoteFusion.Infrastructure.Persistence;

/// <summary>
/// EF Core context backing <see cref="IApplicationDbContext"/>. Entity configurations live in
/// <c>Persistence/Configurations</c> and are applied from this assembly. PostgreSQL via Npgsql.
/// </summary>
public sealed class ApplicationDbContext : DbContext, IApplicationDbContext
{
    public ApplicationDbContext(DbContextOptions<ApplicationDbContext> options) : base(options) { }

    public DbSet<User> Users => Set<User>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<DeviceToken> DeviceTokens => Set<DeviceToken>();
    public DbSet<AdminPhoneKey> AdminPhoneKeys => Set<AdminPhoneKey>();
    public DbSet<AdminTrustedBrowser> AdminTrustedBrowsers => Set<AdminTrustedBrowser>();
    public DbSet<AdminConsoleOwner> AdminConsoleOwners => Set<AdminConsoleOwner>();
    public DbSet<AdminSignIn> AdminSignIns => Set<AdminSignIn>();
    public DbSet<AdminSession> AdminSessions => Set<AdminSession>();
    public DbSet<BlockedAddress> BlockedAddresses => Set<BlockedAddress>();
    public DbSet<SupportConversation> SupportConversations => Set<SupportConversation>();
    public DbSet<SupportMessage> SupportMessages => Set<SupportMessage>();
    public DbSet<AdminSeen> AdminSeen => Set<AdminSeen>();
    public DbSet<ServiceIncident> ServiceIncidents => Set<ServiceIncident>();
    public DbSet<MetaAdClick> MetaAdClicks => Set<MetaAdClick>();
    public DbSet<MetaConversion> MetaConversions => Set<MetaConversion>();
    public DbSet<WebPushSubscription> WebPushSubscriptions => Set<WebPushSubscription>();
    public DbSet<Transcription> Transcriptions => Set<Transcription>();
    public DbSet<TranscriptionJob> TranscriptionJobs => Set<TranscriptionJob>();
    public DbSet<TrialDevice> TrialDevices => Set<TrialDevice>();
    public DbSet<PreviewJob> PreviewJobs => Set<PreviewJob>();
    public DbSet<WebEvent> WebEvents => Set<WebEvent>();
    public DbSet<AppEvent> AppEvents => Set<AppEvent>();
    public DbSet<UserActivity> UserActivities => Set<UserActivity>();
    public DbSet<AccountDevice> AccountDevices => Set<AccountDevice>();
    public DbSet<SharedDeviceFlag> SharedDeviceFlags => Set<SharedDeviceFlag>();
    public DbSet<AutoSuspension> AutoSuspensions => Set<AutoSuspension>();
    public DbSet<TranscriptionLog> TranscriptionLogs => Set<TranscriptionLog>();
    public DbSet<UserFeedback> UserFeedback => Set<UserFeedback>();
    public DbSet<FolderShare> FolderShares => Set<FolderShare>();
    public DbSet<Choir> Choirs => Set<Choir>();
    public DbSet<ChoirMember> ChoirMembers => Set<ChoirMember>();
    public DbSet<ReferralWeek> ReferralWeeks => Set<ReferralWeek>();
    public DbSet<PracticePrize> PracticePrizes => Set<PracticePrize>();

    public DbSet<Plan> Plans => Set<Plan>();
    public DbSet<PaymentTransaction> PaymentTransactions => Set<PaymentTransaction>();
    public DbSet<CheckoutExit> CheckoutExits => Set<CheckoutExit>();
    public DbSet<LedgerEntry> LedgerEntries => Set<LedgerEntry>();
    public DbSet<Subscription> Subscriptions => Set<Subscription>();
    public DbSet<WebhookEvent> WebhookEvents => Set<WebhookEvent>();

    public DbSet<AdminAuditLog> AdminAuditLogs => Set<AdminAuditLog>();
    public DbSet<WaitlistEntry> WaitlistEntries => Set<WaitlistEntry>();
    public DbSet<SystemAnnouncement> SystemAnnouncements => Set<SystemAnnouncement>();

    public DbSet<OutreachMessage> OutreachMessages => Set<OutreachMessage>();
    public DbSet<EmailOptOut> EmailOptOuts => Set<EmailOptOut>();
    public DbSet<EmailSend> EmailSends => Set<EmailSend>();

    public DbSet<BlogPost> BlogPosts => Set<BlogPost>();
    public DbSet<BlogTopic> BlogTopics => Set<BlogTopic>();
    public DbSet<BlogGenerationRun> BlogGenerationRuns => Set<BlogGenerationRun>();
    public DbSet<BlogSiteRebuild> BlogSiteRebuilds => Set<BlogSiteRebuild>();

    public DbSet<Passkey> Passkeys => Set<Passkey>();

    public DbSet<PracticeSession> PracticeSessions => Set<PracticeSession>();
    public DbSet<Achievement> Achievements => Set<Achievement>();
    public DbSet<PracticeReminder> PracticeReminders => Set<PracticeReminder>();
    public DbSet<LiveSolfaSession> LiveSolfaSessions => Set<LiveSolfaSession>();
    public DbSet<BackupRun> BackupRuns => Set<BackupRun>();
    public DbSet<FeatureFlag> FeatureFlags => Set<FeatureFlag>();
    public DbSet<StudioProject> StudioProjects => Set<StudioProject>();
    public DbSet<AdminPaymentAlert> AdminPaymentAlerts => Set<AdminPaymentAlert>();
    public DbSet<GooglePlayPurchase> GooglePlayPurchases => Set<GooglePlayPurchase>();
    public DbSet<BachsSubscription> BachsSubscriptions => Set<BachsSubscription>();
    public DbSet<PaystackRenewal> PaystackRenewals => Set<PaystackRenewal>();
    public DbSet<RewardedAdGrant> RewardedAdGrants => Set<RewardedAdGrant>();
    public DbSet<Offer> Offers => Set<Offer>();
    public DbSet<OfferEmail> OfferEmails => Set<OfferEmail>();
    public DbSet<EmailBroadcast> EmailBroadcasts => Set<EmailBroadcast>();
    public DbSet<EmailBroadcastRecipient> EmailBroadcastRecipients => Set<EmailBroadcastRecipient>();
    public DbSet<ChoirLead> ChoirLeads => Set<ChoirLead>();
    public DbSet<SocialConnection> SocialConnections => Set<SocialConnection>();
    public DbSet<SocialPost> SocialPosts => Set<SocialPost>();
    public DbSet<EngineTuning> EngineTunings => Set<EngineTuning>();
    public DbSet<EngineSample> EngineSamples => Set<EngineSample>();
    public DbSet<AdvisorNote> AdvisorNotes => Set<AdvisorNote>();
    public DbSet<AdvisorAlert> AdvisorAlerts => Set<AdvisorAlert>();
    public DbSet<TipPush> TipPushes => Set<TipPush>();
    public DbSet<AssistantConversation> AssistantConversations => Set<AssistantConversation>();
    public DbSet<AssistantTurn> AssistantTurns => Set<AssistantTurn>();
    public DbSet<AssistantProposal> AssistantProposals => Set<AssistantProposal>();
    public DbSet<AssistantRestriction> AssistantRestrictions => Set<AssistantRestriction>();
    public DbSet<MusicSong> MusicSongs => Set<MusicSong>();
    public DbSet<MusicGroove> MusicGrooves => Set<MusicGroove>();
    public DbSet<WhatsAppContact> WhatsAppContacts => Set<WhatsAppContact>();
    public DbSet<WhatsAppMessage> WhatsAppMessages => Set<WhatsAppMessage>();
    public DbSet<WhatsAppControl> WhatsAppControls => Set<WhatsAppControl>();
    public DbSet<WhatsAppLinkChange> WhatsAppLinkChanges => Set<WhatsAppLinkChange>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(ApplicationDbContext).Assembly);
        base.OnModelCreating(modelBuilder);
    }
}
