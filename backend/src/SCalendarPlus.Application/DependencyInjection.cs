using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using NodaTime;
using SCalendarPlus.Application.Accounts;
using SCalendarPlus.Application.Administration;
using SCalendarPlus.Application.Auditing;
using SCalendarPlus.Application.Billing;
using SCalendarPlus.Application.Bookings;
using SCalendarPlus.Application.Branding;
using SCalendarPlus.Application.CalDav;
using SCalendarPlus.Application.Calendars;
using SCalendarPlus.Application.Configuration;
using SCalendarPlus.Application.Digests;
using SCalendarPlus.Application.Email;
using SCalendarPlus.Application.Entitlements;
using SCalendarPlus.Application.Events;
using SCalendarPlus.Application.Feeds;
using SCalendarPlus.Application.Groups;
using SCalendarPlus.Application.Import;
using SCalendarPlus.Application.Jobs;
using SCalendarPlus.Application.Notifications;
using SCalendarPlus.Application.Organizations;
using SCalendarPlus.Application.Push;
using SCalendarPlus.Application.Reminders;
using SCalendarPlus.Application.Subscriptions;
using SCalendarPlus.Application.Telegram;
using SCalendarPlus.Application.Webhooks;
using SCalendarPlus.Application.WebImport;

namespace SCalendarPlus.Application;

