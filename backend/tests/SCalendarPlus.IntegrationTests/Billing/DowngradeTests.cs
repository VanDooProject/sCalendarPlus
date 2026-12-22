using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SCalendarPlus.Application.Entitlements;
using SCalendarPlus.Application.Errors;
using SCalendarPlus.Application.Jobs;
using SCalendarPlus.Core.Groups;
using SCalendarPlus.IntegrationTests.Auth;
using SCalendarPlus.IntegrationTests.Calendars;
using SCalendarPlus.IntegrationTests.Events;
using SCalendarPlus.IntegrationTests.Groups;
using SCalendarPlus.IntegrationTests.Infrastructure;
using SCalendarPlus.IntegrationTests.Problems;

namespace SCalendarPlus.IntegrationTests.Billing;

/// <summary>What happens to resources over the limits when a plan ends (docs/product/plans.md "Downgrade"). Free allows 2 calendars and 1 group here.</summary>
[Trait(PostgresFixture.Category, PostgresFixture.Docker)]
public sealed class DowngradeTests(PostgresFixture postgres) : IAsyncDisposable
{
    private const string ActiveCalendars = "/api/v1/me/active-calendars";
    private const string ActiveGroups = "/api/v1/me/active-groups";

    private readonly FakeStripe _stripe = new();
    private readonly List<HttpClient> _clients = [];
    private ApiTestHost? _host;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private ApiTestHost Host => _host ?? throw new InvalidOperationException("Start the host first.");

    public async ValueTask DisposeAsync()
    {
        _clients.ForEach(c => c.Dispose());
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }

