using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NodaTime;
using SCalenderPlus.Core.Groups;
using SCalenderPlus.Core.Permissions;
using SCalenderPlus.Core.WebImport;
using SCalenderPlus.Infrastructure.Erasures;
using SCalenderPlus.Infrastructure.Retention;
using SCalenderPlus.IntegrationTests.Auth;
using SCalenderPlus.IntegrationTests.Calendars;
using SCalenderPlus.IntegrationTests.Events;
using SCalenderPlus.IntegrationTests.Groups;
using SCalenderPlus.IntegrationTests.Infrastructure;

namespace SCalenderPlus.IntegrationTests.Retention;

/// <summary>Final deletions are recorded by id and repeated when a restored backup brings the subject back.</summary>
[Trait(PostgresFixture.Category, PostgresFixture.Docker)]
public sealed class ErasureTests(PostgresFixture postgres) : IAsyncLifetime
{
    private ApiTestHost _host = null!;
    private HttpClient _mia = null!;
    private Guid _miaId;
    private string _miaEmail = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _host = await ApiTestHost.StartAsync(postgres);
        _miaEmail = ApiTestHost.UniqueEmail();
        _miaId = await _host.CreateUserAsync(_miaEmail);
        _mia = await _host.SignedInClientAsync(_miaEmail);
    }

    public async ValueTask DisposeAsync()
    {
        _mia.Dispose();
        await _host.DisposeAsync();
    }

    [Fact]
    public async Task Deleting_a_calendar_a_group_or_an_old_deleted_event_is_recorded()
    {
        var kept = await _mia.CreateCalendarAsync("Kept");
        var calendar = await _mia.CreateCalendarAsync("Gone");
        var group = await _mia.CreateGroupAsync();
        var oldEvent = await _mia.CreateEventIdAsync(EventApi.Timed(kept));
        await _host.ExecuteSqlAsync($"UPDATE events SET deleted_at = now() - interval '91 days' WHERE id = {oldEvent}");
        await _host.ExecuteSqlAsync($"INSERT INTO erasures (kind, subject_id, erased_at) VALUES ('event', {Guid.CreateVersion7()}, now() - interval '211 days')");

        using (var response = await _mia.SendJsonAsync(HttpMethod.Delete, $"/api/v1/calendars/{calendar}", ifMatch: "*"))
        {
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        }

        using (var response = await _mia.SendJsonAsync(HttpMethod.Delete, $"/api/v1/groups/{group}", ifMatch: "*"))
        {
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        }

        var result = await _host.QueryAsync(db =>
            new RetentionService(db, Options.Create(new RetentionOptions()), SystemClock.Instance, NullLogger<RetentionService>.Instance).RunAsync(Ct));

        Assert.Equal(1, result.DeletedEvents);
        Assert.Equal(1, result.Erasures); // the record older than 210 days
        var recorded = await _host.QueryAsync(db => db.Set<Erasure>().AsNoTracking().Select(e => e.Kind + " " + e.SubjectId).ToListAsync(Ct));
        Assert.Equal(new[] { $"calendar {calendar}", $"event {oldEvent}", $"group {group}" }.Order(StringComparer.Ordinal), recorded.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task The_migrate_command_repeats_deletions_of_subjects_that_are_back()
    {
        // Mia's account, a calendar and a group of Vic, and one of Vic's events were deleted after the backup.
        var mias = await _mia.CreateCalendarAsync("Mia's");
        await _mia.CreateEventIdAsync(EventApi.Timed(mias, "Dentist"));
        var vicEmail = ApiTestHost.UniqueEmail("vic");
        var vicId = await _host.CreateUserAsync(vicEmail);
        using var vic = await _host.SignedInClientAsync(vicEmail);
        var kept = await vic.CreateCalendarAsync("Kept");
        var keptEvent = await vic.CreateEventIdAsync(EventApi.Timed(kept));
        var goneEvent = await vic.CreateEventIdAsync(EventApi.Timed(kept));
        var goneGroup = await vic.CreateGroupAsync("Gone");
        var goneCalendar = await vic.CreateCalendarAsync("Gone", goneGroup);
        var lions = await vic.CreateGroupAsync();
        await _host.AddMemberAsync(lions, _miaId, GroupRole.Member);
        foreach (var (kind, id) in new[] { ("account", _miaId), ("calendar", mias), ("calendar", goneCalendar), ("group", goneGroup), ("event", goneEvent) })
        {
            await _host.ExecuteSqlAsync($"INSERT INTO erasures (kind, subject_id, erased_at) VALUES ({kind}, {id}, now())");
        }

        var emails = (await _host.EmailsToAsync(_miaEmail)).Count;
        Assert.True(await _host.QueryAsync(db => ErasureReplay.IsNeededAsync(db, Ct)));
        var environment = new Dictionary<string, string?>
        {
            ["ConnectionStrings__Default"] = _host.Api.Services.GetRequiredService<IConfiguration>().GetConnectionString("Default"),
            ["App__PublicBaseUrl"] = "https://app.example.test",
        };
        var run = await BackendProcess.RunAsync(BackendProcess.Api, ["migrate"], environment, TimeSpan.FromSeconds(90));

        Assert.True(run.ExitCode == 0, run.Output);
        Assert.Contains("1 accounts, 0 organizations, 1 groups, 2 calendars, 1 events, 0 bookings", run.Output, StringComparison.Ordinal);
        Assert.DoesNotContain(_miaEmail, run.Output, StringComparison.OrdinalIgnoreCase);
        Assert.False(await _host.QueryAsync(db => ErasureReplay.IsNeededAsync(db, Ct)));
        Assert.Equal([vicId], await _host.QueryAsync(db => db.Users.Select(u => u.Id).ToListAsync(Ct)));
        Assert.Equal([kept], await _host.QueryAsync(db => db.Calendars.Select(c => c.Id).ToListAsync(Ct)));
        Assert.Equal([lions], await _host.QueryAsync(db => db.Groups.Select(g => g.Id).ToListAsync(Ct)));
        Assert.Null(await _host.StoredEventAsync(goneEvent));
        Assert.NotNull(await _host.StoredEventAsync(keptEvent));
        Assert.Equal(emails, (await _host.EmailsToAsync(_miaEmail)).Count); // no second goodbye

        var again = await BackendProcess.RunAsync(BackendProcess.Api, ["reapply-erasures"], environment, TimeSpan.FromSeconds(90));
        Assert.True(again.ExitCode == 0, again.Output);
        Assert.Contains("0 accounts, 0 organizations, 0 groups, 0 calendars, 0 events, 0 bookings", again.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_deleted_account_no_longer_approves_imports()
    {
        var vicEmail = ApiTestHost.UniqueEmail("vic");
        await _host.CreateUserAsync(vicEmail);
        using var vic = await _host.SignedInClientAsync(vicEmail);
        var source = new WebImportSource { Id = Guid.CreateVersion7(), CalendarId = await vic.CreateCalendarAsync(), Name = "Club", Url = "https://club.example/events", TimeZone = "Europe/Vienna", IntervalHours = 24 };
        source.Approvers.Add(ImportApprover.For(source.Id, Principal.User(_miaId), notify: true));
        await _host.QueryAsync(async db =>
        {
            db.Add(source);
            return await db.SaveChangesAsync(Ct);
        });
        await _host.ExecuteSqlAsync($"INSERT INTO erasures (kind, subject_id, erased_at) VALUES ('account', {_miaId}, now())");

        Assert.Equal(1, (await _host.Api.Services.GetRequiredService<ErasureReplay>().RunAsync(Ct)).Accounts);

        Assert.Empty(await _host.QueryAsync(db => db.ImportApprovers.ToListAsync(Ct)));
        Assert.Single(await _host.QueryAsync(db => db.WebImportSources.ToListAsync(Ct)));
    }

    [Fact]
    public async Task What_was_handed_over_after_the_backup_is_not_deleted_with_its_former_owner()
    {
        // In the backup Mia owns the calendar and is alone in a group, and another group owns a calendar; none of these has a record.
        var transferred = await _mia.CreateCalendarAsync("Transferred since");
        var vicEmail = ApiTestHost.UniqueEmail("vic");
        var vicId = await _host.CreateUserAsync(vicEmail);
        using var vic = await _host.SignedInClientAsync(vicEmail);
        await vic.CreateGroupAsync("Joined since");
        var group = await _mia.CreateGroupAsync("Gone");
        await _host.AddMemberAsync(group, vicId, GroupRole.Owner);
        var groupCalendar = await _mia.CreateCalendarAsync("Moved out since", group);
        foreach (var (kind, id) in new[] { ("account", _miaId), ("account", vicId), ("group", group) })
        {
            await _host.ExecuteSqlAsync($"INSERT INTO erasures (kind, subject_id, erased_at) VALUES ({kind}, {id}, now())");
        }

        var replay = _host.Api.Services.GetRequiredService<ErasureReplay>();
        var result = await replay.RunAsync(Ct);

        Assert.Equal(0, result.Total);
        Assert.Equal(new[] { $"account {_miaId}", $"account {vicId}", $"group {group}" }.Order(StringComparer.Ordinal), result.KeptBack.Order(StringComparer.Ordinal));
        Assert.Equal(new[] { transferred, groupCalendar }.Order(), (await _host.QueryAsync(db => db.Calendars.Select(c => c.Id).ToListAsync(Ct))).Order());

        // Once they are given to their owners or deleted, the rest follows.
        await _host.ExecuteSqlAsync($"DELETE FROM calendars");
        var again = await replay.RunAsync(Ct);

        Assert.Equal((1, 1), (again.Accounts, again.Groups));
        Assert.Equal([$"account {vicId}"], again.KeptBack); // still alone in "Joined since"
    }

    [Fact]
    public async Task The_command_fails_without_a_database()
    {
        var run = await BackendProcess.RunAsync(BackendProcess.Api, ["reapply-erasures"], new Dictionary<string, string?>(), TimeSpan.FromSeconds(90));

        Assert.NotEqual(0, run.ExitCode);
    }
}
