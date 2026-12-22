using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NodaTime;
using SCalendarPlus.Application.Accounts;
using SCalendarPlus.Application.Billing;
using SCalendarPlus.Application.Errors;
using SCalendarPlus.Application.Jobs;
using SCalendarPlus.Core.Billing;
using SCalendarPlus.Core.Groups;
using SCalendarPlus.IntegrationTests.Auth;
using SCalendarPlus.IntegrationTests.Calendars;
using SCalendarPlus.IntegrationTests.Events;
using SCalendarPlus.IntegrationTests.Groups;
using SCalendarPlus.IntegrationTests.Infrastructure;
using SCalendarPlus.IntegrationTests.Problems;

namespace SCalendarPlus.IntegrationTests.Billing;

/// <summary>Pro subscriptions through the api, with the real Stripe client against <see cref="FakeStripe"/>.</summary>
[Trait(PostgresFixture.Category, PostgresFixture.Docker)]
public sealed class BillingTests(PostgresFixture postgres) : IAsyncDisposable
{
    private const string Checkout = "/api/v1/billing/checkout-session";
    private const string Portal = "/api/v1/billing/portal-session";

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
    public async Task Checkout_opens_stripes_page_for_the_chosen_price()
    {
        await StartAsync();
        var (email, olga) = await PersonAsync("olga");

        using var response = await olga.SendJsonAsync(HttpMethod.Post, Checkout, new { interval = "year" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("https://checkout.stripe.test/cs_1", (string?)(await response.JsonAsync())["url"]);
        Assert.Equal(email, _stripe.Form("POST /v1/customers")["email"]);
        var form = _stripe.Form("POST /v1/checkout/sessions");
        Assert.Equal("cus_1", form["customer"]);
        Assert.Equal("subscription", form["mode"]);
        Assert.Equal("price_pro_year", form["line_items[0][price]"]);
        Assert.Equal("1", form["line_items[0][quantity]"]);
        Assert.Equal("true", form["automatic_tax[enabled]"], ignoreCase: true);
        Assert.Equal("https://app.example.test/settings/billing?checkout=success", form["success_url"]);

        // Nothing is paid yet.
        Assert.Equal("free", await PlanAsync(olga));
    }

    [Fact]
    public async Task Concurrent_checkouts_share_one_customer()
    {
        await StartAsync();
        var (_, olga) = await PersonAsync("olga");

        var responses = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => olga.SendJsonAsync(HttpMethod.Post, Checkout, new { interval = "month" })));

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        _stripe.Form("POST /v1/customers"); // exactly one
        Assert.All(_stripe.Requests.Where(r => r.Operation == "POST /v1/checkout/sessions"), r => Assert.Equal("cus_1", r.Form["customer"]));
    }

    [Fact]
    public async Task An_event_updates_the_plan_and_repeating_it_does_nothing()
    {
        await StartAsync();
        var (email, olga) = await PersonAsync("olga");
        await SubscribeAsync(olga, "evt_1");

        Assert.Equal("pro", await PlanAsync(olga));
        var subscription = (await BillingAsync(olga))["subscription"]!;
        Assert.Equal("pro", (string?)subscription["plan"]);
        Assert.Equal("month", (string?)subscription["interval"]);
        Assert.Equal("active", (string?)subscription["status"]);
        Assert.Null(subscription["cancelAt"]);

        // The duplicate is ignored although the state at Stripe is a different one by now.
        _stripe.Subscriptions["sub_1"] = _stripe.Subscriptions["sub_1"] with { Status = "canceled" };
        using (var again = await FakeStripe.DeliverAsync(Host, "cus_1", "evt_1"))
        {
            Assert.Equal(HttpStatusCode.NoContent, again.StatusCode);
        }

        Assert.Equal("pro", await PlanAsync(olga));
        var id = await Host.QueryAsync(db => db.Subscriptions.Select(s => s.Id).SingleAsync(Ct));
        var audited = Assert.Single(await Host.AuditEventsAsync("subscription", id));
        Assert.Equal((await Host.FindUserAsync(email)).Id, audited.SubjectId);
    }

