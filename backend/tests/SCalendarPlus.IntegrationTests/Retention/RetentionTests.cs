using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NodaTime;
using SCalendarPlus.Application.Jobs;
using SCalendarPlus.Infrastructure.Auditing;
using SCalendarPlus.Infrastructure.Jobs;
using SCalendarPlus.Infrastructure.Persistence;
using SCalendarPlus.Infrastructure.Retention;
using SCalendarPlus.IntegrationTests.Auth;
using SCalendarPlus.IntegrationTests.Calendars;
using SCalendarPlus.IntegrationTests.Events;
using SCalendarPlus.IntegrationTests.Infrastructure;
using SCalendarPlus.IntegrationTests.Jobs;

namespace SCalendarPlus.IntegrationTests.Retention;

/// <summary>The daily cleanup: every rule removes what is past its period and nothing younger.</summary>
[Trait(PostgresFixture.Category, PostgresFixture.Docker)]
public sealed class RetentionTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Audit_addresses_are_cleared_at_any_age_and_user_agents_after_their_period()
    {
        await using var host = await StartAsync();
        var old = await host.AddAuditAsync("group", "group.updated", daysAgo: 91, after: """{"name":"Choir"}""");
        var recent = await host.AddAuditAsync("group", "group.updated", daysAgo: 89);

        var result = await host.RunAsync();

        Assert.Equal(2, result.AuditAddresses);
        Assert.Equal(1, result.AuditUserAgents);
        var cleared = await host.AuditAsync(old);
        Assert.Null(cleared.Ip);
        Assert.Null(cleared.UserAgent);
        Assert.Equal("group.updated", cleared.Action);
        Assert.NotNull(cleared.ActorUserId);
        Assert.Contains("Choir", cleared.After, StringComparison.Ordinal);
        var kept = await host.AuditAsync(recent);
        Assert.Null(kept.Ip);
        Assert.Equal("test-agent", kept.UserAgent);
    }

    [Fact]
    public async Task Audit_contents_of_events_and_accounts_are_cleared_but_permission_changes_stay()
    {
        await using var host = await StartAsync();
        const string Content = """{"title":"Doctor"}""";
        var oldEvent = await host.AddAuditAsync("event", "event.updated", 91, Content, Content);
        var recentEvent = await host.AddAuditAsync("event", "event.updated", 89, Content, Content);
        var oldAccount = await host.AddAuditAsync("user", "user.profile_updated", 91, """{"displayName":"Mia"}""");
        var oldOverride = await host.AddAuditAsync("event", "event.overrides.changed", 91, """{"level":"none"}""");
        var oldInvite = await host.AddAuditAsync("group", "group.invite.created", 91, """{"email":"mia@example.test","role":"member"}""");

        var oldDecision = await host.AddAuditAsync("web_import", "web_import.entry.accepted", 91, Content);
        var oldImport = await host.AddAuditAsync("web_import", "web_import.updated", 91, """{"name":"League"}""");

        Assert.Equal(4, (await host.RunAsync()).AuditContents);

        var cleared = await host.AuditAsync(oldEvent);
        Assert.Null(cleared.Before);
        Assert.Null(cleared.After);
        Assert.Null((await host.AuditAsync(oldAccount)).After);
        Assert.Null((await host.AuditAsync(oldDecision)).After);
        Assert.NotNull((await host.AuditAsync(oldImport)).After);
        Assert.NotNull((await host.AuditAsync(recentEvent)).Before);
        Assert.NotNull((await host.AuditAsync(oldOverride)).After);
        var invite = (await host.AuditAsync(oldInvite)).After;
        Assert.DoesNotContain("email", invite, StringComparison.Ordinal);
        Assert.Contains("member", invite, StringComparison.Ordinal);
        Assert.Equal(0, (await host.RunAsync()).AuditContents);
    }

    [Fact]
    public async Task Deleted_events_are_removed_after_their_period_and_other_events_never()
    {
        await using var api = await ApiTestHost.StartAsync(postgres);
        var email = ApiTestHost.UniqueEmail();
        await api.CreateUserAsync(email);
        using var client = await api.SignedInClientAsync(email);
        var calendarId = await client.CreateCalendarAsync();
        var old = await client.CreateEventIdAsync(EventApi.Timed(calendarId, start: "2020-11-02T18:00:00", end: "2020-11-02T20:00:00"));
        var recent = await client.CreateEventIdAsync(EventApi.Timed(calendarId));
        var alive = await client.CreateEventIdAsync(EventApi.Timed(calendarId, start: "2015-11-02T18:00:00", end: "2015-11-02T20:00:00"));
        await api.ExecuteSqlAsync($"UPDATE events SET deleted_at = now() - interval '91 days' WHERE id = {old}");
        await api.ExecuteSqlAsync($"UPDATE events SET deleted_at = now() - interval '89 days' WHERE id = {recent}");

        var result = await api.QueryAsync(db =>
            new RetentionService(db, Options.Create(new RetentionOptions()), SystemClock.Instance, NullLogger<RetentionService>.Instance).RunAsync(Ct));

        Assert.Equal(1, result.DeletedEvents);
        Assert.Null(await api.StoredEventAsync(old));
        Assert.NotNull(await api.StoredEventAsync(recent));
        Assert.NotNull(await api.StoredEventAsync(alive));
    }

    [Fact]
    public async Task Invites_and_failed_jobs_are_deleted_after_their_period()
    {
        await using var host = await StartAsync();
        var groupId = Guid.CreateVersion7();
        await host.SqlAsync($"SET session_replication_role = replica; INSERT INTO group_invites (id, group_id, token_hash, role, max_uses, uses, expires_at, created_by, created_at, revoked_at) SELECT gen_random_uuid(), {groupId}, sha256(n::text::bytea), 1, 1, 0, now() + e * interval '1 day', gen_random_uuid(), now() - interval '40 days', now() + r * interval '1 day' FROM (VALUES (1, -31, NULL), (2, -29, NULL), (3, 5, -31), (4, 5, -29), (5, 5, NULL)) v(n, e, r)");
        await host.SqlAsync($"INSERT INTO jobs (id, type, payload, run_at, attempts, max_attempts, created_at, dead_at) SELECT gen_random_uuid(), 'x' || n, '{{}}'::jsonb, now(), 1, 1, now() - interval '100 days', now() + d * interval '1 day' FROM (VALUES (1, -15), (2, -13), (3, NULL)) v(n, d)");

        var result = await host.RunAsync();

        Assert.Equal(2, result.Invites);
        Assert.Equal(1, result.FailedJobs);
        Assert.Equal(3, await host.QueryAsync(db => db.GroupInvites.CountAsync(Ct)));
        Assert.Equal(["x2", "x3"], await host.QueryAsync(db => db.Set<Job>().Select(j => j.Type).Order().ToListAsync(Ct)));
    }

    [Fact]
    public async Task Expired_sessions_are_deleted()
    {
        await using var host = await StartAsync();
        await host.SqlAsync($"SET session_replication_role = replica; INSERT INTO user_sessions (id, user_id, created_at, last_seen_at, user_agent) SELECT gen_random_uuid(), gen_random_uuid(), now() - interval '40 days', now() + d * interval '1 day', 'd' || d FROM (VALUES (-15), (-13)) v(d)");

        Assert.Equal(1, (await host.RunAsync()).Sessions);

        Assert.Equal(["d-13"], await host.QueryAsync(db => db.UserSessions.Select(s => s.UserAgent).ToListAsync(Ct)));
    }

    [Fact]
    public async Task Periods_are_configurable_and_zero_keeps_the_data()
    {
        await using var host = await StartAsync(new() { ["Retention:AuditUserAgentDays"] = "7", ["Retention:AuditContentDays"] = "0" });
        var id = await host.AddAuditAsync("event", "event.updated", 400, """{"title":"Doctor"}""");
        var week = await host.AddAuditAsync("event", "event.updated", 8);

        await host.RunAsync();

        Assert.NotNull((await host.AuditAsync(id)).After);
        Assert.Null((await host.AuditAsync(week)).UserAgent);
    }

    [Fact]
    public async Task One_run_handles_more_rows_than_one_batch()
    {
        await using var host = await StartAsync();
        await host.SqlAsync($"INSERT INTO audit_events (id, at, actor_kind, resource_type, resource_id, action, user_agent) SELECT gen_random_uuid(), now() - interval '91 days', 'system', 'group', 'x', 'group.updated', 'a' FROM generate_series(1, 2500)");

        Assert.Equal(2500, (await host.RunAsync()).AuditUserAgents);
        Assert.Equal(0, await host.QueryAsync(db => db.Set<AuditEvent>().CountAsync(e => e.UserAgent != null, Ct)));
    }

    [Fact]
    public async Task The_worker_runs_the_cleanup_as_a_recurring_job()
    {
        await using var host = await StartAsync();
        Assert.Contains(host.Jobs.Services.GetServices<RecurringJob>(), j => j.Type == RetentionJobHandler.JobType);
        var id = await host.AddAuditAsync("event", "event.updated", 91);
        await host.Jobs.EnqueueAsync(RetentionJobHandler.JobType, new { });

        Assert.True(await host.Jobs.Runner.RunNextAsync("test-worker", onProgress: null, Ct));

        Assert.Null((await host.AuditAsync(id)).Ip);
    }

    private async Task<Host> StartAsync(Dictionary<string, string?>? settings = null) =>
        new(await JobTestHost.StartAsync(await postgres.CreateMigratedDatabaseAsync(), new MutableClock(), settings));

    private sealed class Host(JobTestHost jobs) : IAsyncDisposable
    {
        public JobTestHost Jobs => jobs;

        public async Task<RetentionResult> RunAsync()
        {
            await using var scope = jobs.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<RetentionService>().RunAsync(Ct);
        }

        public async Task<T> QueryAsync<T>(Func<AppDbContext, Task<T>> query)
        {
            await using var scope = jobs.Services.CreateAsyncScope();
            return await query(scope.ServiceProvider.GetRequiredService<AppDbContext>());
        }

        public Task SqlAsync(FormattableString sql) => jobs.ExecuteSqlAsync(sql);

        public Task<AuditEvent> AuditAsync(Guid id) => QueryAsync(db => db.Set<AuditEvent>().AsNoTracking().SingleAsync(e => e.Id == id, Ct));

        public Task<Guid> AddAuditAsync(string resourceType, string action, int daysAgo, string? after = null, string? before = null) =>
            QueryAsync(async db =>
            {
                var entry = new AuditEvent
                {
                    Id = Guid.CreateVersion7(),
                    At = jobs.Clock.GetCurrentInstant() - Duration.FromDays(daysAgo),
                    ActorKind = "user",
                    ActorUserId = Guid.CreateVersion7(),
                    ResourceType = resourceType,
                    ResourceId = "x",
                    Action = action,
                    Before = before,
                    After = after,
                    Ip = IPAddress.Parse("192.0.2.7"),
                    UserAgent = "test-agent",
                };
                db.Add(entry);
                await db.SaveChangesAsync(Ct);
                return entry.Id;
            });

        public ValueTask DisposeAsync() => jobs.DisposeAsync();
    }
}
