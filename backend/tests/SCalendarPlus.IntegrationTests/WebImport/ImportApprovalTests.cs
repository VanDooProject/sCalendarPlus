using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NodaTime;
using NodaTime.Text;
using Npgsql;
using SCalendarPlus.Application.Errors;
using SCalendarPlus.Application.WebImport;
using SCalendarPlus.Core.Events;
using SCalendarPlus.Core.Groups;
using SCalendarPlus.Core.Notifications;
using SCalendarPlus.Core.Permissions;
using SCalendarPlus.Core.WebImport;
using SCalendarPlus.Infrastructure.Jobs;
using SCalendarPlus.IntegrationTests.Calendars;
using SCalendarPlus.IntegrationTests.Events;
using SCalendarPlus.IntegrationTests.Groups;
using SCalendarPlus.IntegrationTests.Infrastructure;
using SCalendarPlus.IntegrationTests.Notifications;
using SCalendarPlus.IntegrationTests.Problems;

namespace SCalendarPlus.IntegrationTests.WebImport;

/// <summary>Import from web pages: runs, the approval queue, who approves and who is told (docs/architecture/llm-import.md).</summary>
[Trait(PostgresFixture.Category, PostgresFixture.Docker)]
public sealed class ImportApprovalTests(PostgresFixture postgres) : IAsyncLifetime
{
    private ImportHost _host = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => _host = await ImportHost.StartAsync(postgres);

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public async Task Entries_wait_for_approval_and_only_accepted_ones_reach_the_calendar()
    {
        var olga = await _host.PersonAsync("olga");
        var calendar = await olga.Client.CreateCalendarAsync();
        _host.Web.Events = [Entry("Cup", 30), Entry("Fair", 40)];
        var created = await olga.CreateImportAsync(calendar, hints: "only sports");
        Assert.Equal(("always", 168), ((string?)created["approval"], (int)created["intervalHours"]!));

        await _host.RunDueAsync();

        Assert.Empty(await EventsAsync(calendar));
        Assert.Equal("only sports", _host.Web.LastRequest!.Hints);
        var waiting = (await olga.ApprovalsAsync()).OrderBy(a => (string?)a["proposed"]!["title"], StringComparer.Ordinal).ToList();
        Assert.Equal(["Cup", "Fair"], waiting.Select(a => (string?)a["proposed"]!["title"]));
        Assert.All(waiting, a => Assert.Equal(("create", "Training", "Club page"), ((string?)a["action"], (string?)a["calendar"]!["name"], (string?)a["source"]!["name"])));
        var import = await olga.ImportAsync(calendar);
        Assert.Equal((2, "succeeded", "llm", 2), ((int)import["pendingCount"]!, (string?)import["lastRun"]!["status"], (string?)import["lastRun"]!["method"], (int)import["lastRun"]!["pending"]!));

        Assert.Equal([null], await olga.DecideAsync("accept", waiting[0]));
        Assert.Equal([null], await olga.DecideAsync("reject", waiting[1]));

        var ev = Assert.Single(await EventsAsync(calendar));
        Assert.Equal(("Cup", olga.Id), (ev.Title, ev.CreatorUserId));
        Assert.Empty(await olga.ApprovalsAsync());
        Assert.Equal([ErrorCodes.Conflict], await olga.DecideAsync("accept", waiting[1]));

        // The same page again: nothing new, and the rejected entry stays rejected.
        await _host.NextRunAsync();
        Assert.Empty(await olga.ApprovalsAsync());
        Assert.Single(await EventsAsync(calendar));
        Assert.Equal(["web_import.created", "web_import.entry.accepted", "web_import.entry.rejected"], (await _host.Api.AuditEventsAsync("web_import", (Guid)created["id"]!)).Select(e => e.Action));
    }

