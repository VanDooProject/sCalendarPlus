using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SCalenderPlus.Application;
using SCalenderPlus.Infrastructure.Erasures;

namespace SCalenderPlus.Infrastructure.Hosting;

/// <summary>
/// <c>reapply-erasures</c>: repeats recorded deletions after a backup was restored (docs/deployment/coolify.md §8).
/// Repeatable; logs counts and the ids of kept-back subjects (<see cref="ErasureReplay"/>); exits 0, or 1 on failure. <c>migrate</c> runs it when needed.
/// </summary>
public static partial class ReapplyErasuresCommand
{
    public const string Name = "reapply-erasures";

    public static async Task<int> RunAsync(string[] args, CancellationToken cancellationToken = default)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            Args = args,
            EnvironmentName = HostEnvironment.Name,
        });
        builder.Services.AddApplication(builder.Configuration).AddInfrastructure(builder.Configuration);

        using var host = builder.Build();
        var logger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("SCalenderPlus.ReapplyErasures");
        try
        {
            host.Services.GetRequiredService<IStartupValidator>().Validate();
            var result = await host.Services.GetRequiredService<ErasureReplay>().RunAsync(cancellationToken).ConfigureAwait(false);
            LogDone(logger, result.Accounts, result.Organizations, result.Groups, result.Calendars, result.Events, result.Bookings);
            if (result.KeptBack.Count > 0)
            {
                LogKeptBack(logger, string.Join(", ", result.KeptBack));
            }

            return HostRunner.Success;
        }
#pragma warning disable CA1031 // A CLI entry point reports every failure as a non-zero exit code.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogFailed(logger, ex);
            return HostRunner.Failure;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Deletions repeated: {Accounts} accounts, {Organizations} organizations, {Groups} groups, {Calendars} calendars, {Events} events, {Bookings} bookings")]
    private static partial void LogDone(ILogger logger, int accounts, int organizations, int groups, int calendars, int events, int bookings);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Not deleted, because they own calendars, groups or organizations in this backup that were not deleted: {Subjects}. See docs/deployment/runbook.md, Restore")]
    private static partial void LogKeptBack(ILogger logger, string subjects);

    [LoggerMessage(Level = LogLevel.Critical, Message = "Repeating deletions failed")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