        _stripe.Dispose();
    }

    [Fact]
    public async Task The_newest_calendars_freeze_with_the_subscription_and_thaw_with_a_new_one()
    {
        await StartAsync();
        var (_, olga) = await PersonAsync("olga");
        await SetSubscriptionAsync(olga, "active");
        var calendars = await CreateCalendarsAsync(olga, 4);
        var aclVersion = await Host.CalendarAclVersionAsync(calendars[3]);

        await SetSubscriptionAsync(olga, "canceled");

        Assert.Equal([calendars[2], calendars[3]], await FrozenAsync(olga, calendars));
        Assert.True(await Host.CalendarAclVersionAsync(calendars[3]) > aclVersion);
        Assert.Contains(await Host.AuditEventsAsync("calendar", calendars[3]), e => e.Action == "calendar.frozen");

        await SetSubscriptionAsync(olga, "active");
        Assert.Empty(await FrozenAsync(olga, calendars));
    }

    [Fact]
    public async Task Frozen_calendars_can_be_cleaned_up_but_not_changed_and_overrides_still_hide()
    {
        await StartAsync(s => s["Plans:Free:EventsWithOverrides"] = "1");
        var (_, olga) = await PersonAsync("olga");
        var (miaEmail, mia) = await PersonAsync("mia");
        await SetSubscriptionAsync(olga, "active");
        var group = await olga.CreateGroupAsync("Lions");
        await Host.AddMemberAsync(group, (await Host.FindUserAsync(miaEmail)).Id, GroupRole.Member);
        var active = await olga.CreateCalendarAsync("Active", group);
        await CreateCalendarsAsync(olga, 1);
        var frozen = await olga.CreateCalendarAsync("Frozen", group);
        var hidden = await HiddenEventAsync(olga, active, 1);
        var hiddenInFrozen = await HiddenEventAsync(olga, frozen, 2);
        var open = await olga.CreateEventIdAsync(EventApi.Timed(active, start: "2099-01-03T10:00:00", end: "2099-01-03T11:00:00"));

        await SetSubscriptionAsync(olga, "canceled");
        Assert.Equal([frozen], await FrozenAsync(olga, [active, frozen]));

        foreach (var id in new[] { hidden, hiddenInFrozen })
        {
            using var asMember = await mia.GetAsync(new Uri($"/api/v1/events/{id}", UriKind.Relative), Ct);
            Assert.Equal(HttpStatusCode.NotFound, asMember.StatusCode);
        }

        using (var more = await olga.PutOverridesAsync(open, [EventApi.Everyone("none")]))
        {
            await ProblemResponse.AssertProblemAsync(more, HttpStatusCode.PaymentRequired, ErrorCodes.PlanLimitReached);
        }

        using (var edit = await olga.SendJsonAsync(HttpMethod.Patch, $"/api/v1/events/{hiddenInFrozen}", new { title = "New" }, "*"))
        {
            await ProblemResponse.AssertProblemAsync(edit, HttpStatusCode.Conflict, ErrorCodes.CalendarFrozen);
        }

        using var delete = await olga.SendJsonAsync(HttpMethod.Delete, $"/api/v1/events/{hiddenInFrozen}", ifMatch: "*");
        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
    }

    [Fact]
    public async Task Handing_a_calendar_over_makes_room_for_a_frozen_one()
    {
        await StartAsync();
        var (olgaEmail, olga) = await PersonAsync("olga");
        var (_, mia) = await PersonAsync("mia");
        var group = await mia.CreateGroupAsync("Lions");
        await Host.AddMemberAsync(group, (await Host.FindUserAsync(olgaEmail)).Id, GroupRole.Admin);
        await SetSubscriptionAsync(olga, "active");
        var calendars = await CreateCalendarsAsync(olga, 4);
        await SetSubscriptionAsync(olga, "canceled");
        Assert.Equal([calendars[2], calendars[3]], await FrozenAsync(olga, calendars));

        using (var transfer = await olga.SendJsonAsync(HttpMethod.Post, $"/api/v1/calendars/{calendars[0]}/transfer", new { groupId = group }, "*"))
        {
            Assert.True(transfer.IsSuccessStatusCode, await transfer.Content.ReadAsStringAsync(Ct));
        }

        Assert.Equal([calendars[3]], await FrozenAsync(olga, calendars));
    }

    [Fact]
    public async Task The_owner_chooses_what_stays_active_and_the_choice_lasts()
    {
        await StartAsync();
        var (_, olga) = await PersonAsync("olga");
        var (_, mia) = await PersonAsync("mia");
        await SetSubscriptionAsync(olga, "active");
        var calendars = await CreateCalendarsAsync(olga, 4);
        var foreign = await mia.CreateCalendarAsync("Mia");
        await SetSubscriptionAsync(olga, "canceled");

        using (var tooMany = await olga.SendJsonAsync(HttpMethod.Put, ActiveCalendars, new { calendarIds = calendars.Take(3) }))
        {
            await ProblemResponse.AssertProblemAsync(tooMany, HttpStatusCode.PaymentRequired, ErrorCodes.PlanLimitReached);
        }

        using (var notMine = await olga.SendJsonAsync(HttpMethod.Put, ActiveCalendars, new { calendarIds = new[] { foreign } }))
        {
            await ProblemResponse.AssertProblemAsync(notMine, HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed);
        }

        await ChooseAsync(olga, ActiveCalendars, new { calendarIds = new[] { calendars[1], calendars[3] } });
        Assert.Equal([calendars[0], calendars[2]], await FrozenAsync(olga, calendars));

        await RunDailyJobAsync();
        Assert.Equal([calendars[0], calendars[2]], await FrozenAsync(olga, calendars));

        // Room goes to the oldest frozen calendar.
        using (var delete = await olga.SendJsonAsync(HttpMethod.Delete, $"/api/v1/calendars/{calendars[3]}", ifMatch: "*"))
        {
            Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        }

        Assert.Equal([calendars[2]], await FrozenAsync(olga, calendars.Take(3)));
    }

    [Fact]
    public async Task Groups_freeze_can_be_chosen_and_follow_the_billing_owner()
    {
        await StartAsync();
        var (_, olga) = await PersonAsync("olga");
        var (miaEmail, mia) = await PersonAsync("mia");
        var miaId = (await Host.FindUserAsync(miaEmail)).Id;
        await SetSubscriptionAsync(olga, "active");
        var lions = await olga.CreateGroupAsync("Lions");
        var tigers = await olga.CreateGroupAsync("Tigers");
        await Host.AddMemberAsync(lions, miaId, GroupRole.Owner);
        await SetSubscriptionAsync(olga, "canceled");
        Assert.Equal((false, true), (await IsGroupFrozenAsync(olga, lions), await IsGroupFrozenAsync(olga, tigers)));

        await ChooseAsync(olga, ActiveGroups, new { groupIds = new[] { tigers } });
        Assert.Equal((true, false), (await IsGroupFrozenAsync(olga, lions), await IsGroupFrozenAsync(olga, tigers)));
        Assert.Contains(await Host.AuditEventsAsync("group", lions), e => e.Action == "group.frozen");

        // Mia has room for it.
        using (var transfer = await olga.SendJsonAsync(HttpMethod.Post, $"/api/v1/groups/{lions}/transfer", new { userId = miaId }, "*"))
        {
            Assert.Equal(HttpStatusCode.OK, transfer.StatusCode);
            Assert.False((bool)(await transfer.JsonAsync())["frozen"]!);
        }

        // And back again: Olga has none.
        using (var back = await mia.SendJsonAsync(HttpMethod.Post, $"/api/v1/groups/{lions}/transfer", new { userId = (await OwnerIdAsync(tigers)) }, "*"))
        {
            Assert.Equal(HttpStatusCode.OK, back.StatusCode);
            var frozen = new[] { await IsGroupFrozenAsync(olga, lions), await IsGroupFrozenAsync(olga, tigers) };
            Assert.Single(frozen, f => f);
        }

        // Deleting the active one makes room.
        var activeId = await IsGroupFrozenAsync(olga, lions) ? tigers : lions;
        using (var delete = await olga.SendJsonAsync(HttpMethod.Delete, $"/api/v1/groups/{activeId}", ifMatch: "*"))
        {
            Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        }

        Assert.False(await IsGroupFrozenAsync(olga, activeId == lions ? tigers : lions));
    }

    [Fact]
    public async Task The_daily_job_applies_the_end_of_the_trial()
    {
        await StartAsync(s => s["Plans:TrialDays"] = "90");
        var (email, olga) = await PersonAsync("olga");
        var calendars = await CreateCalendarsAsync(olga, 3);
        await RunDailyJobAsync();
        Assert.Empty(await FrozenAsync(olga, calendars));

        await Host.ExecuteSqlAsync($"UPDATE users SET created_at = created_at - interval '91 days' WHERE email = {email}");
        await RunDailyJobAsync();

        Assert.Equal([calendars[2]], await FrozenAsync(olga, calendars));
    }

    private async Task StartAsync(Action<Dictionary<string, string?>>? configure = null) =>
        _host = await ApiTestHost.StartAsync(
            postgres,
            s =>
            {
                FakeStripe.Configure(s);
                s["Plans:TrialDays"] = "0";
                s["Plans:Free:OwnedCalendars"] = "2";
                s["Plans:Free:OwnedGroups"] = "1";
                configure?.Invoke(s);
            },
            _stripe.Register);

    private async Task<(string Email, HttpClient Client)> PersonAsync(string name)
    {
        var email = ApiTestHost.UniqueEmail(name);
        await Host.CreateUserAsync(email, displayName: name);
        var client = await Host.SignedInClientAsync(email);
        _clients.Add(client);
        return (email, client);
    }

    /// <summary>The first customer's subscription changes to <paramref name="status"/> at Stripe.</summary>
    private async Task SetSubscriptionAsync(HttpClient client, string status)
    {
        if (_stripe.Subscriptions.IsEmpty)
        {
            using var checkout = await client.SendJsonAsync(HttpMethod.Post, "/api/v1/billing/checkout-session", new { interval = "month" });
            Assert.Equal(HttpStatusCode.OK, checkout.StatusCode);
        }

        _stripe.Subscriptions["sub_1"] = new("sub_1", "cus_1", "price_pro_month") { Status = status };
        using var delivered = await FakeStripe.DeliverAsync(Host, "cus_1");
        Assert.Equal(HttpStatusCode.NoContent, delivered.StatusCode);
    }

    private static async Task<List<Guid>> CreateCalendarsAsync(HttpClient client, int count)
    {
        var ids = new List<Guid>();
        for (var i = 1; i <= count; i++)
        {
            ids.Add(await client.CreateCalendarAsync($"Calendar {i}"));
        }

        return ids;
    }

    private static async Task<List<Guid>> FrozenAsync(HttpClient client, IEnumerable<Guid> calendars)
    {
        var frozen = new List<Guid>();
        foreach (var id in calendars)
        {
            if ((bool)(await client.GetCalendarAsync(id)).Body["frozen"]!)
            {
                frozen.Add(id);
            }
        }

        return frozen;
    }

    private static async Task<bool> IsGroupFrozenAsync(HttpClient client, Guid group) => (bool)(await client.GetGroupAsync(group)).Body["frozen"]!;

    private Task<Guid> OwnerIdAsync(Guid group) => Host.QueryAsync(db => db.Groups.Where(g => g.Id == group).Select(g => g.OwnerUserId).SingleAsync(Ct));

    private static async Task ChooseAsync(HttpClient client, string path, object body)
    {
        using var response = await client.SendJsonAsync(HttpMethod.Put, path, body);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    private static async Task<Guid> HiddenEventAsync(HttpClient client, Guid calendar, int day)
    {
        var id = await client.CreateEventIdAsync(EventApi.Timed(calendar, start: $"2099-01-0{day}T10:00:00", end: $"2099-01-0{day}T11:00:00"));
        await client.SetOverridesAsync(id, EventApi.Everyone("none"));
        return id;
    }

    private async Task RunDailyJobAsync()
    {
        await using var scope = Host.Api.Services.CreateAsyncScope();
        var job = ActivatorUtilities.CreateInstance<PlanEnforcementJobHandler>(scope.ServiceProvider);
        await job.HandleAsync(new JobContext(Guid.Empty, job.Type, 1, 1, "{}"), Ct);
    }
}