    [Fact]
    public async Task The_plan_ends_with_the_subscription_not_with_a_failed_payment()
    {
        await StartAsync();
        var (_, olga) = await PersonAsync("olga");
        await SubscribeAsync(olga);

        await ChangeAsync(s => s with { Status = "past_due" });
        Assert.Equal("pro", await PlanAsync(olga));

        await ChangeAsync(s => s with { Status = "active", CancelAtPeriodEnd = true });
        Assert.Equal("pro", await PlanAsync(olga));
        Assert.Equal(FakeSubscription.PeriodEnd.ToDateTimeOffset(), (DateTimeOffset)(await BillingAsync(olga))["subscription"]!["cancelAt"]!);

        var ended = Instant.FromUtc(2026, 6, 1, 0, 0);
        await ChangeAsync(s => s with { Status = "canceled", EndedAt = ended });
        Assert.Equal("free", await PlanAsync(olga));
        Assert.Equal(ended, await Host.QueryAsync(db => db.Subscriptions.Select(s => s.EntitledUntil).SingleAsync(Ct)));
        var billing = await BillingAsync(olga);
        Assert.Equal("canceled", (string?)billing["subscription"]!["status"]);
        Assert.True((bool)billing["checkoutAvailable"]!);
    }

    [Fact]
    public async Task Webhooks_need_a_valid_signature()
    {
        await StartAsync();
        var (_, olga) = await PersonAsync("olga");
        using (await olga.SendJsonAsync(HttpMethod.Post, Checkout, new { interval = "month" }))
        {
        }

        _stripe.Subscriptions["sub_1"] = new("sub_1", "cus_1", "price_pro_month");
        using var forged = await FakeStripe.DeliverAsync(Host, "cus_1", secret: "whsec_wrong");

        await ProblemResponse.AssertProblemAsync(forged, HttpStatusCode.BadRequest, ErrorCodes.BadRequest);
        Assert.Equal("free", await PlanAsync(olga));
    }

    [Fact]
    public async Task Events_about_strangers_are_accepted_and_ignored()
    {
        await StartAsync();

        using var response = await FakeStripe.DeliverAsync(Host, "cus_other");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(0, await Host.QueryAsync(db => db.Subscriptions.CountAsync(Ct)));
    }

