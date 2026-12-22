using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using SCalendarPlus.Application.Errors;
using SCalendarPlus.Core.Events;
using SCalendarPlus.Core.Groups;
using SCalendarPlus.Core.Permissions;
using SCalendarPlus.IntegrationTests.Auth;
using SCalendarPlus.IntegrationTests.Calendars;
using SCalendarPlus.IntegrationTests.Groups;
using SCalendarPlus.IntegrationTests.Infrastructure;
using SCalendarPlus.IntegrationTests.Problems;

namespace SCalendarPlus.IntegrationTests.Events;

/// <summary>
/// Attendees and RSVP: "FC Lions – Club" of group Lions (Olga owner, Adam admin, Mia member, Vic viewer); Eve has no
/// calendar access but shares the group "Friends" with Adam and Mia; Sam is a stranger.
/// </summary>
[Trait(PostgresFixture.Category, PostgresFixture.Docker)]
public sealed class EventAttendeeTests(PostgresFixture postgres) : IAsyncLifetime
{
    private readonly List<HttpClient> _clients = [];
    private ApiTestHost _host = null!;
    private HttpClient _adam = null!;
    private HttpClient _mia = null!;
    private HttpClient _vic = null!;
    private HttpClient _eve = null!;
    private Guid _miaId;
    private Guid _vicId;
    private Guid _eveId;
    private Guid _samId;
    private Guid _club;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _host = await ApiTestHost.StartAsync(postgres);
        var (_, olga) = await PersonAsync("olga");
        var lions = await olga.CreateGroupAsync();
        (var adamId, _adam) = await PersonAsync("adam");
        (_miaId, _mia) = await PersonAsync("mia");
        (_vicId, _vic) = await PersonAsync("vic");
        (_eveId, _eve) = await PersonAsync("eve");
        (_samId, _) = await PersonAsync("sam");
        await _host.AddMemberAsync(lions, adamId, GroupRole.Admin);
        await _host.AddMemberAsync(lions, _miaId, GroupRole.Member);
        await _host.AddMemberAsync(lions, _vicId, GroupRole.Viewer);
        var friends = await _eve.CreateGroupAsync("Friends");
        await _host.AddMemberAsync(friends, adamId, GroupRole.Member);
        await _host.AddMemberAsync(friends, _miaId, GroupRole.Member);
        _club = await olga.CreateCalendarAsync("FC Lions – Club", lions);
    }

    public async ValueTask DisposeAsync()
    {
        _clients.ForEach(c => c.Dispose());
        await _host.DisposeAsync();
    }

    [Fact]
    public async Task An_editor_invites_readers_but_not_outsiders()
    {
        var ev = await _adam.CreateEventIdAsync(EventApi.Timed(_club));
        await _adam.SetOverridesAsync(ev, EventApi.User(_vicId, "edit"));

        var list = await InvitedAsync(_vic, ev, _miaId);
        Assert.Equal("needs_action", (string?)Assert.Single(list)!["status"]);

        // Eve cannot read the event, unknown ids answer the same; nothing is stored, also not the reader named with them.
        foreach (var outsider in new[] { _eveId, _samId, Guid.CreateVersion7() })
        {
            using var refused = await InviteAsync(_vic, ev, outsider, _vicId);
            var problem = await ProblemResponse.AssertProblemAsync(refused, HttpStatusCode.Forbidden, ErrorCodes.InsufficientPermission);
            Assert.Equal("manage", (string?)problem["required"]);
        }

        Assert.Equal("none", await _eve.LevelOnAsync(ev));
        Assert.Single(await ListAsync(_adam, ev));
    }

    [Fact]
    public async Task A_managers_invite_shares_the_event_and_withdrawing_it_ends_the_access()
    {
        var ev = await _adam.CreateEventIdAsync(EventApi.Timed(_club));

        await InvitedAsync(_adam, ev, _eveId, _vicId);

        Assert.Equal("read", await _eve.LevelOnAsync(ev));
        using (var window = await _eve.GetAsync(new Uri("/api/v1/events?from=2026-11-01T00:00:00Z&to=2026-11-08T00:00:00Z", UriKind.Relative), Ct))
        {
            var shared = Assert.Single((await window.JsonAsync())["items"]!.AsArray())!;
            Assert.Equal(ev, (Guid)shared["id"]!);
            Assert.True((bool)shared["sharedWithMe"]!);
        }

        Assert.Equal(_eveId, Assert.Single(await _host.StoredOverridesAsync(ev)).PrincipalId); // Vic reads it anyway

        await RemovedAsync(_adam, ev, _eveId);
        Assert.Equal("none", await _eve.LevelOnAsync(ev));
        Assert.False((await _host.StoredEventAsync(ev))!.HasOverrides);
    }

    [Fact]
    public async Task Access_that_did_not_come_with_the_invite_stays()
    {
        var ev = await _adam.CreateEventIdAsync(EventApi.Timed(_club));
        await _adam.SetOverridesAsync(ev, EventApi.User(_eveId, "read"));
        await InvitedAsync(_adam, ev, _eveId);
        await RemovedAsync(_adam, ev, _eveId);
        Assert.Equal("read", await _eve.LevelOnAsync(ev));

        // An invitation lifts a restriction; withdrawing it does not bring the restriction back, but removes nothing either.
        await _adam.SetOverridesAsync(ev, EventApi.User(_vicId, "free_busy"));
        await InvitedAsync(_adam, ev, _vicId);
        Assert.Equal("read", await _vic.LevelOnAsync(ev));
        await RemovedAsync(_adam, ev, _vicId);
        Assert.Equal(EventLevel.Read, Assert.Single(await _host.StoredOverridesAsync(ev)).Level);

        // Raised to edit after the invitation: no longer the invitation's share.
        await _adam.SetOverridesAsync(ev);
        await InvitedAsync(_adam, ev, _eveId);
        await _adam.SetOverridesAsync(ev, EventApi.User(_eveId, "edit"));
        await RemovedAsync(_adam, ev, _eveId);
        Assert.Equal("edit", await _eve.LevelOnAsync(ev));
    }

    [Fact]
    public async Task Invites_follow_the_override_rules()
    {
        // Mia created it (creator floor) but may not share outside the calendar; Adam may, but not with strangers.
        var ev = await _mia.CreateEventIdAsync(EventApi.Timed(_club));
        using var external = await InviteAsync(_mia, ev, _eveId);
        await ProblemResponse.AssertProblemAsync(external, HttpStatusCode.Forbidden, ErrorCodes.ExternalSharingNotAllowed);
        using var stranger = await InviteAsync(_adam, ev, _samId);
        await ProblemResponse.AssertProblemAsync(stranger, HttpStatusCode.UnprocessableEntity, ErrorCodes.OverrideInvalid);
        Assert.Empty(await ListAsync(_adam, ev));
        Assert.Empty(await _host.StoredOverridesAsync(ev));

        using var nobody = await InviteAsync(_adam, ev);
        await ProblemResponse.AssertProblemAsync(nobody, HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed);
    }

    [Fact]
    public async Task Invited_people_answer_and_change_their_answer()
    {
        var ev = await _adam.CreateEventIdAsync(EventApi.Timed(_club));
        await InvitedAsync(_adam, ev, _eveId);

        foreach (var answer in new[] { "accepted", "declined", "tentative" })
        {
            using var response = await RespondAsync(_eve, ev, answer);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var item = Assert.Single((await response.JsonAsync())["items"]!.AsArray())!;
            Assert.Equal(answer, (string?)item["status"]);
            Assert.NotNull(item["respondedAt"]);
        }

        // Inviting again keeps the answer.
        Assert.Equal("tentative", (string?)Assert.Single(await InvitedAsync(_adam, ev, _eveId))!["status"]);

        using var invalid = await RespondAsync(_eve, ev, "maybe");
        await ProblemResponse.AssertProblemAsync(invalid, HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed);
        using var uninvited = await RespondAsync(_vic, ev, "accepted");
        await ProblemResponse.AssertProblemAsync(uninvited, HttpStatusCode.NotFound, ErrorCodes.NotFound);

        // She may leave by herself; that does not change the event's permissions.
        await RemovedAsync(_eve, ev, _eveId);
        Assert.Empty(await ListAsync(_adam, ev));
        Assert.Equal("read", await _eve.LevelOnAsync(ev));
    }

    [Fact]
    public async Task Frozen_calendars_refuse_invites_but_take_answers()
    {
        var ev = await _adam.CreateEventIdAsync(EventApi.Timed(_club));
        await InvitedAsync(_adam, ev, _vicId);
        await _host.ExecuteSqlAsync($"UPDATE calendars SET frozen_at = now() WHERE id = {_club}");

        using var invite = await InviteAsync(_adam, ev, _miaId);
        await ProblemResponse.AssertProblemAsync(invite, HttpStatusCode.Conflict, ErrorCodes.CalendarFrozen);
        using var answer = await RespondAsync(_vic, ev, "accepted");
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
    }

    [Fact]
    public async Task Splitting_a_series_copies_attendees_and_answers()
    {
        var (series, _) = await _adam.CreateEventAsync(new
        {
            calendarId = _club,
            title = "Training",
            start = new { dateTime = "2026-11-02T18:00:00", timeZone = "Europe/Berlin" },
            end = new { dateTime = "2026-11-02T20:00:00" },
            recurrence = new { rrule = "FREQ=WEEKLY" },
        });
        var id = (Guid)series["id"]!;
        await InvitedAsync(_adam, id, _eveId);
        using (var answer = await RespondAsync(_eve, id, "accepted"))
        {
            Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        }

        using var split = await _adam.SendJsonAsync(HttpMethod.Post, $"/api/v1/events/{id}/split", new { recurrenceId = "2026-11-16T17:00:00Z" }, "*");
        Assert.True(split.IsSuccessStatusCode, await split.Content.ReadAsStringAsync(Ct));

        var rows = await _host.QueryAsync(db => db.EventAttendees.AsNoTracking().Where(a => a.UserId == _eveId).ToListAsync(Ct));
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => Assert.Equal((AttendeeStatus.Accepted, true), (r.Status, r.SharedByInvite)));
    }

    private static Task<HttpResponseMessage> InviteAsync(HttpClient client, Guid eventId, params Guid[] userIds) =>
        client.SendJsonAsync(HttpMethod.Post, $"/api/v1/events/{eventId}/attendees", new { userIds });

    private static async Task<JsonArray> InvitedAsync(HttpClient client, Guid eventId, params Guid[] userIds)
    {
        using var response = await InviteAsync(client, eventId, userIds);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.JsonAsync())["items"]!.AsArray();
    }

    private static async Task RemovedAsync(HttpClient client, Guid eventId, Guid userId)
    {
        using var response = await client.SendJsonAsync(HttpMethod.Delete, $"/api/v1/events/{eventId}/attendees/{userId}", null);
        Assert.True(response.StatusCode == HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync(Ct));
    }

    private static Task<HttpResponseMessage> RespondAsync(HttpClient client, Guid eventId, string response) =>
        client.SendJsonAsync(HttpMethod.Post, $"/api/v1/events/{eventId}/rsvp", new { response });

    private static async Task<JsonArray> ListAsync(HttpClient client, Guid eventId)
    {
        using var response = await client.GetAsync(new Uri($"/api/v1/events/{eventId}/attendees", UriKind.Relative), Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.JsonAsync())["items"]!.AsArray();
    }

    private async Task<(Guid Id, HttpClient Client)> PersonAsync(string name)
    {
        var email = ApiTestHost.UniqueEmail(name);
        var id = await _host.CreateUserAsync(email, displayName: name);
        var client = await _host.SignedInClientAsync(email);
        _clients.Add(client);
        return (id, client);
    }
}