    [Fact]
    public async Task Named_users_and_groups_approve_and_get_mail_and_nobody_else_does()
    {
        var olga = await _host.PersonAsync("olga");
        var (mia, silent, adam, vera, zoe) = (await _host.PersonAsync("mia"), await _host.PersonAsync("silent"), await _host.PersonAsync("adam"), await _host.PersonAsync("vera"), await _host.PersonAsync("zoe"));
        var group = await olga.Client.CreateGroupAsync("Lions");
        await _host.Api.AddMemberAsync(group, adam.Id, GroupRole.Member);
        await _host.Api.AddMemberAsync(group, vera.Id, GroupRole.Viewer);
        await _host.Api.AddMemberAsync(group, mia.Id, GroupRole.Viewer);
        await _host.Api.AddMemberAsync(group, silent.Id, GroupRole.Viewer);
        var calendar = await olga.Client.CreateCalendarAsync("Club", group);
        _host.Web.Events = [Entry("Cup", 30)];
        await olga.CreateImportAsync(calendar, new[] { mia.AsApprover(), silent.AsApprover(notify: false), new { principal = new { type = "group", id = group, minRole = "member" }, notify = true } });

        await _host.RunDueAsync();

        // Told: Mia by name, Adam and Olga through the group (member and above); not the silent one, not Vera.
        foreach (var told in new[] { mia, adam, olga })
        {
            var mail = await _host.Api.SingleEmailToAsync(told.Email);
            Assert.Contains("Cup", mail.TextBody, StringComparison.Ordinal);
            Assert.Contains("https://app.example.test/approvals?source=", mail.TextBody, StringComparison.Ordinal);
        }

        Assert.Empty(await _host.Api.EmailsToAsync(silent.Email));
        Assert.Empty(await _host.Api.EmailsToAsync(vera.Email));

        var entry = Assert.Single(await silent.ApprovalsAsync());
        Assert.Empty(await vera.ApprovalsAsync());
        Assert.Empty(await zoe.ApprovalsAsync());
        Assert.Equal([ErrorCodes.NotFound], await vera.DecideAsync("accept", entry));
        using (var edit = await vera.Client.SendJsonAsync(HttpMethod.Patch, $"/api/v1/approvals/{entry["id"]}", new { title = "Mine" }, "*"))
        {
            Assert.Equal(HttpStatusCode.NotFound, edit.StatusCode);
        }

        // Mia may only read the calendar, but the import lets her accept its entries. One approval is enough.
        Assert.Equal([null], await mia.DecideAsync("accept", entry));
        Assert.Equal("Cup", Assert.Single(await EventsAsync(calendar)).Title);
        Assert.Empty(await adam.ApprovalsAsync());
    }

    [Fact]
    public async Task Approvers_who_lose_access_cannot_approve_and_the_managers_step_in()
    {
        var (olga, mia) = (await _host.PersonAsync("olga"), await _host.PersonAsync("mia"));
        var group = await olga.Client.CreateGroupAsync("Lions");
        await _host.Api.AddMemberAsync(group, mia.Id, GroupRole.Viewer);
        var calendar = await olga.Client.CreateCalendarAsync("Club", group);
        _host.Web.Events = [Entry("Cup", 30)];
        await olga.CreateImportAsync(calendar, new[] { mia.AsApprover() });
        await _host.Api.QueryAsync(db => db.GroupMembers.Where(m => m.UserId == mia.Id).ExecuteDeleteAsync(Ct));

        await _host.RunDueAsync();

        Assert.Empty(await mia.ApprovalsAsync());
        Assert.Empty(await _host.Api.EmailsToAsync(mia.Email));
        Assert.Single(await olga.ApprovalsAsync());
        Assert.Single(await _host.Api.EmailsToAsync(olga.Email));
    }

