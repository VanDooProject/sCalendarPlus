using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using SCalenderPlus.IntegrationTests.Auth;

namespace SCalenderPlus.IntegrationTests.Infrastructure;

/// <summary>Forces interleavings of requests: a second database session holds a lock that they need late in their transaction.</summary>
internal static class DatabaseLocks
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A second session holding the locks of <paramref name="sql"/> until <see cref="Blocker.CommitAsync"/>.</summary>
    public static async Task<Blocker> BlockAsync(this ApiTestHost host, string sql)
    {
        var connection = new NpgsqlConnection(ConnectionString(host));
        await connection.OpenAsync(Ct);
        var transaction = await connection.BeginTransactionAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        await command.ExecuteNonQueryAsync(Ct);
        return new Blocker(connection, transaction);
    }

    /// <summary>Waits until <paramref name="count"/> sessions of this test's database wait for a lock (fails after 15 s: the request did not wait).</summary>
    public static async Task WaitForLockWaitsAsync(this ApiTestHost host, int count)
    {
        await using var connection = new NpgsqlConnection(ConnectionString(host));
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'", connection);
        for (var i = 0; i < 300; i++)
        {
            if ((long)(await command.ExecuteScalarAsync(Ct))! >= count)
            {
                return;
            }

            await Task.Delay(50, Ct);
        }

        Assert.Fail($"Expected {count} requests waiting for a lock.");
    }

    private static string ConnectionString(ApiTestHost host) =>
        host.Api.Services.GetRequiredService<IConfiguration>().GetConnectionString("Default")!;

    internal sealed class Blocker(NpgsqlConnection connection, NpgsqlTransaction transaction) : IAsyncDisposable
    {
        public Task CommitAsync() => transaction.CommitAsync(Ct);

        public async ValueTask DisposeAsync()
        {
            await transaction.DisposeAsync();
            await connection.DisposeAsync();
        }
    }
}
