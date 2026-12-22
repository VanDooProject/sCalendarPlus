using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NodaTime;
using SCalenderPlus.Application.Accounts;
using SCalenderPlus.Application.Auditing;
using SCalenderPlus.Application.Users;
using SCalenderPlus.Infrastructure.Auditing;
using SCalenderPlus.Infrastructure.Identity;
using SCalenderPlus.Infrastructure.Persistence;

namespace SCalenderPlus.Infrastructure.Hosting;

/// <summary>
/// <c>admin grant &lt;email&gt;</c> and <c>admin revoke &lt;email&gt;</c>: the only way to make somebody an admin of the
/// instance. It needs a shell on the server, so neither a stolen session nor a bug in the api can create admins.
/// </summary>
public static partial class AdminCommand
{
    public const string Name = "admin";

    public static async Task<int> RunAsync(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (args is not ["grant" or "revoke", { Length: > 0 } email])
        {
            await Console.Error.WriteLineAsync("Usage: admin grant|revoke <email>").ConfigureAwait(false);
            return HostRunner.Failure;
        }

        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = HostEnvironment.Name });
        builder.Services.AddSingleton<IClock>(SystemClock.Instance);
        builder.Services.AddPersistence(builder.Configuration);
        builder.Services.AddScoped<IAuditLog, AuditLog>();
        builder.Services.AddScoped<IActorContext, SystemActorContext>();
        builder.Services.AddScoped<IUserDirectory, UserDirectory>();
        using var host = builder.Build();
        var logger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("SCalenderPlus.Admin");
        try
        {
            await using var scope = host.Services.CreateAsyncScope();
            return await SetAsync(scope.ServiceProvider, email, args[0] == "grant").ConfigureAwait(false) ? HostRunner.Success : HostRunner.Failure;
        }
#pragma warning disable CA1031 // A CLI entry point reports every failure as a non-zero exit code.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogFailed(logger, ex);
            return HostRunner.Failure;
        }
    }

    private static async Task<bool> SetAsync(IServiceProvider services, string email, bool admin)
    {
        var db = services.GetRequiredService<AppDbContext>();
        var normalized = services.GetRequiredService<IUserDirectory>().NormalizeEmail(email);
        var user = await db.Users.SingleOrDefaultAsync(u => u.NormalizedEmail == normalized).ConfigureAwait(false);
        if (user is null)
        {
            await Console.Error.WriteLineAsync("No account with this email address.").ConfigureAwait(false);
            return false;
        }

        if (admin && user.SuspendedAt is not null)
        {
            await Console.Error.WriteLineAsync("The account is suspended.").ConfigureAwait(false);
            return false;
        }

        if (user.IsAdmin != admin)
        {
            user.IsAdmin = admin;
            user.UpdatedAt = services.GetRequiredService<IClock>().GetCurrentInstant();
            user.ConcurrencyStamp = Guid.NewGuid().ToString();
            services.GetRequiredService<IAuditLog>().Record(
                admin ? AccountAuditActions.AdminGranted : AccountAuditActions.AdminRevoked,
                AccountAuditActions.ResourceType,
                user.Id.ToString(),
                new { IsAdmin = !admin },
                new { IsAdmin = admin },
                user.Id);
            await db.SaveChangesAsync().ConfigureAwait(false);
        }

        await Console.Out.WriteLineAsync(admin
            ? "The account is an admin." + (user.TwoFactorEnabled ? string.Empty : " The console opens once two-factor authentication is on.")
            : "The account is not an admin.").ConfigureAwait(false);
        return true;
    }

    [LoggerMessage(Level = LogLevel.Critical, Message = "The admin command failed")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
