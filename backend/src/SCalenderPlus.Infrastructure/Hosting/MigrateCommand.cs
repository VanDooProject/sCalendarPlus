using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SCalenderPlus.Infrastructure.Erasures;
using SCalenderPlus.Infrastructure.Persistence;
using SCalenderPlus.Infrastructure.Security;

namespace SCalenderPlus.Infrastructure.Hosting;

/// <summary>
/// <c>migrate</c>: one-shot command (the compose <c>migrate</c> service) that applies EF Core migrations under
/// an advisory lock, encrypts stored keys if a certificate is configured, and exits 0 on success (also when already
/// up to date), 1 on failure. After a restored backup it also repeats recorded deletions
/// (<see cref="ReapplyErasuresCommand"/>), before api and worker start.
/// </summary>
public static partial class MigrateCommand
{
    public const string Name = "migrate";

    public static async Task<int> RunAsync(string[] args)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            Args = args,
            EnvironmentName = HostEnvironment.Name,
        });
        builder.Services.AddPersistence(builder.Configuration);
        builder.Services.AddPersistentDataProtection(builder.Configuration);

        using var host = builder.Build();
        var logger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("SCalenderPlus.Migrate");
        using var shutdown = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            shutdown.Cancel();
        };

        try
        {
            host.Services.GetRequiredService<IStartupValidator>().Validate();

            await using var scope = host.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<DatabaseMigrator>().MigrateAsync(shutdown.Token).ConfigureAwait(false);
            await scope.ServiceProvider.GetRequiredService<KeyRingProtector>().ProtectAsync(shutdown.Token).ConfigureAwait(false);
            return await ErasureReplay.IsNeededAsync(scope.ServiceProvider.GetRequiredService<AppDbContext>(), shutdown.Token).ConfigureAwait(false)
                ? await ReapplyErasuresCommand.RunAsync(args, shutdown.Token).ConfigureAwait(false)
                : HostRunner.Success;
        }
        catch (Exception ex) when (HostRunner.IsConfigurationError(ex))
        {
            LogInvalidConfiguration(logger, ex);
            return HostRunner.Failure;
        }
#pragma warning disable CA1031 // A CLI entry point reports every failure as a non-zero exit code.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            var hint = DatabaseFailureHint.For(ex);
            LogFailed(logger, ex, hint);
            return HostRunner.Failure;
        }
    }

    [LoggerMessage(Level = LogLevel.Critical, Message = "Invalid configuration; cannot migrate")]
    private static partial void LogInvalidConfiguration(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Critical, Message = "Database migration failed: {Hint}")]
    private static partial void LogFailed(ILogger logger, Exception exception, string hint);
}
