using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using NodaTime;
using SCalenderPlus.Application.Accounts;
using SCalenderPlus.Application.Administration;
using SCalenderPlus.Application.Auditing;
using SCalenderPlus.Application.Billing;
using SCalenderPlus.Application.CalDav;
using SCalenderPlus.Application.Email;
using SCalenderPlus.Application.Entitlements;
using SCalenderPlus.Application.Erasures;
using SCalenderPlus.Application.Jobs;
using SCalenderPlus.Application.Persistence;
using SCalenderPlus.Application.Push;
using SCalenderPlus.Application.Storage;
using SCalenderPlus.Application.Subscriptions;
using SCalenderPlus.Application.Telegram;
using SCalenderPlus.Application.Users;
using SCalenderPlus.Application.Webhooks;
using SCalenderPlus.Application.WebImport;
using SCalenderPlus.Infrastructure.Administration;
using SCalenderPlus.Infrastructure.Auditing;
using SCalenderPlus.Infrastructure.Billing;
using SCalenderPlus.Infrastructure.Email;
using SCalenderPlus.Infrastructure.Erasures;
using SCalenderPlus.Infrastructure.Identity;
using SCalenderPlus.Infrastructure.Jobs;
using SCalenderPlus.Infrastructure.Net;
using SCalenderPlus.Infrastructure.Persistence;
using SCalenderPlus.Infrastructure.Push;
using SCalenderPlus.Infrastructure.Retention;
using SCalenderPlus.Infrastructure.Security;
using SCalenderPlus.Infrastructure.Storage;
using SCalenderPlus.Infrastructure.Telegram;
using SCalenderPlus.Infrastructure.Webhooks;
using SCalenderPlus.Infrastructure.WebImport;

namespace SCalenderPlus.Infrastructure;

public static class DependencyInjection
{
    /// <summary>Registers infrastructure implementations of application ports.</summary>
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<IClock>(SystemClock.Instance);
        services.AddPersistence(configuration);
        services.AddPersistentDataProtection(configuration);
        services.AddScoped<IJobScheduler, PostgresJobScheduler>();
        services.AddScoped<IAuditLog, AuditLog>();
        services.AddScoped<IAuditStore, AuditStore>();
        services.AddScoped<IUserDirectory, UserDirectory>();
        services.AddScoped<ITrialReminderStore, TrialReminderStore>();
        services.AddHttpClient(StripeBillingProvider.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(15));
        services.AddSingleton<IBillingProvider, StripeBillingProvider>();
        services.AddScoped<IAccountStore, AccountStore>();
        services.AddScoped<UserSessions>();
        services.AddScoped<IDataExportSection, AccountExportSection>();
        services.AddScoped<IDataExportSection, ActivityExportSection>();
        services.AddScoped<IDataExportSection, SessionsExportSection>();
        services.AddScoped<IDataExportSection, PasskeysExportSection>();
        services.AddScoped<IUserAdministration, UserAdministration>();
        services.AddSingleton<ICalendarFetcher, CalendarFetcher>();
        services.AddTelegram();
        services.AddSingleton<IDavTransport, DavTransport>();
        services.AddSingleton<ICredentialProtector, CredentialProtector>();
        services.AddSingleton<IWebhookSender, WebhookSender>();
        services.AddSingleton<IWebhookSecretProtector, WebhookSecretProtector>();
        services.AddOptions<S3Options>().Bind(configuration.GetSection(S3Options.SectionName)).ValidateDataAnnotations().ValidateOnStart();
        services.AddSingleton<IFileStorage, S3Storage>();
        services.AddSingleton<IFileCipher, FileCipher>();
        services.AddScoped<IErasureLog, ErasureLog>();
        services.AddSingleton<ErasureReplay>();
        services.TryAddScoped<IActorContext, SystemActorContext>(); // the api registers the HTTP request's actor

