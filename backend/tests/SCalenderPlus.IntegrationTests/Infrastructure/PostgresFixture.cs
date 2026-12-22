using Npgsql;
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

    private readonly SemaphoreSlim _startLock = new(1, 1);
    private PostgreSqlContainer? _container;

    public static bool SkipRequested =>
        Environment.GetEnvironmentVariable(SkipEnvironmentVariable) is { } value
        && (value == "1" || value.Equals("true", StringComparison.OrdinalIgnoreCase));

    /// <summary>Creates a fresh, empty database and returns its connection string.</summary>
    public async Task<string> CreateDatabaseAsync()
    {
        Assert.SkipWhen(SkipRequested, $"Docker-based test skipped ({SkipEnvironmentVariable} is set).");

        var server = await StartAsync();
        var name = "test_" + Guid.NewGuid().ToString("N");

        await using (var connection = new NpgsqlConnection(server))
        {
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand($"CREATE DATABASE \"{name}\"", connection);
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

    private async Task<string> StartAsync()
    {
        await _startLock.WaitAsync();
        try
        {
            if (_container is null)
            {
                // Every test host has its own database and therefore its own connection pool, whose idle
                // connections outlive the host for a while; the default of 100 connections is too few.
                var container = new PostgreSqlBuilder(Image).WithCommand("-c", "max_connections=500").Build();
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
    }
}
