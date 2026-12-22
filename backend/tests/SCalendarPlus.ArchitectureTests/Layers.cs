using System.Reflection;

namespace SCalendarPlus.ArchitectureTests;

internal static class Layers
{
    public static readonly Assembly Core = typeof(Core.Time.TimeZoneIds).Assembly;
    public static readonly Assembly Application = typeof(Application.DependencyInjection).Assembly;
    public static readonly Assembly Infrastructure = typeof(Infrastructure.DependencyInjection).Assembly;
    public static readonly Assembly Api = typeof(Api.Program).Assembly;
    public static readonly Assembly Worker = typeof(Worker.Program).Assembly;

    public const string CoreNamespace = "SCalendarPlus.Core";
    public const string ApplicationNamespace = "SCalendarPlus.Application";
    public const string InfrastructureNamespace = "SCalendarPlus.Infrastructure";
    public const string ApiNamespace = "SCalendarPlus.Api";
    public const string WorkerNamespace = "SCalendarPlus.Worker";

    // Third-party namespaces by concern.
    public const string EfCore = "Microsoft.EntityFrameworkCore";
    public const string AspNetCore = "Microsoft.AspNetCore";
    public const string Npgsql = "Npgsql";
}
