using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using SCalenderPlus.Application;
using SCalenderPlus.Infrastructure;
using SCalenderPlus.Infrastructure.Persistence;
using Testcontainers.PostgreSql;

[assembly: AssemblyFixture(typeof(SCalenderPlus.IntegrationTests.Infrastructure.PostgresFixture))]

namespace SCalenderPlus.IntegrationTests.Infrastructure;

/// <summary>
/// One PostgreSQL 17 container (Testcontainers) per test run, started lazily on first use; every test gets
/// its own empty database. Tests using it carry <c>[Trait("Category", "Docker")]</c> and are skipped when
/// <c>SCAL_SKIP_DOCKER_TESTS=true</c> (e.g. on machines without a Docker daemon).
/// </summary>
public sealed class PostgresFixture : IAsyncDisposable
{
    public const string Category = "Category";
    public const string Docker = "Docker";
    public const string SkipEnvironmentVariable = "SCAL_SKIP_DOCKER_TESTS";
    public const string Image = "postgres:17-alpine";

    private const string MigratedTemplate = "migrated_template";

    private readonly SemaphoreSlim _startLock = new(1, 1);
    private readonly SemaphoreSlim _templateLock = new(1, 1);
    private PostgreSqlContainer? _container;
    private bool _templateReady;

    public static bool SkipRequested =>
        Environment.GetEnvironmentVariable(SkipEnvironmentVariable) is { } value
        && (value == "1" || value.Equals("true", StringComparison.OrdinalIgnoreCase));

    /// <summary>Creates a fresh, empty database and returns its connection string.</summary>
    public Task<string> CreateDatabaseAsync() => CreateDatabaseAsync(migrated: false);

    /// <summary>
    /// Creates a database with all migrations applied and returns its connection string. It is a copy of one that
    /// is migrated once per run: running every migration for every test took most of the time of the test run.
    /// </summary>
    public Task<string> CreateMigratedDatabaseAsync() => CreateDatabaseAsync(migrated: true);

    private async Task<string> CreateDatabaseAsync(bool migrated)
    {
        Assert.SkipWhen(SkipRequested, $"Docker-based test skipped ({SkipEnvironmentVariable} is set).");

        var server = await StartAsync();
        if (migrated)
        {
            await EnsureTemplateAsync(server);
        }

        var name = "test_" + Guid.NewGuid().ToString("N");

        await using (var connection = new NpgsqlConnection(server))
        {
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(
                migrated ? $"CREATE DATABASE \"{name}\" TEMPLATE {MigratedTemplate}" : $"CREATE DATABASE \"{name}\"",
                connection);
            await command.ExecuteNonQueryAsync();
        }

        // Every test host has its own database and therefore its own connection pool. By default its idle
        // connections stay open for five minutes, about as long as the whole run, and add up to max_connections.
        return new NpgsqlConnectionStringBuilder(server)
        {
            Database = name,
            ConnectionIdleLifetime = 5,
            ConnectionPruningInterval = 1,
        }.ConnectionString;
    }

    private async Task EnsureTemplateAsync(string server)
    {
        await _templateLock.WaitAsync();
        try
        {
            if (_templateReady)
            {
                return;
            }

            await using (var connection = new NpgsqlConnection(server))
            {
                await connection.OpenAsync();
                await using var command = new NpgsqlCommand($"DROP DATABASE IF EXISTS {MigratedTemplate}", connection);
                await command.ExecuteNonQueryAsync();
                command.CommandText = $"CREATE DATABASE {MigratedTemplate}";
                await command.ExecuteNonQueryAsync();
            }

            // Not pooled: PostgreSQL only copies a database that nobody is connected to.
            var template = new NpgsqlConnectionStringBuilder(server) { Database = MigratedTemplate, Pooling = false }.ConnectionString;
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(TestSettings.For(template)).Build();
            await using var services = new ServiceCollection()
                .AddLogging()
                .AddApplication(configuration)
                .AddInfrastructure(configuration)
                .BuildServiceProvider();
            await using (var scope = services.CreateAsyncScope())
            {
                await scope.ServiceProvider.GetRequiredService<DatabaseMigrator>().MigrateAsync();
            }

            _templateReady = true;
        }
        finally
        {
            _templateLock.Release();
        }
    }

    private async Task<string> StartAsync()
    {
        await _startLock.WaitAsync();
        try
        {
            if (_container is null)
            {
                // Every test host has its own database and therefore its own connection pool, whose idle
                // connections outlive the host for a while; the default of 100 connections is too few.
                // The databases only live for this run, so nothing has to survive a crash of the server.
                var container = new PostgreSqlBuilder(Image)
                    .WithCommand("-c", "max_connections=500", "-c", "fsync=off", "-c", "synchronous_commit=off", "-c", "full_page_writes=off")
                    .Build();
                await container.StartAsync();
                _container = container;
            }

            return _container.GetConnectionString();
        }
        finally
        {
            _startLock.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
        }

        _startLock.Dispose();
        _templateLock.Dispose();
    }
}