    [Fact]
    public async Task Approvers_must_be_able_to_read_the_calendar()
    {
        var (olga, zoe) = (await _host.PersonAsync("olga"), await _host.PersonAsync("zoe"));
        var calendar = await olga.Client.CreateCalendarAsync();
        var foreign = await zoe.Client.CreateGroupAsync("Tigers");

        await olga.CreateImportAsync(calendar, new[] { zoe.AsApprover() }, expected: HttpStatusCode.BadRequest);
        await olga.CreateImportAsync(calendar, new[] { new { principal = new { type = "group", id = foreign } } }, expected: HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task An_approver_can_correct_an_entry_and_later_runs_keep_the_correction()
    {
        var olga = await _host.PersonAsync("olga");
        var calendar = await olga.Client.CreateCalendarAsync();
        _host.Web.Events = [Entry("Cup", 30)];
        await olga.CreateImportAsync(calendar);
        await _host.RunDueAsync();
        var entry = Assert.Single(await olga.ApprovalsAsync());
        var path = $"/api/v1/approvals/{entry["id"]}";

        using (var missing = await olga.Client.SendJsonAsync(HttpMethod.Patch, path, new { title = "Lions cup" }))
        {
            Assert.Equal(HttpStatusCode.PreconditionRequired, missing.StatusCode);
        }

        using var edited = await olga.Client.SendJsonAsync(HttpMethod.Patch, path, new { title = "Lions cup" }, (string?)entry["etag"]);
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        Assert.True((bool)(await edited.JsonAsync())["edited"]!);
        using (var stale = await olga.Client.SendJsonAsync(HttpMethod.Patch, path, new { title = "Other" }, (string?)entry["etag"]))
        {
            Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        }

        await _host.NextRunAsync();
        entry = Assert.Single(await olga.ApprovalsAsync());
        Assert.Equal("Lions cup", (string?)entry["proposed"]!["title"]);
        Assert.Single(await _host.Api.EmailsToAsync(olga.Email)); // told once per entry
        await olga.DecideAsync("accept", entry);

        // The page still says "Cup": the correction stands and nothing is asked again.
        await _host.NextRunAsync();
        Assert.Empty(await olga.ApprovalsAsync());
        Assert.Equal("Lions cup", Assert.Single(await EventsAsync(calendar)).Title);
    }

    [Fact]
    public async Task Changes_and_disappearances_are_approved_too()
    {
        var olga = await _host.PersonAsync("olga");
        var calendar = await olga.Client.CreateCalendarAsync();
        _host.Web.Events = [Entry("Cup", 60, location: "Hall")];
        await olga.CreateImportAsync(calendar);
        await _host.RunDueAsync();
        await olga.DecideAsync("accept", await olga.ApprovalsAsync());

        _host.Web.Events = [Entry("Cup", 60, location: "Arena")];
        await _host.NextRunAsync();
        var update = Assert.Single(await olga.ApprovalsAsync());
        Assert.Equal(("update", "Hall", "Arena"), ((string?)update["action"], (string?)update["current"]!["location"], (string?)update["proposed"]!["location"]));
        Assert.Equal(["location"], update["changedFields"]!.AsArray().Select(f => (string?)f));
        Assert.Equal("Hall", Assert.Single(await EventsAsync(calendar)).Location);
        await olga.DecideAsync("accept", update);
        var changed = Assert.Single(await EventsAsync(calendar));
        Assert.Equal("Arena", changed.Location);

        // The event's history names the approver.
        using var response = await olga.Client.GetAsync(new Uri($"/api/v1/events/{changed.Id}/revisions", UriKind.Relative), Ct);
        var revisions = (await response.JsonAsync())["items"]!.AsArray().OrderBy(r => (int)r!["revision"]!).ToList();
        Assert.Equal(["Hall", "Arena"], revisions.Select(r => (string?)r!["location"]));
        Assert.Equal(olga.Id, (Guid)revisions[1]!["changedBy"]!["id"]!);

        // Gone from the page: asked after two runs, also if the page itself did not change in between.
        _host.Web.Events = [];
        await _host.NextRunAsync();
        Assert.Empty(await olga.ApprovalsAsync());
        _host.Web.Unchanged = true;
        await _host.NextRunAsync();
        var cancel = Assert.Single(await olga.ApprovalsAsync());
        Assert.Equal("cancel", (string?)cancel["action"]);
        await olga.DecideAsync("accept", cancel);
        Assert.Equal(EventStatus.Cancelled, Assert.Single(await EventsAsync(calendar)).Status);
    }

    [Fact]
    public async Task Sure_entries_can_skip_approval_but_doubtful_and_doubled_ones_do_not()
    {
        var olga = await _host.PersonAsync("olga");
        var calendar = await olga.Client.CreateCalendarAsync();
        var day = Day(50);
        var existing = await olga.Client.CreateEventIdAsync(EventApi.Timed(calendar, "Summer party", day + "T18:00:00", day + "T20:00:00"));
        _host.Web.Events = [Entry("Cup", 30), Entry("Maybe", 40, confidence: 0.5), Entry("Summer Party!", 50)];
        await olga.CreateImportAsync(calendar, approval: "when_unsure");

        await _host.RunDueAsync();

        Assert.Equal(["Cup", "Summer party"], (await EventsAsync(calendar)).Select(e => e.Title).Order());
        var waiting = await olga.ApprovalsAsync();
        Assert.Equal(["Maybe", "Summer Party!"], waiting.Select(a => (string?)a["proposed"]!["title"]).Order());
        Assert.Equal(existing, (Guid)waiting.Single(a => a["duplicateOf"] is not null)["duplicateOf"]!["id"]!);
    }

    [Fact]
    public async Task Failing_sources_pause_themselves_and_can_be_resumed()
    {
        var olga = await _host.PersonAsync("olga");
        var calendar = await olga.Client.CreateCalendarAsync();
        _host.Web.Failure = ImportRunErrors.BlockedByRobots;
        await olga.CreateImportAsync(calendar);
        for (var i = 0; i < 5; i++)
        {
            _host.Clock.Advance(Duration.FromDays(1)); // retries come sooner than the weekly runs
            await _host.RunDueAsync();
        }

        var import = await olga.ImportAsync(calendar);
        Assert.Equal(("too_many_failures", "failed", ImportRunErrors.BlockedByRobots), ((string?)import["pausedReason"], (string?)import["lastRun"]!["status"], (string?)import["lastRun"]!["error"]));
        using (var run = await olga.Client.SendJsonAsync(HttpMethod.Post, $"/api/v1/web-imports/{import["id"]}/run"))
        {
            await ProblemResponse.AssertProblemAsync(run, HttpStatusCode.Conflict, ErrorCodes.Conflict);
        }

        _host.Web.Failure = null;
        _host.Web.Events = [Entry("Cup", 90)];
        using var resumed = await olga.Client.SendJsonAsync(HttpMethod.Patch, $"/api/v1/web-imports/{import["id"]}", new { paused = false }, (string?)import["etag"]);
        Assert.Equal(HttpStatusCode.OK, resumed.StatusCode);
        await _host.RunDueAsync();
        Assert.Single(await olga.ApprovalsAsync());
        using var runs = await olga.Client.GetAsync(new Uri($"/api/v1/web-imports/{import["id"]}/runs", UriKind.Relative), Ct);
        Assert.Equal(["succeeded", "failed", "failed", "failed", "failed", "failed"], (await runs.JsonAsync())["items"]!.AsArray().Select(r => (string?)r!["status"]));
    }

    [Fact]
    public async Task Deleting_an_import_drops_its_queue_and_keeps_the_events()
    {
        var olga = await _host.PersonAsync("olga");
        var calendar = await olga.Client.CreateCalendarAsync();
        _host.Web.Events = [Entry("Cup", 30), Entry("Fair", 40)];
        var import = await olga.CreateImportAsync(calendar);
        await _host.RunDueAsync();
        await olga.DecideAsync("accept", (await olga.ApprovalsAsync())[0]);

        using var deleted = await olga.Client.SendJsonAsync(HttpMethod.Delete, $"/api/v1/web-imports/{import["id"]}", ifMatch: "*");

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Empty(await olga.ApprovalsAsync());
        Assert.Single(await EventsAsync(calendar));
        Assert.Equal(1, await _host.Api.QueryAsync(db => db.ImportRuns.CountAsync(r => r.BillingOwnerId == olga.Id && r.SourceId == null, Ct)));
    }

    [Fact]
    public async Task Access_lost_while_the_page_is_read_stops_the_run()
    {
        var (olga, mia) = (await _host.PersonAsync("olga"), await _host.PersonAsync("mia"));
        var calendar = await olga.Client.CreateCalendarAsync();
        await _host.Api.GrantAsync(calendar, mia.Id, CalendarLevel.Manage);
        _host.Web.Events = [Entry("Cup", 30)];
        await mia.CreateImportAsync(calendar, approval: "when_unsure");
        _host.Web.DuringFetch = () => _host.Api.ExecuteSqlAsync($"DELETE FROM calendar_grants WHERE calendar_id = {calendar}");

        await _host.RunDueAsync();

        Assert.Empty(await EventsAsync(calendar));
        Assert.Empty(await olga.ApprovalsAsync());
        Assert.Equal(WebImportSource.PausedCreatorLostAccess, await _host.Api.QueryAsync(db => db.WebImportSources.Select(s => s.PausedReason).SingleAsync(Ct)));
    }

    [Fact]
    public async Task An_approval_that_starts_during_the_removal_of_the_approver_is_refused()
    {
        var (olga, mia) = (await _host.PersonAsync("olga"), await _host.PersonAsync("mia"));
        var calendar = await olga.Client.CreateCalendarAsync();
        await _host.Api.GrantAsync(calendar, mia.Id, CalendarLevel.Read);
        _host.Web.Events = [Entry("Cup", 30)];
        await olga.CreateImportAsync(calendar, new[] { mia.AsApprover() });
        await _host.RunDueAsync();
        var waiting = await mia.ApprovalsAsync();

        // A revocation holds the calendar's row (AccessFence) until it commits.
        await using var connection = new NpgsqlConnection(_host.Api.Api.Services.GetRequiredService<IConfiguration>().GetConnectionString("Default"));
        await connection.OpenAsync(Ct);
        await using var revocation = await connection.BeginTransactionAsync(Ct);
        await using var command = new NpgsqlCommand("SELECT 1 FROM calendars WHERE id = $1 FOR UPDATE", connection, revocation) { Parameters = { new() { Value = calendar } } };
        await command.ExecuteNonQueryAsync(Ct);
        await using var delete = new NpgsqlCommand("DELETE FROM calendar_grants WHERE calendar_id = $1", connection, revocation) { Parameters = { new() { Value = calendar } } };
        await delete.ExecuteNonQueryAsync(Ct);
        var accepting = mia.DecideAsync("accept", waiting);
        await Task.Delay(500, Ct);
        Assert.False(accepting.IsCompleted);
        await revocation.CommitAsync(Ct);

        Assert.Equal(["not_found"], await accepting);
        Assert.Empty(await EventsAsync(calendar));
    }

    [Fact]
    public async Task Without_email_approvals_work_and_nothing_is_queued()
    {
        await using var host = await ImportHost.StartAsync(postgres, s => s["Email:Enabled"] = "false");
        var olga = await host.PersonAsync("olga");
        var calendar = await olga.Client.CreateCalendarAsync();
        host.Web.Events = [Entry("Cup", 30)];
        await olga.CreateImportAsync(calendar);

        await host.RunDueAsync();

        Assert.Empty(await host.Api.EmailsToAsync(olga.Email));
        Assert.Equal([null], await olga.DecideAsync("accept", await olga.ApprovalsAsync()));
    }

    [Fact]
    public async Task A_linked_Telegram_chat_is_told_even_without_email()
    {
        await using var telegram = await FakeTelegram.StartAsync();
        await using var host = await ImportHost.StartAsync(postgres, s =>
        {
            telegram.Configure(s);
            s["Email:Enabled"] = "false";
        });
        var olga = await host.PersonAsync("olga");
        await host.Api.QueryAsync(async db =>
        {
            var link = new TelegramLink { UserId = olga.Id };
            link.Link(5, "@olga", host.Clock.GetCurrentInstant());
            db.TelegramLinks.Add(link);
            return await db.SaveChangesAsync(Ct);
        });
        var calendar = await olga.Client.CreateCalendarAsync();
        host.Web.Events = [Entry("Cup", 30)];
        await olga.CreateImportAsync(calendar);

        await host.RunDueAsync();

        var payload = Assert.Single(await host.Api.QueryAsync(db => db.Set<Job>().Where(j => j.Type == "telegram.send").Select(j => j.Payload).ToListAsync(Ct)));
        var html = (string?)JsonNode.Parse(payload)!["html"];
        Assert.Contains("Cup", html, StringComparison.Ordinal);
        Assert.Contains("https://app.example.test/approvals?source=", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_plan_limits_imports_runs_interval_and_publishing_without_approval()
    {
        await using var host = await ImportHost.StartAsync(postgres, s =>
        {
            s["Billing:Provider"] = "stripe"; // everybody is in the trial, which keeps the import limits of Free
            s["Plans:Free:Import:LlmRunsPerMonth"] = "1";
        });
        var olga = await host.PersonAsync("olga");
        var calendar = await olga.Client.CreateCalendarAsync();
        var refused = await olga.CreateImportAsync(calendar, approval: "when_unsure", expected: HttpStatusCode.PaymentRequired);
        Assert.Equal(ErrorCodes.FeatureNotInPlan, (string?)refused["code"]);
        var import = await olga.CreateImportAsync(calendar);
        refused = await olga.CreateImportAsync(calendar, expected: HttpStatusCode.PaymentRequired);
        Assert.Equal((ErrorCodes.PlanLimitReached, "web_imports"), ((string?)refused["code"], (string?)refused["limit"]!["key"]));
        Assert.Equal("free", (string?)refused["plan"]);
        using (var faster = await olga.Client.SendJsonAsync(HttpMethod.Patch, $"/api/v1/web-imports/{import["id"]}", new { intervalHours = 1 }, "*"))
        {
            await ProblemResponse.AssertProblemAsync(faster, HttpStatusCode.PaymentRequired, ErrorCodes.FeatureNotInPlan);
        }

        await host.RunDueAsync();
        using (var again = await olga.Client.SendJsonAsync(HttpMethod.Post, $"/api/v1/web-imports/{import["id"]}/run"))
        {
            Assert.Equal(HttpStatusCode.Accepted, again.StatusCode);
        }

        host.Clock.Advance(Duration.FromMinutes(1));
        await host.RunDueAsync();
        var runs = await host.Api.QueryAsync(db => db.ImportRuns.OrderBy(r => r.StartedAt).Select(r => r.Error).ToListAsync(Ct));

        // At the turn of a month the second run has a new quota.
        var (first, second) = (host.Clock.GetCurrentInstant() - Duration.FromMinutes(1), host.Clock.GetCurrentInstant());
        Assert.Equal([null, first.InUtc().Month == second.InUtc().Month ? ImportRunErrors.QuotaExceeded : null], runs);
    }

    [Fact]
    public async Task Deleting_a_group_removes_it_from_the_approvers()
    {
        var olga = await _host.PersonAsync("olga");
        var group = await olga.Client.CreateGroupAsync("Lions");
        var calendar = await olga.Client.CreateCalendarAsync();
        using (var share = await olga.Client.SendJsonAsync(HttpMethod.Post, $"/api/v1/calendars/{calendar}/grants", new { principal = new { type = "group", id = group }, level = "read" }))
        {
            Assert.Equal(HttpStatusCode.Created, share.StatusCode);
        }

        await olga.CreateImportAsync(calendar, new[] { new { principal = new { type = "group", id = group } } });
        Assert.Equal("Lions", (string?)Assert.Single((await olga.ImportAsync(calendar))["approvers"]!.AsArray())!["name"]);

        using var deleted = await olga.Client.SendJsonAsync(HttpMethod.Delete, $"/api/v1/groups/{group}", ifMatch: "*");

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Empty((await olga.ImportAsync(calendar))["approvers"]!.AsArray());
    }

    private string Day(int days) => LocalDatePattern.Iso.Format((_host.Clock.GetCurrentInstant() + Duration.FromDays(days)).InUtc().Date);

    private ExtractedEvent Entry(string title, int inDays, string? location = null, double confidence = 0.95) =>
        new(title, Day(inDays) + "T18:00", Location: location, Url: "/" + title.ToLowerInvariant().Replace(' ', '-'), Confidence: confidence);

    private Task<List<Event>> EventsAsync(Guid calendarId) =>
        _host.Api.QueryAsync(db => db.Set<Event>().AsNoTracking().Where(e => e.CalendarId == calendarId && e.DeletedAt == null).OrderBy(e => e.StartUtc).ToListAsync(Ct));
}
