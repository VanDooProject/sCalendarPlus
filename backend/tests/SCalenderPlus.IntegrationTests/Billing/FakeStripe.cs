using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using NodaTime;
using SCalenderPlus.Infrastructure.Billing;
using SCalenderPlus.IntegrationTests.Auth;

namespace SCalenderPlus.IntegrationTests.Billing;

/// <summary>
/// Stripe's REST api as far as we use it, below the real Stripe.net client: remembers requests, answers with the
/// subscriptions a test sets, and signs webhook calls like Stripe does.
/// </summary>
internal sealed class FakeStripe : HttpMessageHandler
{
    public const string WebhookSecret = "whsec_test";
    public const string WebhookPath = "/api/billing/webhooks/stripe";

    private int _customers;

    /// <summary>Requests as <c>METHOD path</c> with their form fields, oldest first.</summary>
    public ConcurrentQueue<(string Operation, IReadOnlyDictionary<string, string> Form)> Requests { get; } = new();

    public ConcurrentDictionary<string, FakeSubscription> Subscriptions { get; } = new(StringComparer.Ordinal);

    public bool Down { get; set; }

    public static void Configure(Dictionary<string, string?> settings)
    {
        settings["Billing:Provider"] = "stripe";
        settings["Billing:Stripe:SecretKey"] = "sk_test_x";
        settings["Billing:Stripe:WebhookSecret"] = WebhookSecret;
        settings["Billing:Stripe:Prices:ProMonthly"] = "price_pro_month";
        settings["Billing:Stripe:Prices:ProYearly"] = "price_pro_year";
        settings["Billing:Stripe:Prices:TeamMonthly"] = "price_team_month";
        settings["Billing:Stripe:Prices:TeamYearly"] = "price_team_year";
        settings["Billing:Stripe:Prices:BrandingMonthly"] = "price_branding_month";
        settings["Billing:Stripe:Prices:BrandingTeamMonthly"] = "price_branding_team_month";
    }

    public void Register(IServiceCollection services) =>
        services.AddHttpClient(StripeBillingProvider.HttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => this)
            .SetHandlerLifetime(Timeout.InfiniteTimeSpan);

    public IReadOnlyDictionary<string, string> Form(string operation) => Assert.Single(Requests, r => r.Operation == operation).Form;

    /// <summary>Delivers a signed event about the customer.</summary>
    public static async Task<HttpResponseMessage> DeliverAsync(ApiTestHost host, string customerId, string? eventId = null, string type = "customer.subscription.updated", string secret = WebhookSecret)
    {
        var payload = JsonSerializer.Serialize(new
        {
            id = eventId ?? "evt_" + Guid.NewGuid().ToString("N"),
            @object = "event",
            api_version = "2020-08-27", // not the client's: must not matter
            type,
            data = new { @object = new { id = "sub_x", @object = "subscription", customer = customerId } },
        });
        using var client = host.CreateClient(csrfHeader: false);
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(WebhookPath, UriKind.Relative))
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json"),
        };
        request.Headers.TryAddWithoutValidation("Stripe-Signature", Stripe.EventUtility.GenerateSignatureHeader(payload, secret));
        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (Down)
        {
            throw new HttpRequestException("Stripe is down.");
        }

        var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
        var form = QueryHelpers.ParseQuery(body).ToDictionary(p => p.Key, p => p.Value.ToString(), StringComparer.Ordinal);
        var operation = $"{request.Method} {request.RequestUri!.AbsolutePath}";
        Requests.Enqueue((operation, form));
        if (request.Method == HttpMethod.Delete && Subscriptions.TryGetValue(request.RequestUri.Segments[^1], out var cancelled) && cancelled.Status != "canceled")
        {
            cancelled = cancelled with { Status = "canceled", EndedAt = SystemClock.Instance.GetCurrentInstant() };
            Subscriptions[cancelled.Id] = cancelled;
            return Json(cancelled.ToJson());
        }

        if (request.RequestUri.AbsolutePath.StartsWith("/v1/subscriptions/", StringComparison.Ordinal))
        {
            var id = request.RequestUri.Segments[^1];
            if (form.TryGetValue("items[0][quantity]", out var quantity))
            {
                Assert.Equal("si_" + id, form["items[0][id]"]);
                Subscriptions[id] = Subscriptions[id] with { Quantity = int.Parse(quantity, CultureInfo.InvariantCulture) };
            }

            if (form.TryGetValue("cancel_at_period_end", out var cancel))
            {
                Subscriptions[id] = Subscriptions[id] with { CancelAtPeriodEnd = bool.Parse(cancel) };
            }

            return Json(Subscriptions[id].ToJson());
        }

        return operation switch
        {
            "POST /v1/customers" => Json(new { id = $"cus_{Interlocked.Increment(ref _customers)}", @object = "customer" }),
            "POST /v1/checkout/sessions" => Json(new { id = "cs_1", @object = "checkout.session", url = "https://checkout.stripe.test/cs_1" }),
            "POST /v1/billing_portal/sessions" => Json(new { id = "bps_1", @object = "billing_portal.session", url = "https://billing.stripe.test/bps_1" }),
            "GET /v1/subscriptions" => Json(new
            {
                @object = "list",
                has_more = false,
                data = Subscriptions.Values
                    .Where(s => s.CustomerId == QueryHelpers.ParseQuery(request.RequestUri.Query)["customer"])
                    .Select(s => s.ToJson()),
            }),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("{\"error\":{\"message\":\"unknown\"}}") },
        };
    }

    private static HttpResponseMessage Json(object value) =>
        new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };
}

internal sealed record FakeSubscription(string Id, string CustomerId, string PriceId, string Status = "active", int Quantity = 1)
{
    public static readonly Instant PeriodEnd = Instant.FromUtc(2099, 1, 1, 0, 0);

    public bool CancelAtPeriodEnd { get; init; }

    public Instant? EndedAt { get; init; }

    public object ToJson() => new
    {
        id = Id,
        @object = "subscription",
        customer = CustomerId,
        status = Status,
        start_date = Instant.FromUtc(2026, 1, 1, 0, 0).ToUnixTimeSeconds(),
        cancel_at_period_end = CancelAtPeriodEnd,
        ended_at = EndedAt?.ToUnixTimeSeconds(),
        items = new
        {
            @object = "list",
            data = new[]
            {
                new
                {
                    id = "si_" + Id,
                    @object = "subscription_item",
                    quantity = Quantity,
                    current_period_end = PeriodEnd.ToUnixTimeSeconds(),
                    price = new { id = PriceId, @object = "price", recurring = new { interval = PriceId.EndsWith("year", StringComparison.Ordinal) ? "year" : "month" } },
                },
            },
        },
    };
}
