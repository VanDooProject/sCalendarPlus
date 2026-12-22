using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NodaTime;
using SCalendarPlus.Application.Jobs;
using SCalendarPlus.Infrastructure.Jobs;
using SCalendarPlus.Infrastructure.Persistence;
using SCalendarPlus.IntegrationTests.Infrastructure;

namespace SCalendarPlus.IntegrationTests.Jobs;

public sealed class RecurringJobTests(PostgresFixture postgres)
{
    [Theory]
    [InlineData(2, 59, 22, 3)]
    [InlineData(3, 0, 23, 3)] // exactly at its time: that run is the current one
    [InlineData(12, 0, 23, 3)]
    public void The_next_run_is_always_in_the_future(int hour, int minute, int expectedDay, int expectedHour)
    {
        var next = new RecurringJob("x", new LocalTime(3, 0)).NextRun(Instant.FromUtc(2026, 12, 22, hour, minute));

        Assert.Equal(Instant.FromUtc(2026, 12, expectedDay, expectedHour, 0), next);
    }

    [Fact]
    [Trait(PostgresFixture.Category, PostgresFixture.Docker)]
    public async Task Each_recurring_job_waits_once_however_often_it_is_scheduled()
    {
        await using var host = await JobTestHost.StartAsync(await postgres.CreateMigratedDatabaseAsync(), new MutableClock());
        for (var i = 0; i < 3; i++)
        {
            await using var scope = host.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<RecurringJobScheduler>().EnqueueNextAsync(TestContext.Current.CancellationToken);
        }

        await using var check = host.Services.CreateAsyncScope();
        var queued = await check.ServiceProvider.GetRequiredService<AppDbContext>().Set<Job>().Select(j => j.Type).ToListAsync(TestContext.Current.CancellationToken);
        var expected = host.Services.GetServices<RecurringJob>().Select(j => j.Type).Order(StringComparer.Ordinal).ToList();
        Assert.NotEmpty(expected);
        Assert.Equal(expected, queued.Order(StringComparer.Ordinal));
    }
}
