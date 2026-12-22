using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using SCalendarPlus.Application.Errors;
using SCalendarPlus.Core.Groups;
using SCalendarPlus.Core.Permissions;
using SCalendarPlus.IntegrationTests.Auth;
using SCalendarPlus.IntegrationTests.Events;
using SCalendarPlus.IntegrationTests.Groups;
using SCalendarPlus.IntegrationTests.Infrastructure;
using SCalendarPlus.IntegrationTests.Problems;

namespace SCalendarPlus.IntegrationTests.Calendars;

/// <summary>M7: <c>POST /calendars/{id}/transfer</c> between users and groups (permissions.md §4.6, plans.md "Downgrades").</summary>
[Trait(PostgresFixture.Category, PostgresFixture.Docker)]
public sealed class CalendarTransferTests(PostgresFixture postgres) : IAsyncLifetime
{
    private readonly List<HttpClient> _clients = [];
    private ApiTestHost _host = null!;
    private HttpClient _olga = null!;
    private Guid _olgaId;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _host = await ApiTestHost.StartAsync(postgres, settings =>
        {
            settings["Billing:Provider"] = "stripe";
            settings["Plans:TrialDays"] = "0"; // new accounts are on Free
            settings["Plans:Free:OwnedCalendars"] = "2";
        });
        (_olgaId, _olga) = await PersonAsync("olga");
    }

    public async ValueTask DisposeAsync()
    {
        _clients.ForEach(c => c.Dispose());
        await _host.DisposeAsync();
    }

    [Fact]
    public async Task A_personal_calendar_moves_to_a_group_with_events_and_other_grants()
    {
        var groupId = await _olga.CreateGroupAsync();
        var (_, mia) = await MemberAsync(groupId, "mia", GroupRole.Member);
        var (eveId, eve) = await PersonAsync("eve");
        var id = await _olga.CreateCalendarAsync("Training");
        await _host.GrantAsync(id, eveId, CalendarLevel.Edit);
        await _host.GrantGroupAsync(id, groupId, CalendarLevel.Edit);
        var eventId = await _olga.CreateEventIdAsync(EventApi.Timed(id));
        var versions = (Calendar: await _host.CalendarAclVersionAsync(id), Group: await _host.GroupAclVersionAsync(groupId), User: await _host.UserAclVersionAsync(_olgaId));

        var body = await TransferAsync(_olga, id, new { groupId, groupRoleDefaults = new { member = "read" } });

        Assert.Equal("group", (string?)body["owner"]!["type"]);
        Assert.Equal(groupId, (Guid)body["owner"]!["id"]!);
        Assert.Equal("owner", (string?)body["myLevel"]);
        Assert.Equal("read", (string?)body["groupRoleDefaults"]!["member"]);
        Assert.False((bool)body["frozen"]!);

        // The group's own grant went (its members follow the role defaults now), Eve's stayed.
        Assert.Equal("read", await mia.LevelOnAsync(eventId));
        Assert.Equal("edit", await eve.LevelOnAsync(eventId));
        Assert.Equal([$"user:{eveId}"], await PrincipalsAsync(id));

        Assert.True(await _host.CalendarAclVersionAsync(id) > versions.Calendar);
        Assert.True(await _host.GroupAclVersionAsync(groupId) > versions.Group);
        Assert.True(await _host.UserAclVersionAsync(_olgaId) > versions.User);
        var audit = Assert.Single(await _host.AuditEventsAsync("calendar", id), a => a.Action == "calendar.transferred");
        Assert.Equal($"user:{_olgaId}", (string?)JsonNode.Parse(audit.Before!)!["owner"]);
        Assert.StartsWith($"group:{groupId}", (string?)JsonNode.Parse(audit.After!)!["owner"], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Taking_a_group_calendar_over_keeps_the_groups_access_by_role()
    {
        var groupId = await _olga.CreateGroupAsync();
        var (_, adam) = await MemberAsync(groupId, "adam", GroupRole.Admin);
        var (_, mia) = await MemberAsync(groupId, "mia", GroupRole.Member);
        var (_, vic) = await MemberAsync(groupId, "vic", GroupRole.Viewer);
        var id = await _olga.CreateCalendarAsync("Club", groupId, new { viewer = "none" });

        var body = await TransferAsync(_olga, id, new { });

        Assert.Equal(_olgaId, (Guid)body["owner"]!["id"]!);
        Assert.Null(body["groupRoleDefaults"]);
        Assert.Equal("manage", (string?)(await adam.GetCalendarAsync(id)).Body["myLevel"]);
        Assert.Equal("contribute", (string?)(await mia.GetCalendarAsync(id)).Body["myLevel"]);
        await AssertHiddenAsync(vic, id);

        // … and back: the grants of the group are replaced by role defaults again.
        await TransferAsync(_olga, id, new { groupId });
        Assert.Empty(await PrincipalsAsync(id));
        Assert.Equal("read", (string?)(await vic.GetCalendarAsync(id)).Body["myLevel"]);
    }

    [Fact]
    public async Task Role_defaults_below_a_lower_role_never_raise_anyone()
    {
        var groupId = await _olga.CreateGroupAsync();
        var (_, adam) = await MemberAsync(groupId, "adam", GroupRole.Admin);
        var (_, mia) = await MemberAsync(groupId, "mia", GroupRole.Member);
        var id = await _olga.CreateCalendarAsync("Club", groupId, new { admin = "read", member = "edit" });

        await TransferAsync(_olga, id, new { });

        Assert.Equal("read", (string?)(await adam.GetCalendarAsync(id)).Body["myLevel"]);
        Assert.Equal("read", (string?)(await mia.GetCalendarAsync(id)).Body["myLevel"]);
    }

    [Fact]
    public async Task Without_keepGroupAccess_members_lose_the_calendar_and_their_event_shares()
    {
        var groupId = await _olga.CreateGroupAsync();
        var (miaId, mia) = await MemberAsync(groupId, "mia", GroupRole.Member);
        var id = await _olga.CreateCalendarAsync("Club", groupId);
        var eventId = await _olga.CreateEventIdAsync(EventApi.Timed(id));
        await _olga.SetOverridesAsync(eventId, EventApi.User(miaId, "edit"));

        await TransferAsync(_olga, id, new { keepGroupAccess = false });

        await AssertHiddenAsync(mia, id);
        Assert.Empty(await _host.StoredOverridesAsync(eventId));
        Assert.Empty(await PrincipalsAsync(id));
    }

    [Fact]
    public async Task Over_the_new_owners_limit_it_needs_consent_and_freezes_only_this_calendar()
    {
        var (gretaId, greta) = await PersonAsync("greta");
        var groupId = await greta.CreateGroupAsync();
        await _host.AddMemberAsync(groupId, _olgaId, GroupRole.Admin);
        var hers = new[] { await greta.CreateCalendarAsync("One"), await greta.CreateCalendarAsync("Two") };
        var id = await _olga.CreateCalendarAsync("Training");

        using var refused = await SendAsync(_olga, id, new { groupId });
        var problem = await ProblemResponse.AssertProblemAsync(refused, HttpStatusCode.Conflict, ErrorCodes.TransferWouldFreeze);
        Assert.Equal("owned_calendars", (string?)problem["limit"]!["key"]);
        Assert.Equal(2, (int)problem["limit"]!["max"]!);
        Assert.Equal("free", (string?)problem["plan"]);
        Assert.Equal("user", (string?)(await _olga.GetCalendarAsync(id)).Body["owner"]!["type"]);

        var body = await TransferAsync(_olga, id, new { groupId, acceptFreeze = true });
        Assert.True((bool)body["frozen"]!);
        foreach (var calendar in hers)
        {
            Assert.False((bool)(await greta.GetCalendarAsync(calendar)).Body["frozen"]!);
        }

        using var create = await _olga.SendJsonAsync(HttpMethod.Post, "/api/v1/events", EventApi.Timed(id));
        await ProblemResponse.AssertProblemAsync(create, HttpStatusCode.Conflict, ErrorCodes.CalendarFrozen);

        // Greta's own plan stays the same subject: taking it over herself neither asks nor thaws.
        Assert.True((bool)(await TransferAsync(greta, id, new { }))["frozen"]!);

        // A new owner with room thaws it.
        var roomy = await _olga.CreateGroupAsync("Roomy");
        await _host.AddMemberAsync(roomy, gretaId, GroupRole.Admin);
        Assert.False((bool)(await TransferAsync(greta, id, new { groupId = roomy }))["frozen"]!);
    }

    [Fact]
    public async Task Only_owners_transfer_and_only_to_groups_they_administer()
    {
        var groupId = await _olga.CreateGroupAsync();
        var (_, adam) = await MemberAsync(groupId, "adam", GroupRole.Admin);
        var (_, mia) = await MemberAsync(groupId, "mia", GroupRole.Member);
        var (_, eve) = await PersonAsync("eve");
        var club = await _olga.CreateCalendarAsync("Club", groupId);

        using var byAdmin = await SendAsync(adam, club, new { });
        Assert.Equal("owner", (string?)(await ProblemResponse.AssertProblemAsync(byAdmin, HttpStatusCode.Forbidden, ErrorCodes.InsufficientPermission))["required"]);

        var hers = await mia.CreateCalendarAsync("Mia's");
        using var asMember = await SendAsync(mia, hers, new { groupId });
        Assert.Equal("admin", (string?)(await ProblemResponse.AssertProblemAsync(asMember, HttpStatusCode.Forbidden, ErrorCodes.InsufficientPermission))["required"]);

        var eves = await eve.CreateCalendarAsync("Eve's");
        using var asStranger = await SendAsync(eve, eves, new { groupId });
        await ProblemResponse.AssertProblemAsync(asStranger, HttpStatusCode.NotFound, ErrorCodes.NotFound);

        var adams = await adam.CreateCalendarAsync("Adam's");
        using var lockout = await SendAsync(adam, adams, new { groupId, groupRoleDefaults = new { admin = "read" } });
        await ProblemResponse.AssertProblemAsync(lockout, HttpStatusCode.Conflict, ErrorCodes.PermissionSelfLockout);
    }

    [Fact]
    public async Task Invalid_requests_and_stale_etags_change_nothing()
    {
        var id = await _olga.CreateCalendarAsync();

        using var same = await SendAsync(_olga, id, new { });
        Assert.NotNull((await ProblemResponse.AssertProblemAsync(same, HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed))["errors"]!["groupId"]);
        using var defaults = await SendAsync(_olga, id, new { groupRoleDefaults = new { member = "read" } });
        Assert.NotNull((await ProblemResponse.AssertProblemAsync(defaults, HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed))["errors"]!["groupRoleDefaults"]);
        using var missing = await SendAsync(_olga, id, new { }, ifMatch: null);
        await ProblemResponse.AssertProblemAsync(missing, HttpStatusCode.PreconditionRequired, ErrorCodes.PreconditionRequired);
        using var stale = await SendAsync(_olga, id, new { }, ifMatch: "\"stale\"");
        await ProblemResponse.AssertProblemAsync(stale, HttpStatusCode.PreconditionFailed, ErrorCodes.PreconditionFailed);
    }

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, Guid id, object body, string? ifMatch = "*") =>
        client.SendJsonAsync(HttpMethod.Post, $"/api/v1/calendars/{id}/transfer", body, ifMatch);

    /// <summary>Transfers with the current ETag; the answer's ETag is the one GET returns.</summary>
    private static async Task<JsonNode> TransferAsync(HttpClient client, Guid id, object body)
    {
        using var response = await SendAsync(client, id, body, (await client.GetCalendarAsync(id)).ETag);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal((await client.GetCalendarAsync(id)).ETag, response.Headers.ETag!.ToString());
        return await response.JsonAsync();
    }

    private static async Task AssertHiddenAsync(HttpClient client, Guid id)
    {
        using var response = await client.GetAsync(new Uri($"/api/v1/calendars/{id}", UriKind.Relative), Ct);
        await ProblemResponse.AssertProblemAsync(response, HttpStatusCode.NotFound, ErrorCodes.NotFound);
    }

    private async Task<string[]> PrincipalsAsync(Guid calendarId) =>
        [.. (await _host.QueryAsync(db => db.CalendarGrants.Where(g => g.CalendarId == calendarId).ToListAsync(Ct))).Select(g => g.Principal.ToString())];

    private async Task<(Guid Id, HttpClient Client)> PersonAsync(string name)
    {
        var email = ApiTestHost.UniqueEmail(name);
        var id = await _host.CreateUserAsync(email, displayName: name);
        var client = await _host.SignedInClientAsync(email);
        _clients.Add(client);
        return (id, client);
    }

    private async Task<(Guid Id, HttpClient Client)> MemberAsync(Guid groupId, string name, GroupRole role)
    {
        var person = await PersonAsync(name);
        await _host.AddMemberAsync(groupId, person.Id, role);
        return person;
    }
}
