using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using SCalenderPlus.Application.Accounts;
using SCalenderPlus.Application.Calendars;
using SCalenderPlus.Application.Configuration;
using SCalenderPlus.Application.Digests;
using SCalenderPlus.Application.Email;
using SCalenderPlus.Application.Entitlements;
using SCalenderPlus.Application.Events;
using SCalenderPlus.Application.Groups;
using SCalenderPlus.Application.Jobs;
using SCalenderPlus.Application.Notifications;
using SCalenderPlus.Application.Push;
using SCalenderPlus.Application.Reminders;
using SCalenderPlus.Application.Telegram;

namespace SCalenderPlus.Application;

public static class DependencyInjection
{
    /// <summary>Registers application services and validated options (fail fast on start).</summary>
    public static IServiceCollection AddApplication(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<AppOptions>()
            .Bind(configuration.GetSection(AppOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddOptions<BrandOptions>()
            .Bind(configuration.GetSection(BrandOptions.SectionName))
            .PostConfigure(o => o.Normalize())
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddOptions<SignUpOptions>()
            .Bind(configuration.GetSection(SignUpOptions.SectionName))
            .ValidateOnStart();

        services.AddOptions<BillingOptions>()
            .Bind(configuration.GetSection(BillingOptions.SectionName))
            .ValidateOnStart();

        services.AddOptions<PlansOptions>()
            .Bind(configuration.GetSection(PlansOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<PlansOptions>, PlansOptionsValidator>();
        services.TryAddScoped<IEntitlementService, EntitlementService>();

        services.AddOptions<EmailOptions>()
            .Bind(configuration.GetSection(EmailOptions.SectionName))
            .ValidateOnStart();

        services.AddSingleton<AccountEmails>();
        services.AddSingleton<EmailDomainPolicy>();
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

        services.AddScoped<GroupService>();
        services.AddScoped<GroupMembershipService>();
        services.AddScoped<GroupInviteService>();
        services.AddSingleton<GroupEmails>();

        services.AddScoped<CalendarAccessLoader>();
        services.AddScoped<AclVersions>();
        services.AddScoped<CalendarService>();
        services.AddScoped<CalendarGrantService>();
        services.AddScoped<CalendarPrefsService>();
        services.AddScoped<CalendarGroupLifecycle>();

        services.TryAddScoped<IEventOverrideSource, EventOverrideSource>();
        services.AddScoped<EventQueryService>();
        services.AddScoped<EventWriter>();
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
        services.AddScoped<IGroupMembershipObserver>(sp => sp.GetRequiredService<EventShareRevocation>());

        return services;
    }

    /// <summary>
    /// Worker only: the handlers of the jobs use cases enqueue. The api only enqueues (<see cref="IJobScheduler"/>);
    /// handlers depend on senders (<see cref="IEmailSender"/>, …) that only the worker registers
    /// (<c>AddJobProcessing</c>), so registering them in the api would fail its start-up validation.
    /// </summary>
    public static IServiceCollection AddJobHandlers(this IServiceCollection services)
    {
        services.AddScoped<IJobHandler, SendEmailJobHandler>();
        services.AddScoped<IJobHandler, SendTelegramJobHandler>();
        services.AddScoped<IJobHandler, SendPushJobHandler>();
        services.AddScoped<IJobHandler, ProcessRemindersJobHandler>();
        services.AddScoped<IJobHandler, BuildDigestJobHandler>();

        return services;
    }
}