        return services;
    }

    /// <summary>
    /// Worker only: job processing (<see cref="JobRunner"/>, <c>Jobs__*</c>), the daily cleanup
    /// (<see cref="RetentionService"/>, <c>Retention__*</c>) and the senders job handlers
    /// need (SMTP, <c>Smtp__*</c> — validated on start, so the api does not need SMTP settings; not needed at all
    /// with <c>Email__Enabled=false</c>).
    /// </summary>
    public static IServiceCollection AddJobProcessing(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<JobQueueOptions>()
            .Bind(configuration.GetSection(JobQueueOptions.SectionName))
            .ValidateDataAnnotations()
            .Validate(o => o.LeaseRenewalInterval < o.LeaseDuration, "Jobs:LeaseRenewalInterval must be shorter than Jobs:LeaseDuration.")
            .ValidateOnStart();
        services.AddSingleton<JobStore>();
        services.AddSingleton(sp => new JobRunner(
            sp.GetRequiredService<JobStore>(),
            sp.GetRequiredService<IServiceScopeFactory>(),
            sp.GetRequiredService<IClock>(),
            sp.GetRequiredService<IOptions<JobQueueOptions>>(),
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<JobRunner>>()));

        services.AddOptions<RetentionOptions>()
            .Bind(configuration.GetSection(RetentionOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddScoped<RetentionService>();
        services.AddScoped<IJobHandler, RetentionJobHandler>();
        services.AddSingleton(new RecurringJob(RetentionJobHandler.JobType, new LocalTime(2, 30)));

        if (EmailOptions.IsEnabled(configuration))
        {
            services.AddOptions<SmtpOptions>()
                .Bind(configuration.GetSection(SmtpOptions.SectionName))
                .ValidateDataAnnotations()
                .ValidateOnStart();
            services.AddSingleton<IEmailSender, SmtpEmailSender>();
        }
        else
        {
            // Email:Enabled=false: no SMTP settings needed; jobs queued while email was on are dropped.
            services.AddSingleton<IEmailSender, DiscardingEmailSender>();
        }

        // Endpoints are secret and come from users: no request logs or HTTP activity, public addresses only.
        services.AddHttpClient<IWebPushClient, WebPushClient>(http => http.Timeout = WebPushClient.Timeout)
            .ConfigurePrimaryHttpMessageHandler(() =>
            {
                var handler = PublicHttpHandler.Create(WebPushClient.Timeout);
                handler.ActivityHeadersPropagator = null;
                return handler;
            })
            .RemoveAllLoggers();

        services.TryAddSingleton(TimeProvider.System);
        services.AddHostedService<TelegramWebhookRegistration>();
        return services.AddWebImport(configuration);
    }

    /// <summary>What import runs need: the page fetcher and the language model (<c>Llm__*</c>).</summary>
    private static IServiceCollection AddWebImport(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<LlmOptions>()
            .Bind(configuration.GetSection(LlmOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddSingleton<IWebPageFetcher, WebPageFetcher>();
        services.AddSingleton<ILlmExtractor>(sp =>
        {
            var options = sp.GetRequiredService<IOptions<LlmOptions>>();
            return options.Value.Provider switch
            {
                LlmProvider.Anthropic => new AnthropicExtractor(options),
                LlmProvider.OpenAiCompatible => new OpenAiCompatibleExtractor(options),
                _ => new UnconfiguredExtractor(),
            };
        });

        return services;
    }

    /// <summary>
    /// The Bot API client of api (bot name for links) and worker (messages, webhook). The bot token is part of every
    /// URL, so this client writes no request logs and starts no HTTP activity (a null propagator turns those off).
    /// </summary>
    private static void AddTelegram(this IServiceCollection services)
    {
        services.AddSingleton<TelegramBotIdentity>();
        services.AddHttpClient<ITelegramBot, TelegramBot>(http => http.Timeout = TelegramBot.Timeout)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { ActivityHeadersPropagator = null })
            .RemoveAllLoggers();
    }

    /// <summary>Registers <see cref="AppDbContext"/> (Npgsql, NodaTime, snake_case) and the migrator.</summary>
    public static IServiceCollection AddPersistence(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<DatabaseOptions>()
            .Bind(configuration.GetSection(DatabaseOptions.SectionName))
            .Configure(o => o.ConnectionString = configuration.GetConnectionString(DatabaseOptions.ConnectionStringName) ?? string.Empty)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddDbContext<AppDbContext>((sp, options) =>
            options.UseAppDatabase(sp.GetRequiredService<IOptions<DatabaseOptions>>().Value.ConnectionString)
                .AddInterceptors(new WebhookOutbox(sp.GetService<IClock>() ?? SystemClock.Instance)));
        services.AddScoped<IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>());
        services.AddScoped<DatabaseMigrator>();

        return services;
    }

    /// <summary>Migrates on startup when <c>Database:AutoMigrate</c> is true (development convenience, api only).</summary>
    public static IServiceCollection AddDatabaseAutoMigration(this IServiceCollection services)
    {
        services.AddHostedService<AutoMigrationService>();
        return services;
    }
}