public static class DependencyInjection
{
    /// <summary>Registers application services and validated options (fail fast on start).</summary>
    public static IServiceCollection AddApplication(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<AppOptions>()
            .Bind(configuration.GetSection(AppOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddOptions<AbuseOptions>()
            .Bind(configuration.GetSection(AbuseOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddOptions<BrandOptions>()
            .Bind(configuration.GetSection(BrandOptions.SectionName))
            .PostConfigure(o => o.Normalize())
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddOptions<SignUpOptions>()
            .Bind(configuration.GetSection(SignUpOptions.SectionName))
            .PostConfigure(o => o.Normalize())
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddOptions<BillingOptions>()
            .Bind(configuration.GetSection(BillingOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<BillingOptions>, BillingOptionsValidator>();
        services.AddScoped<BillingService>();
        services.AddScoped<SubscriptionSync>();
        services.AddScoped<SeatSync>();
        services.AddScoped<PlanGrantService>();
        services.AddScoped<OrganizationService>();
        services.AddScoped<OrganizationAccountPurge>();

        services.AddOptions<PlansOptions>()
            .Bind(configuration.GetSection(PlansOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<PlansOptions>, PlansOptionsValidator>();
        services.TryAddScoped<IEntitlementService, EntitlementService>();
        services.AddScoped<PlanUsageService>();
        services.AddScoped<PlanEnforcementService>();

        services.AddScoped<AuditHistoryService>();

        services.AddOptions<EmailOptions>()
            .Bind(configuration.GetSection(EmailOptions.SectionName))
            .ValidateOnStart();

        services.AddOptions<BookingPrivacyOptions>()
            .Bind(configuration.GetSection(BookingPrivacyOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddOptions<BookingFileOptions>()
            .Bind(configuration.GetSection(BookingFileOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddSingleton<AccountEmails>();
        services.AddScoped<AccountDeletionService>();
        services.AddScoped<AccountPurgeService>();
        services.AddSingleton<TrialEmails>();
        services.AddSingleton<EmailDomainPolicy>();
        services.AddScoped<ApiTokenService>();
        services.AddScoped<IEmailOutbox, EmailOutbox>();

        services.AddOptions<TelegramOptions>()
            .Bind(configuration.GetSection(TelegramOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddScoped<TelegramLinkService>();

        services.AddOptions<WebPushOptions>()
            .Bind(configuration.GetSection(WebPushOptions.SectionName))
            .PostConfigure(o => o.Normalize())
            .Validate(o => o.IsValid(), "WebPush:VapidPublicKey and WebPush:VapidPrivateKey must be a matching pair (base64url), or both empty.")
            .ValidateOnStart();
        services.AddScoped<PushSubscriptionService>();

        services.AddScoped<IUserNotifier, UserNotifier>();
        services.AddScoped<INotificationChannel, EmailNotificationChannel>();
        services.AddScoped<INotificationChannel, TelegramNotificationChannel>();
        services.AddScoped<INotificationChannel, PushNotificationChannel>();
        services.AddScoped<INotificationChannel, InAppNotificationChannel>();
        services.AddScoped<NotificationService>();
        services.AddScoped<NotificationSettingsService>();

        services.AddScoped<AudienceService>();
        services.AddScoped<GroupService>();
        services.AddScoped<GroupMembershipService>();
        services.AddScoped<GroupInviteService>();
        services.AddSingleton<GroupEmails>();

        services.AddScoped<CalendarAccessLoader>();
        services.AddScoped<AclVersions>();
        services.AddScoped<AccessFence>();
        services.AddScoped<CalendarService>();
        services.AddScoped<CalendarGrantService>();
        services.AddScoped<CalendarTransferService>();
        services.AddScoped<CalendarPrefsService>();
        services.AddScoped<EventFilterService>();
        services.AddScoped<CalendarGroupLifecycle>();
        services.AddScoped<ShareLinkService>();
        services.AddScoped<EmbeddedCalendarService>();

        services.TryAddScoped<IEventOverrideSource, EventOverrideSource>();
        services.AddScoped<EventQueryService>();
        services.AddScoped<EventWriter>();
        services.AddScoped<EventChangeFeed>();
        services.AddScoped<EventRevisionService>();
        services.AddScoped<AvailabilityService>();
        services.AddScoped<EventService>();
        services.AddScoped<EventOverrideService>();
        services.AddScoped<EventAttendeeService>();
        services.AddScoped<AttendeeNotifier>();
        services.AddScoped<EventAccessExplainer>();
        services.AddScoped<ReminderService>();
        services.AddScoped<DigestService>();
        services.AddSingleton<DigestNotice>();
        services.AddSingleton<ReminderNotice>();
        services.AddScoped<EventMoveService>();
        services.AddScoped<EventOccurrenceService>();
        services.AddScoped<EventShareRevocation>();
        services.AddScoped<IcsImportService>();
        services.AddOptions<OutboundOptions>().Bind(configuration.GetSection(OutboundOptions.SectionName));
        services.AddOptions<SubscriptionOptions>()
            .Bind(configuration.GetSection(SubscriptionOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddScoped<IcsSubscriptionService>();
        services.AddScoped<IcsSyncService>();
        services.AddOptions<WebhookOptions>()
            .Bind(configuration.GetSection(WebhookOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddScoped<WebhookService>();
        services.AddScoped<WebhookDispatcher>();
        services.AddScoped<IGroupMembershipObserver>(sp => sp.GetRequiredService<EventShareRevocation>());

        services.AddOptions<ImportOptions>()
            .Bind(configuration.GetSection(ImportOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddScoped<ImportSourceService>();
        services.AddScoped<ImportReviewService>();
        services.AddScoped<ImportPublisher>();
        services.AddScoped<ImportApprovers>();

        services.AddScoped<BrandService>();
        services.AddScoped<PageBranding>();
        services.AddScoped<BookingPageService>();
        services.AddScoped<BookingService>();
        services.AddScoped<RegistrationService>();
        services.AddScoped<RegistrationSeats>();
        services.AddScoped<RemoteBookings>();
        services.AddScoped<BookingEvents>();
        services.AddScoped<BookingGuestData>();
        services.AddScoped<BookingFiles>();
        services.AddSingleton<BookingEmails>();
        services.AddOptions<FeedOptions>()
            .Bind(configuration.GetSection(FeedOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddSingleton<FeedCache>();
        services.AddScoped<FeedTokenService>();
        services.AddScoped<FeedService>();
        services.AddScoped<EventIcsService>();
        services.AddScoped<AppPasswordService>();
        services.AddScoped<CalDavService>();
        services.AddSingleton<CalDavClient>();
        services.AddScoped<IRemoteCalendars, RemoteCalendars>();
        services.AddOptions<CalDavClientOptions>()
            .Bind(configuration.GetSection(CalDavClientOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddScoped<CalDavSyncService>();
        services.AddScoped<CalDavConnectionService>();

        services.AddScoped<AdminService>();
        services.AddScoped<OrganizationAdministration>();
        services.AddScoped<AbuseReportService>();
        services.AddScoped<FeatureFlagService>();

        services.AddScoped<DataExportService>();

        return services;
    }

    /// <summary>
    /// Worker only: the handlers of the jobs use cases enqueue. The api only enqueues (<see cref="IJobScheduler"/>);
    /// handlers depend on senders (<see cref="IEmailSender"/>, …) that only the worker registers
    /// (<c>AddJobProcessing</c>), so registering them in the api would fail its start-up validation.
    /// </summary>
    public static IServiceCollection AddJobHandlers(this IServiceCollection services)
    {
        services.AddScoped<RecurringJobScheduler>();
        services.AddScoped<IJobHandler, SendEmailJobHandler>();
        services.AddScoped<IJobHandler, BookingRetentionJobHandler>();
        services.AddScoped<IJobHandler, RemoteBookingCleanupHandler>();
        services.AddScoped<IJobHandler, BillingReconcileJobHandler>();
        services.AddScoped<IJobHandler, BillingCancelJobHandler>();
        services.AddSingleton(new RecurringJob(BillingReconcileJobHandler.JobType, new LocalTime(3, 0)));
        services.AddScoped<IJobHandler, AccountPurgeJobHandler>();
        services.AddScoped<IJobHandler, IcsSyncJobHandler>();
        services.AddScoped<IJobHandler, SendTelegramJobHandler>();
        services.AddScoped<IJobHandler, ImportRunJobHandler>();
        services.AddScoped<IJobHandler, SendPushJobHandler>();
        services.AddScoped<IJobHandler, ProcessRemindersJobHandler>();
        services.AddScoped<IJobHandler, BuildDigestJobHandler>();
        services.AddScoped<IJobHandler, CalDavSyncJobHandler>();

        services.AddScoped<IJobHandler, BuildDataExportJobHandler>();
        services.AddScoped<IJobHandler, ExpireDataExportJobHandler>();
        services.AddScoped<DataExportBuilder>();
        services.AddScoped<IDataExportSection, GroupsExportSection>();
        services.AddScoped<IDataExportSection, InvitesExportSection>();
        services.AddScoped<IDataExportSection, CalendarsExportSection>();
        services.AddScoped<IDataExportSection, FeedLinksExportSection>();
        services.AddScoped<IDataExportSection, ShareLinksExportSection>();
        services.AddScoped<IDataExportSection, TelegramExportSection>();
        services.AddScoped<IDataExportSection, EmailNotificationsExportSection>();
        services.AddScoped<IDataExportSection, PushNotificationsExportSection>();
        services.AddScoped<IDataExportSection, EventInvitationsExportSection>();
        services.AddScoped<IDataExportSection, RemindersExportSection>();
        services.AddScoped<IDataExportSection, ApiTokensExportSection>();
        services.AddScoped<IDataExportSection, AppPasswordsExportSection>();
        services.AddScoped<IDataExportSection, CalDavAccountsExportSection>();
        services.AddScoped<IDataExportSection, IcsSubscriptionsExportSection>();
        services.AddScoped<IDataExportSection, WebhooksExportSection>();
        services.AddScoped<IDataExportSection, EventFilterExportSection>();
        services.AddScoped<IDataExportSection, WebImportsExportSection>();
        services.AddScoped<IDataExportSection, BookingPagesExportSection>();
        services.AddScoped<IDataExportSection, BrandsExportSection>();
        services.AddScoped<IJobHandler, WebhookFanOutJobHandler>();
        services.AddScoped<IJobHandler, WebhookDeliverJobHandler>();
        services.AddScoped<IDataExportSection, SubscriptionsExportSection>();
        services.AddScoped<IDataExportSection, PlanGrantsExportSection>();
        services.AddScoped<IDataExportSection, OrganizationsExportSection>();

        services.AddScoped<IJobHandler, HistoryTrimJobHandler>();
        services.AddSingleton(new RecurringJob(HistoryTrimJobHandler.JobType, new LocalTime(3, 30)));
        services.AddScoped<IJobHandler, PlanEnforcementJobHandler>();
        services.AddSingleton(new RecurringJob(PlanEnforcementJobHandler.JobType, new LocalTime(2, 30)));
        services.AddScoped<IJobHandler, TrialReminderJobHandler>();
        services.AddSingleton(new RecurringJob(TrialReminderJobHandler.JobType, new LocalTime(8, 0)));

        return services;
    }
}