    [Fact]
    public async Task A_failed_sync_is_repeated_by_stripe()
    {
        await StartAsync();
        var (_, olga) = await PersonAsync("olga");
        using (await olga.SendJsonAsync(HttpMethod.Post, Checkout, new { interval = "month" }))
        {
        }

        _stripe.Subscriptions["sub_1"] = new("sub_1", "cus_1", "price_pro_month");
        _stripe.Down = true;
        using (var failed = await FakeStripe.DeliverAsync(Host, "cus_1", "evt_1"))
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, failed.StatusCode);
        }

        _stripe.Down = false;
        using (var repeated = await FakeStripe.DeliverAsync(Host, "cus_1", "evt_1"))
        {
            Assert.Equal(HttpStatusCode.NoContent, repeated.StatusCode);
        }

        Assert.Equal("pro", await PlanAsync(olga));
    }

    [Fact]
    public async Task Subscribers_use_the_portal_instead_of_a_second_checkout()
    {
        await StartAsync();
        var (_, olga) = await PersonAsync("olga");
        using (var early = await olga.SendJsonAsync(HttpMethod.Post, Portal))
        {
            await ProblemResponse.AssertProblemAsync(early, HttpStatusCode.NotFound, ErrorCodes.NotFound);
        }

        using (await olga.SendJsonAsync(HttpMethod.Post, Checkout, new { interval = "month" }))
        {
        }

        // Paid, but the webhook has not arrived: checkout asks Stripe itself.
        _stripe.Subscriptions["sub_1"] = new("sub_1", "cus_1", "price_pro_month");
        using (var second = await olga.SendJsonAsync(HttpMethod.Post, Checkout, new { interval = "month" }))
        {
            await ProblemResponse.AssertProblemAsync(second, HttpStatusCode.Conflict, ErrorCodes.SubscriptionExists);
        }

        Assert.False((bool)(await BillingAsync(olga))["checkoutAvailable"]!);
        using var portal = await olga.SendJsonAsync(HttpMethod.Post, Portal);
        Assert.Equal("https://billing.stripe.test/bps_1", (string?)(await portal.JsonAsync())["url"]);
        Assert.Equal("cus_1", _stripe.Form("POST /v1/billing_portal/sessions")["customer"]);
    }

    [Fact]
    public async Task An_unknown_price_keeps_the_plan_a_subscriber_has_and_grants_nobody_a_new_one()
    {
        await StartAsync();
        var (_, olga) = await PersonAsync("olga");
        await SubscribeAsync(olga);
        await ChangeAsync(s => s with { PriceId = "price_retired" });
        Assert.Equal("pro", await PlanAsync(olga));

        var (_, mia) = await PersonAsync("mia");
        using (await mia.SendJsonAsync(HttpMethod.Post, Checkout, new { interval = "month" }))
        {
        }

        _stripe.Subscriptions["sub_2"] = new("sub_2", "cus_2", "price_retired");
        using var delivered = await FakeStripe.DeliverAsync(Host, "cus_2");
        Assert.Equal(HttpStatusCode.NoContent, delivered.StatusCode);
        Assert.Equal("free", await PlanAsync(mia));
    }

    [Fact]
    public async Task Members_of_a_pro_owners_group_can_go_beyond_free_there_only()
    {
        await StartAsync(s =>
        {
            s["Plans:Free:EventsWithOverrides"] = "1";
        });
        var (_, olga) = await PersonAsync("olga");
        var (miaEmail, mia) = await PersonAsync("mia");
        await SubscribeAsync(olga);
        var lions = await olga.CreateGroupAsync("Lions");
        await Host.AddMemberAsync(lions, (await Host.FindUserAsync(miaEmail)).Id, GroupRole.Member);
        var club = await olga.CreateCalendarAsync("Club", lions);
        for (var day = 1; day <= 3; day++)
        {
            await OverrideAsync(mia, club, day, HttpStatusCode.OK);
        }

        var own = await mia.CreateCalendarAsync("Mia");
        await OverrideAsync(mia, own, 4, HttpStatusCode.OK);
        await OverrideAsync(mia, own, 5, HttpStatusCode.PaymentRequired);

        // Olga's meter shows who uses her plan.
        var usage = (await EntitlementsAsync(olga))["usage"]!;
        Assert.Equal(1, (int)usage["ownedCalendars"]!);
        Assert.Equal(1, (int)usage["ownedGroups"]!);
        Assert.Equal(3, (int)usage["eventsWithOverrides"]!);
        var creator = Assert.Single(usage["eventsWithOverridesByCreator"]!.AsArray())!;
        Assert.Equal((await Host.FindUserAsync(miaEmail)).Id, (Guid)creator["userId"]!);
        Assert.Equal(3, (int)creator["count"]!);
        var group = Assert.Single(usage["membersPerGroup"]!.AsArray())!;
        Assert.Equal("Lions", (string?)group["name"]);
        Assert.Equal(2, (int)group["members"]!);
    }

    [Fact]
    public async Task Reconciling_repairs_a_lost_webhook()
    {
        await StartAsync();
        var (_, olga) = await PersonAsync("olga");
        using (await olga.SendJsonAsync(HttpMethod.Post, Checkout, new { interval = "month" }))
        {
        }

        _stripe.Subscriptions["sub_1"] = new("sub_1", "cus_1", "price_pro_month");
        await RunAsync<BillingReconcileJobHandler>();

        Assert.Equal("pro", await PlanAsync(olga));
    }

    [Fact]
    public async Task Deleting_the_account_cancels_every_subscription()
    {
        await StartAsync();
        var (email, olga) = await PersonAsync("olga");
        await SubscribeAsync(olga);
        _stripe.Subscriptions["sub_2"] = new("sub_2", "cus_1", "price_unknown");
        _stripe.Subscriptions["sub_other"] = new("sub_other", "cus_other", "price_pro_month");
        var olgaId = (await Host.FindUserAsync(email)).Id;

        await PurgeAsync(olgaId);

        // Queued with the deletion, so an unreachable provider only delays it.
        Assert.Equal("active", _stripe.Subscriptions["sub_1"].Status);
        var payload = await Host.QueryAsync(db => db.Database.SqlQuery<string>($"SELECT payload::text AS \"Value\" FROM jobs WHERE type = 'billing.cancel'").SingleAsync(Ct));
        _stripe.Down = true;
        await Assert.ThrowsAsync<AppException>(() => RunAsync<BillingCancelJobHandler>(payload));
        _stripe.Down = false;
        await RunAsync<BillingCancelJobHandler>(payload);
        await RunAsync<BillingCancelJobHandler>(payload); // repeated: nothing left to cancel

        Assert.Equal("canceled", _stripe.Subscriptions["sub_1"].Status);
        Assert.Equal("canceled", _stripe.Subscriptions["sub_2"].Status);
        Assert.Equal("active", _stripe.Subscriptions["sub_other"].Status);
        Assert.Equal(SubscriptionStatus.Canceled, await Host.QueryAsync(db => db.Subscriptions.Where(s => s.SubjectId == olgaId).Select(s => s.Status).SingleAsync(Ct)));

        // A checkout page that was still open and is paid afterwards.
        _stripe.Subscriptions["sub_3"] = new("sub_3", "cus_1", "price_pro_month");
        await RunAsync<BillingReconcileJobHandler>();
        Assert.Equal("canceled", _stripe.Subscriptions["sub_3"].Status);
    }

    [Fact]
    public async Task A_deletion_repeated_after_a_restore_cancels_too()
    {
        await StartAsync();
        var (email, olga) = await PersonAsync("olga");
        await SubscribeAsync(olga);
        var olgaId = (await Host.FindUserAsync(email)).Id;

        await using (var scope = Host.Api.Services.CreateAsyncScope())
        {
            Assert.True(await scope.ServiceProvider.GetRequiredService<AccountPurgeService>().RepeatAsync(olgaId, Ct));
        }

        await RunAsync<BillingCancelJobHandler>(await Host.QueryAsync(db => db.Database.SqlQuery<string>($"SELECT payload::text AS \"Value\" FROM jobs WHERE type = 'billing.cancel'").SingleAsync(Ct)));
        Assert.Equal("canceled", _stripe.Subscriptions["sub_1"].Status);
    }

    [Fact]
    public async Task Deleting_an_account_without_a_customer_queues_nothing()
    {
        await StartAsync();
        var (email, _) = await PersonAsync("olga");

        await PurgeAsync((await Host.FindUserAsync(email)).Id);

        Assert.Equal(0, await Host.QueryAsync(db => db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM jobs WHERE type = 'billing.cancel'").SingleAsync(Ct)));
    }

    [Fact]
    public async Task Without_stripe_keys_plans_apply_but_nobody_can_subscribe()
    {
        _host = await ApiTestHost.StartAsync(postgres, s =>
        {
            s["Billing:Provider"] = "stripe";
            s["Plans:TrialDays"] = "0";
        });
        var (_, olga) = await PersonAsync("olga");

        Assert.Equal("free", await PlanAsync(olga));
        Assert.False((bool)(await BillingAsync(olga))["checkoutAvailable"]!);
        using var checkout = await olga.SendJsonAsync(HttpMethod.Post, Checkout, new { interval = "month" });
        await ProblemResponse.AssertProblemAsync(checkout, HttpStatusCode.ServiceUnavailable, ErrorCodes.ServiceUnavailable);
        using var webhook = await FakeStripe.DeliverAsync(Host, "cus_1");
        Assert.Equal(HttpStatusCode.NotFound, webhook.StatusCode);
    }

    [Fact]
    public async Task Self_hosted_instances_have_no_billing()
    {
        _host = await ApiTestHost.StartAsync(postgres);
        var (_, olga) = await PersonAsync("olga");

        Assert.Equal("selfhost", await PlanAsync(olga));
        using var subscription = await olga.GetAsync(new Uri("/api/v1/billing/subscription", UriKind.Relative), Ct);
        await ProblemResponse.AssertProblemAsync(subscription, HttpStatusCode.NotFound, ErrorCodes.NotFound);
        using var checkout = await olga.SendJsonAsync(HttpMethod.Post, Checkout, new { interval = "month" });
        Assert.Equal(HttpStatusCode.NotFound, checkout.StatusCode);
        using var portal = await olga.SendJsonAsync(HttpMethod.Post, Portal);
        Assert.Equal(HttpStatusCode.NotFound, portal.StatusCode);
    }

    private async Task StartAsync(Action<Dictionary<string, string?>>? configure = null) =>
        _host = await ApiTestHost.StartAsync(
            postgres,
            s =>
            {
                FakeStripe.Configure(s);
                s["Plans:TrialDays"] = "0";
                configure?.Invoke(s);
            },
            _stripe.Register);

    /// <summary>Runs a worker job with the services of the api.</summary>
    private async Task RunAsync<THandler>(string payload = "{}")
        where THandler : IJobHandler
    {
        await using var scope = Host.Api.Services.CreateAsyncScope();
        var job = ActivatorUtilities.CreateInstance<THandler>(scope.ServiceProvider);
        await job.HandleAsync(new JobContext(Guid.Empty, job.Type, 1, 1, payload), Ct);
    }

    private async Task PurgeAsync(Guid userId)
    {
        await Host.ExecuteSqlAsync($"UPDATE users SET deleted_at = date_trunc('second', now()) - interval '15 days' WHERE id = {userId}");
        await using var scope = Host.Api.Services.CreateAsyncScope();
        var requestedAt = await Host.QueryAsync(db => db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => u.DeletedAt).SingleAsync(Ct));
        Assert.True(await scope.ServiceProvider.GetRequiredService<AccountPurgeService>().PurgeAsync(userId, requestedAt!.Value, Ct));
    }

    private async Task<(string Email, HttpClient Client)> PersonAsync(string name)
    {
        var email = ApiTestHost.UniqueEmail(name);
        await Host.CreateUserAsync(email, displayName: name);
        var client = await Host.SignedInClientAsync(email);
        _clients.Add(client);
        return (email, client);
    }

    /// <summary>Checkout and payment of the first customer (<c>cus_1</c>, <c>sub_1</c>).</summary>
    private async Task SubscribeAsync(HttpClient client, string? eventId = null)
    {
        using (var checkout = await client.SendJsonAsync(HttpMethod.Post, Checkout, new { interval = "month" }))
        {
            Assert.Equal(HttpStatusCode.OK, checkout.StatusCode);
        }

        _stripe.Subscriptions["sub_1"] = new("sub_1", "cus_1", "price_pro_month");
        using var delivered = await FakeStripe.DeliverAsync(Host, "cus_1", eventId);
        Assert.Equal(HttpStatusCode.NoContent, delivered.StatusCode);
    }

    private async Task ChangeAsync(Func<FakeSubscription, FakeSubscription> change)
    {
        _stripe.Subscriptions["sub_1"] = change(_stripe.Subscriptions["sub_1"]);
        using var delivered = await FakeStripe.DeliverAsync(Host, "cus_1");
        Assert.Equal(HttpStatusCode.NoContent, delivered.StatusCode);
    }

    private static async Task OverrideAsync(HttpClient client, Guid calendar, int day, HttpStatusCode expected)
    {
        var id = await client.CreateEventIdAsync(EventApi.Timed(calendar, start: $"2099-01-0{day}T10:00:00", end: $"2099-01-0{day}T11:00:00"));
        using var response = await client.PutOverridesAsync(id, [EventApi.Everyone("none")]);
        Assert.Equal(expected, response.StatusCode);
    }

    private static async Task<string?> PlanAsync(HttpClient client) => (string?)(await EntitlementsAsync(client))["plan"];

    private static async Task<JsonNode> EntitlementsAsync(HttpClient client)
    {
        using var response = await client.GetAsync(new Uri("/api/v1/me/entitlements", UriKind.Relative), Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.JsonAsync();
    }

    private static async Task<JsonNode> BillingAsync(HttpClient client)
    {
        using var response = await client.GetAsync(new Uri("/api/v1/billing/subscription", UriKind.Relative), Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.JsonAsync();
    }
}
