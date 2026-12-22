using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NodaTime;
using Npgsql;
using SCalenderPlus.Application.Accounts;
using SCalenderPlus.Core.Calendars;
using SCalenderPlus.Core.Groups;
using SCalenderPlus.Core.Permissions;
using SCalenderPlus.IntegrationTests.Auth;
using SCalenderPlus.IntegrationTests.Calendars;
using SCalenderPlus.IntegrationTests.Groups;
using SCalenderPlus.IntegrationTests.Infrastructure;

namespace SCalenderPlus.IntegrationTests.Events;

/// <summary>
/// Issue #64: writes that depend on access are serialized with changes of access. The interleavings are forced: a
/// second database session holds a row the first request needs late in its transaction (the event for writes, the
/// audit table for access changes), the other request starts meanwhile and must wait for the first one's commit.
/// Olga owns the group Lions and its calendar "Club"; Mia is a member (contribute, may edit through a grant).
/// </summary>
[Trait(PostgresFixture.Category, PostgresFixture.Docker)]
public sealed class AccessFenceTests(PostgresFixture postgres) : IAsyncLifetime
{
    private ApiTestHost _host = null!;
    private HttpClient _olga = null!;
    private HttpClient _mia = null!;
    private Guid _miaId;
    private Guid _lions;
    private Guid _club;
    private Guid _event;
    private Guid _grant;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _host = await ApiTestHost.StartAsync(postgres);
        (_, _olga) = await PersonAsync("olga");
        (_miaId, _mia) = await PersonAsync("mia");
        _lions = await _olga.CreateGroupAsync("Lions");
        await _host.AddMemberAsync(_lions, _miaId, GroupRole.Member);
        _club = await _olga.CreateCalendarAsync("Club", _lions);
        _event = await _olga.CreateEventIdAsync(EventApi.Timed(_club));
    }

    public async ValueTask DisposeAsync()
    {
        _olga.Dispose();
        _mia.Dispose();
        await _host.DisposeAsync();
    }

    public static TheoryData<string> Writes => ["update", "delete", "create", "invite", "overrides", "import", "share-link"];

    [Theory]
    [MemberData(nameof(Writes))]
    public async Task A_write_that_starts_during_a_grant_removal_is_refused(string write)
    {
        await GrantMiaAsync();
        await _host.ExecuteSqlAsync($"DELETE FROM group_members WHERE group_id = {_lions} AND user_id = {_miaId}"); // the grant is her only access

        await AssertRefusedDuringAsync(() => _olga.SendJsonAsync(HttpMethod.Delete, $"/api/v1/calendars/{_club}/grants/{_grant}", ifMatch: "*"), write);
    }

    [Theory]
    [MemberData(nameof(Writes))]
    public async Task A_write_that_starts_during_a_member_removal_is_refused(string write)
    {
        await RoleDefaultsAsync("manage");

        await AssertRefusedDuringAsync(() => _olga.SendJsonAsync(HttpMethod.Delete, $"/api/v1/groups/{_lions}/members/{_miaId}", ifMatch: "*"), write);
    }

    [Theory]
    [MemberData(nameof(Writes))]
    public async Task A_write_that_starts_while_role_defaults_are_lowered_is_refused(string write)
    {
        await RoleDefaultsAsync("manage");

        await AssertRefusedDuringAsync(() => _olga.SendJsonAsync(HttpMethod.Patch, $"/api/v1/calendars/{_club}", new { groupRoleDefaults = new { member = "none" } }, ifMatch: "*"), write);
    }

    [Fact]
    public async Task Event_access_through_a_group_of_another_calendar_is_fenced_by_the_membership()
    {
        // Mia edits the event only through "group: Friends → edit"; Friends has no access to the club's calendar.
        var friends = await _olga.CreateGroupAsync("Friends");
        await _host.AddMemberAsync(friends, _miaId, GroupRole.Member);
        await _host.ExecuteSqlAsync($"DELETE FROM group_members WHERE group_id = {_lions} AND user_id = {_miaId}");
        await _olga.SetOverridesAsync(_event, EventApi.Group(friends, "edit"));

        await AssertRefusedDuringAsync(() => _olga.SendJsonAsync(HttpMethod.Delete, $"/api/v1/groups/{friends}/members/{_miaId}", ifMatch: "*"), "update");
    }

    [Theory]
    [InlineData("grant")]
    [InlineData("member")]
    [InlineData("group")]
    public async Task A_revocation_that_starts_during_an_override_replacement_removes_the_new_share(string revocation)
    {
        var club = _club;
        if (revocation == "grant")
        {
            await GrantMiaAsync();
            await _host.ExecuteSqlAsync($"DELETE FROM group_members WHERE group_id = {_lions} AND user_id = {_miaId}");
        }
        else if (revocation == "group")
        {
            // A group that owns calendars can't be deleted: share a personal calendar with it instead.
            club = await _olga.CreateCalendarAsync("Private");
            await _host.GrantGroupAsync(club, _lions, CalendarLevel.Read);
            await AssertStatusAsync(HttpStatusCode.NoContent, _olga.SendJsonAsync(HttpMethod.Delete, $"/api/v1/calendars/{_club}", ifMatch: "*"));
        }

        var shared = revocation == "group" ? await _olga.CreateEventIdAsync(EventApi.Timed(club)) : _event;
        await using var blocker = await BlockAsync($"SELECT 1 FROM events WHERE id = '{shared}' FOR UPDATE");
        var share = _olga.PutOverridesAsync(shared, [EventApi.Everyone("none"), EventApi.User(_miaId, "edit")]);
        await WaitForLockWaitsAsync(1);
        var revoke = revocation switch
        {
            "grant" => _olga.SendJsonAsync(HttpMethod.Delete, $"/api/v1/calendars/{club}/grants/{_grant}", ifMatch: "*"),
            "member" => _olga.SendJsonAsync(HttpMethod.Delete, $"/api/v1/groups/{_lions}/members/{_miaId}", ifMatch: "*"),
            _ => _olga.SendJsonAsync(HttpMethod.Delete, $"/api/v1/groups/{_lions}", ifMatch: "*"),
        };
        await WaitForLockWaitsAsync(2);
        await blocker.CommitAsync();

        await AssertStatusAsync(HttpStatusCode.OK, share);
        await AssertStatusAsync(HttpStatusCode.NoContent, revoke);
        Assert.DoesNotContain(await _host.StoredOverridesAsync(shared), o => o.PrincipalId == _miaId);
        Assert.Equal("none", await _mia.LevelOnAsync(shared));
    }

    [Fact]
    public async Task An_account_purge_that_starts_during_an_override_replacement_removes_the_new_share()
    {
        var requestedAt = SystemClock.Instance.GetCurrentInstant().Minus(Duration.FromDays(15));
        requestedAt = Instant.FromUnixTimeSeconds(requestedAt.ToUnixTimeSeconds());
        await _host.ExecuteSqlAsync($"UPDATE users SET deleted_at = {requestedAt} WHERE id = {_miaId}");
        await using var blocker = await BlockAsync($"SELECT 1 FROM events WHERE id = '{_event}' FOR UPDATE");
        var share = _olga.PutOverridesAsync(_event, [EventApi.User(_miaId, "edit")]);
        await WaitForLockWaitsAsync(1);
        await using var scope = _host.Api.Services.CreateAsyncScope();
        var purge = scope.ServiceProvider.GetRequiredService<AccountPurgeService>().PurgeAsync(_miaId, requestedAt, Ct);
        await WaitForLockWaitsAsync(2);
        await blocker.CommitAsync();

        await AssertStatusAsync(HttpStatusCode.OK, share);
        Assert.True(await purge);
        Assert.DoesNotContain(await _host.StoredOverridesAsync(_event), o => o.PrincipalId == _miaId);
    }

    [Fact]
    public async Task Writes_of_different_people_do_not_wait_for_each_other()
    {
        await RoleDefaultsAsync("edit");
        await using var blocker = await BlockAsync($"SELECT 1 FROM events WHERE id = '{_event}' FOR UPDATE");
        var blocked = _olga.SendJsonAsync(HttpMethod.Patch, $"/api/v1/events/{_event}", new { title = "Olga" }, ifMatch: "*");
        await WaitForLockWaitsAsync(1);

        await _mia.CreateEventIdAsync(EventApi.Timed(_club, title: "Mia")); // completes while Olga's write is open

        Assert.False(blocked.IsCompleted);
        await blocker.CommitAsync();
        await AssertStatusAsync(HttpStatusCode.OK, blocked);
    }

    [Fact]
    public async Task Concurrent_revocations_and_writes_never_deadlock_or_leave_a_share()
    {
        await _host.ExecuteSqlAsync($"DELETE FROM group_members WHERE group_id = {_lions} AND user_id = {_miaId}");
        for (var round = 0; round < 10; round++)
        {
            await _host.AddMemberAsync(_lions, _miaId, GroupRole.Admin);
            var own = await _mia.CreateEventIdAsync(EventApi.Timed(_club, title: "Mine"));
            Task<HttpResponseMessage>[] requests =
            [
                _mia.SendJsonAsync(HttpMethod.Patch, $"/api/v1/events/{_event}", new { title = $"Round {round}" }, ifMatch: "*"),
                _mia.SendJsonAsync(HttpMethod.Post, "/api/v1/events", EventApi.Timed(_club)),
                _olga.PutOverridesAsync(_event, [EventApi.User(_miaId, "edit")]),
                _mia.PutOverridesAsync(own, [EventApi.Everyone("none"), EventApi.User(_miaId, "edit")]),
                _olga.SendJsonAsync(HttpMethod.Patch, $"/api/v1/calendars/{_club}", new { groupRoleDefaults = new { member = round % 2 == 0 ? "read" : "edit" } }, ifMatch: "*"),
                _olga.SendJsonAsync(HttpMethod.Delete, $"/api/v1/groups/{_lions}/members/{_miaId}", ifMatch: "*"),
                _olga.SendJsonAsync(HttpMethod.Post, "/api/v1/calendars", new { name = "Extra", defaultTimeZone = "Europe/Berlin", groupId = _lions }),
            ];
            var responses = await Task.WhenAll(requests);
            foreach (var response in responses)
            {
                Assert.True((int)response.StatusCode < 500, await response.Content.ReadAsStringAsync(Ct));
            }

            Assert.True(responses[5].StatusCode == HttpStatusCode.NoContent, await responses[5].Content.ReadAsStringAsync(Ct));

            // Replacements after the removal are decided without Mia's membership: an owner may still share outside
            // the group on purpose, but nothing gives Mia the calendar back.
            Assert.DoesNotContain(await _host.StoredOverridesAsync(own), o => o.PrincipalId == _miaId);
            using var create = await _mia.SendJsonAsync(HttpMethod.Post, "/api/v1/events", EventApi.Timed(_club));
            Assert.Equal(HttpStatusCode.NotFound, create.StatusCode);
        }
    }

    /// <summary>Runs <paramref name="revoke"/> up to its commit, starts Mia's write, lets both finish: the write must be refused and change nothing.</summary>
    private async Task AssertRefusedDuringAsync(Func<Task<HttpResponseMessage>> revoke, string write)
    {
        var before = (await _host.StoredEventAsync(_event))!;
        var changes = (await _host.ChangesAsync(_club)).Count;

        await using var blocker = await BlockAsync("LOCK TABLE audit_events IN SHARE MODE"); // stops the INSERT of the audit row
        var revoking = revoke();
        await WaitForLockWaitsAsync(1);
        var writing = write switch
        {
            "update" => _mia.SendJsonAsync(HttpMethod.Patch, $"/api/v1/events/{_event}", new { title = "Too late" }, ifMatch: "*"),
            "delete" => _mia.SendJsonAsync(HttpMethod.Delete, $"/api/v1/events/{_event}", ifMatch: "*"),
            "create" => _mia.SendJsonAsync(HttpMethod.Post, "/api/v1/events", EventApi.Timed(_club)),
            "import" => UploadAsync(_mia),
            "share-link" => _mia.SendJsonAsync(HttpMethod.Post, $"/api/v1/calendars/{_club}/share-links", new { level = "read" }),
            "invite" => _mia.SendJsonAsync(HttpMethod.Post, $"/api/v1/events/{_event}/attendees", new { userIds = new[] { _miaId } }),
            _ => _mia.PutOverridesAsync(_event, [EventApi.Everyone("read")]),
        };
        await WaitForLockWaitsAsync(2);
        await blocker.CommitAsync();

        using (var revoked = await revoking)
        {
            Assert.True(revoked.IsSuccessStatusCode, await revoked.Content.ReadAsStringAsync(Ct));
        }

        await AssertStatusAsync(HttpStatusCode.NotFound, writing);
        var after = (await _host.StoredEventAsync(_event))!;
        Assert.Equal((before.Title, before.DeletedAt, before.HasOverrides), (after.Title, after.DeletedAt, after.HasOverrides));
        Assert.Equal(changes, (await _host.ChangesAsync(_club)).Count);
        Assert.False(await _host.QueryAsync(db => Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.AnyAsync(
            db.ShareLinks.Where(l => l.CalendarId == _club), Ct)));
    }

    private async Task<HttpResponseMessage> UploadAsync(HttpClient client)
    {
        const string File = "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//test//EN\r\nBEGIN:VEVENT\r\nUID:fence@test\r\nDTSTAMP:20261001T080000Z\r\n"
            + "DTSTART:20261005T080000Z\r\nDTEND:20261005T090000Z\r\nSUMMARY:Imported\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n";
        using var content = new StringContent(File, System.Text.Encoding.UTF8, "text/calendar");
        return await client.PostAsync(new Uri($"/api/v1/calendars/{_club}/ics-upload?dryRun=false", UriKind.Relative), content, Ct);
    }

    private async Task GrantMiaAsync()
    {
        await _host.GrantAsync(_club, _miaId, CalendarLevel.Manage);
        _grant = await _host.QueryAsync(db => Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.SingleAsync(
            db.CalendarGrants.Where(g => g.CalendarId == _club && g.PrincipalId == _miaId).Select(g => g.Id), Ct));
    }

    private async Task RoleDefaultsAsync(string member) =>
        await AssertStatusAsync(HttpStatusCode.OK, _olga.SendJsonAsync(HttpMethod.Patch, $"/api/v1/calendars/{_club}", new { groupRoleDefaults = new { member } }, ifMatch: "*"));

    private async Task<(Guid Id, HttpClient Client)> PersonAsync(string name)
    {
        var email = ApiTestHost.UniqueEmail(name);
        var id = await _host.CreateUserAsync(email, displayName: name);
        return (id, await _host.SignedInClientAsync(email));
    }

    private static async Task AssertStatusAsync(HttpStatusCode expected, Task<HttpResponseMessage> request)
    {
        using var response = await request;
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
    }

    private string ConnectionString =>
        _host.Api.Services.GetRequiredService<IConfiguration>().GetConnectionString("Default")!;

    /// <summary>A second session holding the locks of <paramref name="sql"/> until <see cref="Blocker.CommitAsync"/>.</summary>
    private async Task<Blocker> BlockAsync(string sql)
    {
        var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync(Ct);
        var transaction = await connection.BeginTransactionAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        await command.ExecuteNonQueryAsync(Ct);
        return new Blocker(connection, transaction);
    }

    /// <summary>Waits until <paramref name="count"/> sessions of this test's database wait for a lock (fails after 15 s: the request did not wait).</summary>
    private async Task WaitForLockWaitsAsync(int count)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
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

    private sealed class Blocker(NpgsqlConnection connection, NpgsqlTransaction transaction) : IAsyncDisposable
    {
        public Task CommitAsync() => transaction.CommitAsync(Ct);

        public async ValueTask DisposeAsync()
        {
            await transaction.DisposeAsync();
            await connection.DisposeAsync();
        }
    }
}
