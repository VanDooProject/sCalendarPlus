using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using SCalendarPlus.Application.Errors;
using SCalendarPlus.Core.Entitlements;
using SCalendarPlus.Core.Groups;
using SCalendarPlus.IntegrationTests.Auth;
using SCalendarPlus.IntegrationTests.Calendars;
using SCalendarPlus.IntegrationTests.Events;
using SCalendarPlus.IntegrationTests.Groups;
using SCalendarPlus.IntegrationTests.Infrastructure;
using SCalendarPlus.IntegrationTests.Problems;

namespace SCalendarPlus.IntegrationTests.Entitlements;

/// <summary>Issue #52: plan limits of groups (plans.md) through the api — Free for everyone with a billing provider, self-host unlimited unless configured.</summary>
[Trait(PostgresFixture.Category, PostgresFixture.Docker)]
public sealed class EntitlementTests(PostgresFixture postgres) : IAsyncDisposable
{
    private readonly List<HttpClient> _clients = [];
    private ApiTestHost? _host;

    private ApiTestHost Host => _host ?? throw new InvalidOperationException("Start the host first.");

    public async ValueTask DisposeAsync()
    {
        _clients.ForEach(c => c.Dispose());
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }
    }

    [Fact]
    public async Task Free_users_own_one_group()
    {
        await StartAsync(new() { ["Billing:Provider"] = "stripe" });
        var (_, olga) = await PersonAsync("olga");
        await olga.CreateGroupAsync("FC Lions");

        using var second = await olga.SendJsonAsync(HttpMethod.Post, "/api/v1/groups", new { name = "Tennis" });

        var problem = await ProblemResponse.AssertProblemAsync(second, HttpStatusCode.PaymentRequired, ErrorCodes.PlanLimitReached);
        AssertLimit(problem, "owned_groups", max: 1, used: 1);
        Assert.Equal("free", (string?)problem["plan"]);
        AssertNoTrial(problem);
        Assert.Contains("1", (string?)problem["detail"], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Free_groups_take_fifteen_members_through_invites()
    {
        await StartAsync(new() { ["Billing:Provider"] = "stripe" });
        var (_, olga) = await PersonAsync("olga");
        var groupId = await olga.CreateGroupAsync("FC Lions");
        for (var i = 0; i < 13; i++)
        {
            var email = ApiTestHost.UniqueEmail($"member{i}");
            await Host.AddMemberAsync(groupId, await Host.CreateUserAsync(email), GroupRole.Member);
        }

        // 14 members: an invite link is still possible, and one more person may join.
        var token = await CreateLinkAsync(olga, groupId);
        var (_, mia) = await PersonAsync("mia");
        using var joined = await AcceptAsync(mia, token);
        Assert.Equal(HttpStatusCode.OK, joined.StatusCode);

        // 15 members: the 16th neither joins nor gets invited.
        var (vicEmail, vic) = await PersonAsync("vic");
        using var refused = await AcceptAsync(vic, token);
        AssertLimit(await ProblemResponse.AssertProblemAsync(refused, HttpStatusCode.PaymentRequired, ErrorCodes.PlanLimitReached), "members_per_group", max: 15, used: 15);

        using var invite = await olga.SendJsonAsync(HttpMethod.Post, $"/api/v1/groups/{groupId}/invites", new { email = ApiTestHost.UniqueEmail("eve"), role = "member" });
        AssertLimit(await ProblemResponse.AssertProblemAsync(invite, HttpStatusCode.PaymentRequired, ErrorCodes.PlanLimitReached), "members_per_group", max: 15, used: 15);
        Assert.Null(await Host.RoleOfAsync(groupId, (await Host.FindUserAsync(vicEmail)).Id));
    }

    [Fact]
    public async Task Configured_limits_override_the_plan_defaults()
    {
        await StartAsync(new() { ["Billing:Provider"] = "stripe", ["Plans:Free:OwnedGroups"] = "2", ["Plans:Free:MembersPerGroup"] = "1" });
        var (_, olga) = await PersonAsync("olga");
        var groupId = await olga.CreateGroupAsync("FC Lions");
        await olga.CreateGroupAsync("Tennis");

        using var invite = await olga.SendJsonAsync(HttpMethod.Post, $"/api/v1/groups/{groupId}/invites", new { role = "member" });

        AssertLimit(await ProblemResponse.AssertProblemAsync(invite, HttpStatusCode.PaymentRequired, ErrorCodes.PlanLimitReached), "members_per_group", max: 1, used: 1);
    }

    [Fact]
    public async Task Free_users_own_three_calendars_counting_those_of_groups_they_bill()
    {
        await StartAsync(new() { ["Billing:Provider"] = "stripe", ["Plans:Free:OwnedGroups"] = "2" });
        var (_, olga) = await PersonAsync("olga");
        var groupId = await olga.CreateGroupAsync("FC Lions");
        var (adamEmail, adam) = await PersonAsync("adam");
        await Host.AddMemberAsync(groupId, (await Host.FindUserAsync(adamEmail)).Id, GroupRole.Admin);
        await olga.CreateCalendarAsync("Family");
        await olga.CreateCalendarAsync("Work");
        await adam.CreateCalendarAsync("Club", groupId); // Olga bills the group: counts for her

        using var fourth = await olga.SendJsonAsync(HttpMethod.Post, "/api/v1/calendars", new { name = "Hobby", defaultTimeZone = "UTC" });
        AssertLimit(await ProblemResponse.AssertProblemAsync(fourth, HttpStatusCode.PaymentRequired, ErrorCodes.PlanLimitReached), "owned_calendars", max: 3, used: 3);
        using var groupFourth = await adam.SendJsonAsync(HttpMethod.Post, "/api/v1/calendars", new { name = "Fixtures", defaultTimeZone = "UTC", groupId });
        AssertLimit(await ProblemResponse.AssertProblemAsync(groupFourth, HttpStatusCode.PaymentRequired, ErrorCodes.PlanLimitReached), "owned_calendars", max: 3, used: 3);

        // Adam's own plan is untouched by the group's calendar.
        await adam.CreateCalendarAsync("Adam's");
    }

    [Fact]
    public async Task Concurrent_calendar_creations_cannot_exceed_the_limit()
    {
        await StartAsync(new() { ["Billing:Provider"] = "stripe", ["Plans:Free:OwnedCalendars"] = "1" });
        var (email, _) = await PersonAsync("olga");
        var clients = new List<HttpClient>();
        for (var i = 0; i < 5; i++)
        {
            var client = await Host.SignedInClientAsync(email);
            _clients.Add(client);
            clients.Add(client);
        }

        var responses = await Task.WhenAll(clients.Select((c, i) => c.SendJsonAsync(HttpMethod.Post, "/api/v1/calendars", new { name = $"Calendar {i}", defaultTimeZone = "UTC" })));

        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.Created));
        Assert.Equal(4, responses.Count(r => r.StatusCode == HttpStatusCode.PaymentRequired));
        foreach (var response in responses)
        {
            response.Dispose();
        }
    }

    [Fact]
    public async Task Event_overrides_count_against_the_calendar_owners_plan()
    {
        await StartAsync(new() { ["Billing:Provider"] = "stripe", ["Plans:Free:EventsWithOverrides"] = "2", ["Plans:Free:OverridesPerEvent"] = "2" });
        var (_, olga) = await PersonAsync("olga");
        var family = await olga.CreateGroupAsync("Family");
        var calendar = await olga.CreateCalendarAsync("Olga");
        var a = await olga.CreateEventIdAsync(EventApi.Timed(calendar, start: "2099-01-01T10:00:00", end: "2099-01-01T11:00:00"));
        var b = await olga.CreateEventIdAsync(EventApi.Timed(calendar, start: "2099-01-02T10:00:00", end: "2099-01-02T11:00:00"));
        var c = await olga.CreateEventIdAsync(EventApi.Timed(calendar, start: "2099-01-03T10:00:00", end: "2099-01-03T11:00:00"));
        var past = await olga.CreateEventIdAsync(EventApi.Timed(calendar, start: "2000-01-01T10:00:00", end: "2000-01-01T11:00:00"));

        await olga.SetOverridesAsync(a, EventApi.Everyone("none"));
        await olga.SetOverridesAsync(b, EventApi.Everyone("none"));
        using (var third = await olga.PutOverridesAsync(c, [EventApi.Everyone("none")]))
        {
            AssertLimit(await ProblemResponse.AssertProblemAsync(third, HttpStatusCode.PaymentRequired, ErrorCodes.PlanLimitReached), "events_with_overrides", max: 2, used: 2);
        }

        // Past events do not count; an event with overrides already may change them; entries per event are capped.
        await olga.SetOverridesAsync(past, EventApi.Everyone("none"));
        await olga.SetOverridesAsync(a, EventApi.Everyone("none"), EventApi.Group(family, "read"));
        using (var tooMany = await olga.PutOverridesAsync(a, [EventApi.Everyone("none"), EventApi.Group(family, "read"), new { principal = new { type = "anonymous" }, level = "none" }]))
        {
            AssertLimit(await ProblemResponse.AssertProblemAsync(tooMany, HttpStatusCode.PaymentRequired, ErrorCodes.PlanLimitReached), "overrides_per_event", max: 2, used: 2);
        }

        // Removing always passes and makes room.
        await olga.SetOverridesAsync(b);
        await olga.SetOverridesAsync(c, EventApi.Everyone("none"));
    }

    [Fact]
    public async Task Series_count_while_they_have_occurrences_ahead_and_splits_copy_overrides_over_the_limit()
    {
        await StartAsync(new() { ["Billing:Provider"] = "stripe", ["Plans:Free:EventsWithOverrides"] = "1" });
        var (_, olga) = await PersonAsync("olga");
        var calendar = await olga.CreateCalendarAsync("Olga");
        var infinite = await olga.CreateEventIdAsync(Series(calendar, "2000-01-03T10:00:00", "FREQ=WEEKLY"));
        var ended = await olga.CreateEventIdAsync(Series(calendar, "2000-01-04T10:00:00", "FREQ=WEEKLY;COUNT=3"));
        var future = await olga.CreateEventIdAsync(EventApi.Timed(calendar, start: "2099-01-01T10:00:00", end: "2099-01-01T11:00:00"));

        // An infinite series is active however old its start; an ended one (COUNT) is not.
        await olga.SetOverridesAsync(infinite, EventApi.Everyone("none"));
        await olga.SetOverridesAsync(ended, EventApi.Everyone("none"));
        using (var refused = await olga.PutOverridesAsync(future, [EventApi.Everyone("none")]))
        {
            AssertLimit(await ProblemResponse.AssertProblemAsync(refused, HttpStatusCode.PaymentRequired, ErrorCodes.PlanLimitReached), "events_with_overrides", max: 1, used: 1);
        }

        // Splitting copies the overrides although the plan is at its limit (no new privacy decision).
        using var split = await olga.SendJsonAsync(HttpMethod.Post, $"/api/v1/events/{infinite}/split", new { recurrenceId = "2000-01-10T09:00:00Z" }, "*");
        Assert.Equal(HttpStatusCode.Created, split.StatusCode);
        var created = (Guid)(await split.JsonAsync())["id"]!;
        Assert.Single(await Host.StoredOverridesAsync(created));
        Assert.True((bool)(await olga.GetEventAsync(created)).Body["hasOverrides"]!);
    }

    [Fact]
    public async Task Moved_overrides_count_against_the_target_owners_plan()
    {
        await StartAsync(new() { ["Billing:Provider"] = "stripe", ["Plans:Free:EventsWithOverrides"] = "1" });
        var (_, olga) = await PersonAsync("olga");
        var (miaEmail, mia) = await PersonAsync("mia");
        var lions = await olga.CreateGroupAsync("Lions");
        await Host.AddMemberAsync(lions, (await Host.FindUserAsync(miaEmail)).Id, GroupRole.Member);
        var club = await olga.CreateCalendarAsync("Club", lions);
        var personal = await mia.CreateCalendarAsync("Mia");
        var own = await mia.CreateEventIdAsync(EventApi.Timed(personal, start: "2099-01-01T10:00:00", end: "2099-01-01T11:00:00"));
        await mia.SetOverridesAsync(own, EventApi.Everyone("none"));
        var training = await mia.CreateEventIdAsync(EventApi.Timed(club, start: "2099-01-02T10:00:00", end: "2099-01-02T11:00:00"));
        await mia.SetOverridesAsync(training, EventApi.Everyone("none"));

        using var move = await mia.SendJsonAsync(HttpMethod.Post, $"/api/v1/events/{training}/move", new { targetCalendarId = personal }, ifMatch: "*");

        AssertLimit(await ProblemResponse.AssertProblemAsync(move, HttpStatusCode.PaymentRequired, ErrorCodes.PlanLimitReached), "events_with_overrides", max: 1, used: 1);
    }

    [Fact]
    public async Task New_accounts_get_pro_limits_during_the_reverse_trial_then_free_without_losing_anything()
    {
        await StartAsync(new() { ["Billing:Provider"] = "stripe", ["Plans:TrialDays"] = "90", ["Plans:Free:EventsWithOverrides"] = "1" });
        var (olgaEmail, olga) = await PersonAsync("olga");
        var (miaEmail, mia) = await PersonAsync("mia");
        var lions = await olga.CreateGroupAsync("Lions");
        await olga.CreateGroupAsync("Tennis"); // Free allows one own group, Pro ten
        await Host.AddMemberAsync(lions, (await Host.FindUserAsync(miaEmail)).Id, GroupRole.Admin);
        var club = await mia.CreateCalendarAsync("Club", lions); // Olga bills the group: her trial governs
        var a = await mia.CreateEventIdAsync(EventApi.Timed(club, start: "2099-01-01T10:00:00", end: "2099-01-01T11:00:00"));
        var b = await mia.CreateEventIdAsync(EventApi.Timed(club, start: "2099-01-02T10:00:00", end: "2099-01-02T11:00:00"));
        var c = await mia.CreateEventIdAsync(EventApi.Timed(club, start: "2099-01-03T10:00:00", end: "2099-01-03T11:00:00"));
        await mia.SetOverridesAsync(a, EventApi.Everyone("none"));
        await mia.SetOverridesAsync(b, EventApi.Everyone("none")); // over Free's 1: allowed in the trial

        await AgeAccountAsync(olgaEmail, 91);

        using (var third = await mia.PutOverridesAsync(c, [EventApi.Everyone("none")]))
        {
            var problem = await ProblemResponse.AssertProblemAsync(third, HttpStatusCode.PaymentRequired, ErrorCodes.PlanLimitReached);
            AssertLimit(problem, "events_with_overrides", max: 1, used: 2);
            Assert.Equal("free", (string?)problem["plan"]);
            AssertNoTrial(problem);
        }

        using (var group = await olga.SendJsonAsync(HttpMethod.Post, "/api/v1/groups", new { name = "Chess" }))
        {
            AssertLimit(await ProblemResponse.AssertProblemAsync(group, HttpStatusCode.PaymentRequired, ErrorCodes.PlanLimitReached), "owned_groups", max: 1, used: 2);
        }

        // Over-limit usage stays (nothing deleted, overrides still enforced); removing is allowed.
        Assert.Single(await Host.StoredOverridesAsync(b));
        await mia.SetOverridesAsync(b);
        Assert.Empty(await Host.StoredOverridesAsync(b));
    }

    [Fact]
    public async Task Transferring_billing_to_a_new_account_does_not_restart_the_groups_trial()
    {
        await StartAsync(new()
        {
            ["Billing:Provider"] = "stripe",
            ["Plans:TrialDays"] = "90",
            ["Plans:Free:MembersPerGroup"] = "2",
            ["Plans:Free:EventsWithOverrides"] = "1",
        });
        var (olgaEmail, olga) = await PersonAsync("olga");
        var lions = await olga.CreateGroupAsync("Lions");
        var club = await olga.CreateCalendarAsync("Club", lions);
        await olga.CreateCalendarAsync("Fixtures", lions);
        await olga.CreateCalendarAsync("Training", lions);
        await AgeAccountAsync(olgaEmail, 400); // Olga's trial ended long ago, and the group is as old
        await AgeGroupAsync(lions, 400);

        // Billing moves to a brand-new (trialing) account.
        var (ninaEmail, nina) = await PersonAsync("nina");
        var ninaId = (await Host.FindUserAsync(ninaEmail)).Id;
        await Host.AddMemberAsync(lions, ninaId, GroupRole.Owner);
        using (var transfer = await olga.SendJsonAsync(HttpMethod.Post, $"/api/v1/groups/{lions}/transfer", new { userId = ninaId }))
        {
            Assert.Equal(HttpStatusCode.OK, transfer.StatusCode);
        }

        // The group's limits stay Free: calendars, members and overrides.
        using (var fourth = await nina.SendJsonAsync(HttpMethod.Post, "/api/v1/calendars", new { name = "Youth", defaultTimeZone = "UTC", groupId = lions }))
        {
            var problem = await ProblemResponse.AssertProblemAsync(fourth, HttpStatusCode.PaymentRequired, ErrorCodes.PlanLimitReached);
            AssertLimit(problem, "owned_calendars", max: 3, used: 3);
            Assert.Equal("free", (string?)problem["plan"]);
            AssertNoTrial(problem);
        }

        using (var invite = await nina.SendJsonAsync(HttpMethod.Post, $"/api/v1/groups/{lions}/invites", new { role = "member" }))
        {
            AssertLimit(await ProblemResponse.AssertProblemAsync(invite, HttpStatusCode.PaymentRequired, ErrorCodes.PlanLimitReached), "members_per_group", max: 2, used: 2);
        }

        var a = await nina.CreateEventIdAsync(EventApi.Timed(club, start: "2099-01-01T10:00:00", end: "2099-01-01T11:00:00"));
        var b = await nina.CreateEventIdAsync(EventApi.Timed(club, start: "2099-01-02T10:00:00", end: "2099-01-02T11:00:00"));
        await nina.SetOverridesAsync(a, EventApi.Everyone("none"));
        using (var second = await nina.PutOverridesAsync(b, [EventApi.Everyone("none")]))
        {
            AssertLimit(await ProblemResponse.AssertProblemAsync(second, HttpStatusCode.PaymentRequired, ErrorCodes.PlanLimitReached), "events_with_overrides", max: 1, used: 1);
        }

        // Nina's own trial still governs her personal resources and her own view of her plan.
        await nina.CreateCalendarAsync("Nina");
        Assert.Equal("pro", (string?)(await EntitlementsAsync(nina))["plan"]);
    }

    [Fact]
    public async Task A_group_created_by_a_trialing_account_gets_the_trial()
    {
        await StartAsync(new() { ["Billing:Provider"] = "stripe", ["Plans:TrialDays"] = "90" });
        var (_, nina) = await PersonAsync("nina");
        var lions = await nina.CreateGroupAsync("Lions");

        for (var i = 0; i < 4; i++)
        {
            await nina.CreateCalendarAsync($"Calendar {i}", lions); // Free allows three
        }
    }

    [Fact]
    public async Task Refusals_during_the_trial_carry_the_trial_end()
    {
        await StartAsync(new() { ["Billing:Provider"] = "stripe", ["Plans:TrialDays"] = "90", ["Plans:Pro:OwnedGroups"] = "1" });
        var (email, olga) = await PersonAsync("olga");
        var createdAt = (await Host.FindUserAsync(email)).CreatedAt;
        await olga.CreateGroupAsync("Lions");

        using var second = await olga.SendJsonAsync(HttpMethod.Post, "/api/v1/groups", new { name = "Tennis" });

        var problem = await ProblemResponse.AssertProblemAsync(second, HttpStatusCode.PaymentRequired, ErrorCodes.PlanLimitReached);
        AssertLimit(problem, "owned_groups", max: 1, used: 1);
        Assert.Equal("pro", (string?)problem["plan"]);
        Assert.Equal((createdAt + Duration.FromDays(90)).ToDateTimeOffset(), (DateTimeOffset)problem["trialEndsAt"]!);
    }

    [Fact]
    public async Task My_entitlements_show_the_plan_its_limits_and_the_trial_end()
    {
        await StartAsync(new() { ["Billing:Provider"] = "stripe", ["Plans:TrialDays"] = "90" });
        var (email, olga) = await PersonAsync("olga");
        var createdAt = (await Host.FindUserAsync(email)).CreatedAt;

        var trial = await EntitlementsAsync(olga);
        Assert.Equal("pro", (string?)trial["plan"]);
        Assert.Equal((createdAt + Duration.FromDays(90)).ToDateTimeOffset(), (DateTimeOffset)trial["trialEndsAt"]!);
        AssertLimits(trial, ownedCalendars: 30, ownedGroups: 10, membersPerGroup: 150, eventsWithOverrides: null, overridesPerEvent: 25, icsSubscriptions: 20, minIcsSyncMinutes: 60);

        await AgeAccountAsync(email, 90);
        var free = await EntitlementsAsync(olga);
        Assert.Equal("free", (string?)free["plan"]);
        Assert.True(free.AsObject().ContainsKey("trialEndsAt"));
        Assert.Null(free["trialEndsAt"]);
        AssertLimits(free, ownedCalendars: 3, ownedGroups: 1, membersPerGroup: 15, eventsWithOverrides: 10, overridesPerEvent: 3, icsSubscriptions: 1, minIcsSyncMinutes: 24 * 60);
    }

    [Fact]
    public async Task Self_hosted_entitlements_are_unlimited_without_a_trial()
    {
        await StartAsync(new() { ["Plans:TrialDays"] = "90" });
        var (_, olga) = await PersonAsync("olga");

        var entitlements = await EntitlementsAsync(olga);

        Assert.Equal("selfhost", (string?)entitlements["plan"]);
        Assert.Null(entitlements["trialEndsAt"]);
        AssertLimits(entitlements, null, null, null, null, null, null, PlanLimitValues.DefaultMinIcsSyncMinutes);
    }

    [Fact]
    public async Task Trial_days_zero_disable_the_reverse_trial()
    {
        await StartAsync(new() { ["Billing:Provider"] = "stripe", ["Plans:TrialDays"] = "0" });
        var (_, olga) = await PersonAsync("olga");
        await olga.CreateGroupAsync("Lions");

        using var second = await olga.SendJsonAsync(HttpMethod.Post, "/api/v1/groups", new { name = "Tennis" });

        Assert.Equal("free", (string?)(await ProblemResponse.AssertProblemAsync(second, HttpStatusCode.PaymentRequired, ErrorCodes.PlanLimitReached))["plan"]);
        Assert.Equal("free", (string?)(await EntitlementsAsync(olga))["plan"]);
    }

    [Fact]
    public async Task Self_hosting_is_unlimited_unless_the_operator_sets_limits()
    {
        await StartAsync([]);
        var (_, olga) = await PersonAsync("olga");
        for (var i = 0; i < 3; i++)
        {
            await olga.CreateGroupAsync($"Group {i}");
        }

        await Host.DisposeAsync();
        _host = null;
        await StartAsync(new() { ["Plans:SelfHost:OwnedGroups"] = "1" });
        var (_, mia) = await PersonAsync("mia");
        await mia.CreateGroupAsync("FC Lions");
        using var second = await mia.SendJsonAsync(HttpMethod.Post, "/api/v1/groups", new { name = "Tennis" });

        var problem = await ProblemResponse.AssertProblemAsync(second, HttpStatusCode.PaymentRequired, ErrorCodes.PlanLimitReached);
        Assert.Equal("selfhost", (string?)problem["plan"]);
        AssertNoTrial(problem);
    }

    private static object Series(Guid calendarId, string start, string rrule) =>
        new
        {
            calendarId,
            title = "Series",
            start = new { dateTime = start, timeZone = "Europe/Berlin" },
            end = new { dateTime = start[..11] + "11:00:00" },
            recurrence = new { rrule },
        };

    private static async Task<JsonNode> EntitlementsAsync(HttpClient client)
    {
        using var response = await client.GetAsync(new Uri("/api/v1/me/entitlements", UriKind.Relative), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.JsonAsync();
    }

    private static void AssertLimits(JsonNode entitlements, int? ownedCalendars, int? ownedGroups, int? membersPerGroup, int? eventsWithOverrides, int? overridesPerEvent, int? icsSubscriptions, int minIcsSyncMinutes)
    {
        var limits = entitlements["limits"]!.AsObject();
        Assert.Equal(9, limits.Count); // unlimited is null, not absent
        Assert.True(limits.ContainsKey("historyDays")); // values: HistoryTests
        Assert.True(limits.ContainsKey("editors")); // values: SeatTests
        Assert.Equal(ownedCalendars, (int?)limits["ownedCalendars"]);
        Assert.Equal(ownedGroups, (int?)limits["ownedGroups"]);
        Assert.Equal(membersPerGroup, (int?)limits["membersPerGroup"]);
        Assert.Equal(eventsWithOverrides, (int?)limits["eventsWithOverrides"]);
        Assert.Equal(overridesPerEvent, (int?)limits["overridesPerEvent"]);
        Assert.Equal(icsSubscriptions, (int?)limits["icsSubscriptions"]);
        Assert.Equal(minIcsSyncMinutes, (int)limits["minIcsSyncMinutes"]!);
    }

    /// <summary><c>trialEndsAt</c> is always present on a 402; null outside the reverse trial.</summary>
    private static void AssertNoTrial(JsonObject problem)
    {
        Assert.True(problem.ContainsKey("trialEndsAt"));
        Assert.Null(problem["trialEndsAt"]);
    }

    private static void AssertLimit(JsonObject problem, string key, int max, int used)
    {
        var limit = problem["limit"]!;
        Assert.Equal(key, (string?)limit["key"]);
        Assert.Equal(max, (int)limit["max"]!);
        Assert.Equal(used, (int)limit["used"]!);
    }

    /// <summary>Starts the api; the Free-plan tests run without the reverse trial unless they set <c>Plans:TrialDays</c>.</summary>
    private async Task StartAsync(Dictionary<string, string?> settings) =>
        _host = await ApiTestHost.StartAsync(postgres, configure: s =>
        {
            s["Plans:TrialDays"] = "0";
            foreach (var (key, value) in settings)
            {
                s[key] = value;
            }
        });

    /// <summary>Moves the account's creation back (the reverse trial counts from <c>users.created_at</c>).</summary>
    private Task<int> AgeAccountAsync(string email, int days) =>
        Host.QueryAsync(db => db.Users.Where(u => u.Email == email)
            .ExecuteUpdateAsync(u => u.SetProperty(x => x.CreatedAt, x => x.CreatedAt - Duration.FromDays(days)), TestContext.Current.CancellationToken));

    /// <summary>Moves the group's creation back (a group's trial counts from the older of group and billing owner).</summary>
    private Task<int> AgeGroupAsync(Guid groupId, int days) =>
        Host.QueryAsync(db => db.Groups.Where(g => g.Id == groupId)
            .ExecuteUpdateAsync(g => g.SetProperty(x => x.CreatedAt, x => x.CreatedAt - Duration.FromDays(days)), TestContext.Current.CancellationToken));

    private async Task<(string Email, HttpClient Client)> PersonAsync(string name)
    {
        var email = ApiTestHost.UniqueEmail(name);
        await Host.CreateUserAsync(email, displayName: name);
        var client = await Host.SignedInClientAsync(email);
        _clients.Add(client);
        return (email, client);
    }

    private static async Task<string> CreateLinkAsync(HttpClient owner, Guid groupId)
    {
        using var created = await owner.SendJsonAsync(HttpMethod.Post, $"/api/v1/groups/{groupId}/invites", new { role = "member" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var url = (string)(await created.JsonAsync())["url"]!;
        return Uri.UnescapeDataString(url.Split("token=")[1]);
    }

    private static Task<HttpResponseMessage> AcceptAsync(HttpClient client, string token) =>
        client.SendJsonAsync(HttpMethod.Post, "/api/v1/invites/accept", new { token });
}
