using System.Buffers.Binary;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using SCalendarPlus.Application.Billing;
using SCalendarPlus.Application.Errors;
using SCalendarPlus.Core.Billing;
using SCalendarPlus.Core.Branding;
using SCalendarPlus.IntegrationTests.Auth;
using SCalendarPlus.IntegrationTests.Billing;
using SCalendarPlus.IntegrationTests.Calendars;
using SCalendarPlus.IntegrationTests.Events;
using SCalendarPlus.IntegrationTests.Groups;
using SCalendarPlus.IntegrationTests.Infrastructure;
using SCalendarPlus.IntegrationTests.Problems;

namespace SCalendarPlus.IntegrationTests.Branding;

/// <summary>
/// Own branding (docs/product/plans.md): the monthly add-on, and what guests see with and without it. Who may manage
/// brands is also in the authorization matrix.
/// </summary>
[Trait(PostgresFixture.Category, PostgresFixture.Docker)]
public sealed class BrandTests(PostgresFixture postgres) : IAsyncDisposable
{
    private const string Checkout = "/api/v1/billing/branding/checkout-session";

    private static readonly string[] _weekdays = ["monday", "tuesday", "wednesday", "thursday", "friday", "saturday", "sunday"];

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

    /// <summary>The start of a PNG file, as far as uploads are checked.</summary>
    internal static byte[] Png(int width, int height)
    {
        byte[] png = [0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a, 0, 0, 0, 13, .. "IHDR"u8, .. new byte[8], 8, 6, 0, 0, 0, 0, 0, 0, 0];
        BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(16), width);
        BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(20), height);
        return png;
    }

    [Fact]
    public async Task The_add_on_is_bought_on_top_of_a_paid_plan()
    {
        await StartAsync();
        var (_, olga) = await PersonAsync("Olga");
        using (var early = await olga.SendJsonAsync(HttpMethod.Post, Checkout))
        {
            var problem = await ProblemResponse.AssertProblemAsync(early, HttpStatusCode.PaymentRequired, ErrorCodes.FeatureNotInPlan);
            Assert.Equal("branding", (string?)problem["feature"]);
        }

        Assert.Equal((false, true, false), await AddOnAsync(olga));
        await SubscribeAsync("sub_1", "price_pro_month");
        Assert.Equal((false, true, true), await AddOnAsync(olga));

        using (var checkout = await olga.SendJsonAsync(HttpMethod.Post, Checkout))
        {
            Assert.Equal(HttpStatusCode.OK, checkout.StatusCode);
        }

        var form = _stripe.Form("POST /v1/checkout/sessions");
        Assert.Equal(("cus_1", "price_branding_month", "1"), (form["customer"], form["line_items[0][price]"], form["line_items[0][quantity]"]));
        Assert.Equal("https://app.example.test/settings/billing?checkout=branding", form["success_url"]);

        await SubscribeAsync("sub_2", "price_branding_month");
        Assert.Equal((true, true, false), await AddOnAsync(olga));
        var billing = await GetAsync(olga, "/api/v1/billing/subscription");
        Assert.Equal("pro", (string?)billing["subscription"]!["plan"]); // the add-on is not taken for the plan
        using var second = await olga.SendJsonAsync(HttpMethod.Post, Checkout);
        await ProblemResponse.AssertProblemAsync(second, HttpStatusCode.Conflict, ErrorCodes.SubscriptionExists);
    }

    [Fact]
    public async Task An_add_on_alone_gives_no_plan_and_ends_when_the_plan_does()
    {
        await StartAsync();
        var (_, olga) = await PersonAsync("Olga");
        using (await olga.SendJsonAsync(HttpMethod.Post, "/api/v1/billing/checkout-session", new { interval = "month" }))
        {
        }

        await SubscribeAsync("sub_1", "price_pro_month");
        await SubscribeAsync("sub_2", "price_branding_month");
        Assert.False(_stripe.Subscriptions["sub_2"].CancelAtPeriodEnd);

        _stripe.Subscriptions["sub_1"] = _stripe.Subscriptions["sub_1"] with { Status = "canceled" };
        await DeliverAsync();

        Assert.Equal("free", (string?)(await GetAsync(olga, "/api/v1/me/entitlements"))["plan"]);
        Assert.Equal((false, true, false), await AddOnAsync(olga));
        Assert.True(_stripe.Subscriptions["sub_2"].CancelAtPeriodEnd); // nobody pays on for what they cannot use
    }

    [Fact]
    public async Task Without_a_price_it_is_not_for_sale_but_an_admin_can_give_it()
    {
        await StartAsync(s => s["Billing:Stripe:Prices:BrandingMonthly"] = null);
        var (id, olga) = await PersonAsync("Olga");
        using (var refused = await olga.SendJsonAsync(HttpMethod.Post, Checkout))
        {
            await ProblemResponse.AssertProblemAsync(refused, HttpStatusCode.ServiceUnavailable, ErrorCodes.ServiceUnavailable);
        }

        var addOn = await GrantAsync(id, AddOn.Branding);
        Assert.Equal((false, false, false), await AddOnAsync(olga)); // needs the plan, and is not one
        Assert.Equal("free", (string?)(await GetAsync(olga, "/api/v1/me/entitlements"))["plan"]);

        await GrantAsync(id, addOn: null);
        Assert.Equal((true, false, false), await AddOnAsync(olga)); // the plan did not replace the add-on
        await UseGrantsAsync(s => s.RevokeAsync(addOn.Id, Ct));
        Assert.Equal((false, false, false), await AddOnAsync(olga));
        Assert.Equal("pro", (string?)(await GetAsync(olga, "/api/v1/me/entitlements"))["plan"]);
    }

    [Fact]
    public async Task Guests_see_the_brand_only_while_it_is_paid()
    {
        await StartAsync();
        var (id, olga) = await PersonAsync("Olga");
        var brand = await CreateBrandAsync(olga, new
        {
            name = "Studio Mia",
            color = "#FFD400",
            theme = "dark",
            transparentBackground = true,
            imprintUrl = "https://mia.example/imprint",
            replyTo = "hello@mia.example",
        });
        using (var upload = await UploadAsync(olga, brand, Png(300, 100)))
        {
            Assert.Equal(HttpStatusCode.OK, upload.StatusCode);
        }

        var slug = await CreatePageAsync(olga, await olga.CreateCalendarAsync(), brand);
        var guest = Host.CreateClient();
        _clients.Add(guest);

        var page = await GetAsync(guest, $"/api/v1/public/booking-pages/{slug}");
        Assert.Null(page["brand"]);
        Assert.True((bool)page["poweredBy"]!); // Free

        await GrantAsync(id, addOn: null);
        page = await GetAsync(guest, $"/api/v1/public/booking-pages/{slug}");
        Assert.Null(page["brand"]);
        Assert.False((bool)page["poweredBy"]!);

        var grant = await GrantAsync(id, AddOn.Branding);
        var shown = (await GetAsync(guest, $"/api/v1/public/booking-pages/{slug}"))["brand"]!;
        Assert.Equal(
            ("Studio Mia", "#ffd400", "dark", true, "https://mia.example/imprint"),
            ((string?)shown["name"], (string?)shown["color"], (string?)shown["theme"], (bool)shown["transparentBackground"]!, (string?)shown["imprintUrl"]));
        Assert.Null(shown["replyTo"]);
        using (var logo = await guest.GetAsync(new Uri((string)shown["logoUrl"]!, UriKind.Relative), Ct))
        {
            Assert.Equal(HttpStatusCode.OK, logo.StatusCode);
            Assert.Equal("image/png", logo.Content.Headers.ContentType?.MediaType);
            Assert.True(logo.Headers.CacheControl!.Public);
            Assert.Equal(Png(300, 100), await logo.Content.ReadAsByteArrayAsync(Ct));
        }

        // The mail and the appointment carry the brand, too.
        var email = ApiTestHost.UniqueEmail("guest");
        var token = await BookAsync(guest, slug, 0, email);
        var mail = await Host.SingleEmailToAsync(email);
        Assert.Equal(("Studio Mia", "hello@mia.example"), (mail.FromName, mail.ReplyTo));
        Assert.Contains("background:#ffd400;color:#000000", mail.HtmlBody, StringComparison.Ordinal);
        Assert.EndsWith("-- \nStudio Mia\nhello@mia.example\n", mail.TextBody, StringComparison.Ordinal);
        Assert.DoesNotContain("sCalendarPlus", mail.Subject + mail.TextBody + mail.HtmlBody, StringComparison.OrdinalIgnoreCase);
        using (var lookup = await guest.SendJsonAsync(HttpMethod.Post, "/api/v1/public/bookings/lookup", new { token }))
        {
            Assert.Equal("Studio Mia", (string?)(await lookup.JsonAsync())["brand"]!["name"]);
        }

        await UseGrantsAsync(s => s.RevokeAsync(grant.Id, Ct));
        Assert.Null((await GetAsync(guest, $"/api/v1/public/booking-pages/{slug}"))["brand"]);
        var later = ApiTestHost.UniqueEmail("guest");
        await BookAsync(guest, slug, 1, later);
        Assert.Null((await Host.SingleEmailToAsync(later)).FromName);
        Assert.Single((await GetAsync(olga, "/api/v1/brands"))["items"]!.AsArray()); // still stored
    }

    [Fact]
    public async Task Pages_use_brands_of_whoever_pays_for_the_calendar()
    {
        await StartAsync(s => s["Billing:Provider"] = "none");
        var (_, olga) = await PersonAsync("Olga");
        var (_, max) = await PersonAsync("Max");
        var mine = await CreateBrandAsync(olga, new { name = "Olga" });
        var other = await CreateBrandAsync(max, new { name = "Max" });
        var calendar = await olga.CreateCalendarAsync();

        using (var refused = await olga.SendJsonAsync(HttpMethod.Post, "/api/v1/booking-pages", PageSettings(calendar, other)))
        {
            var problem = await ProblemResponse.AssertProblemAsync(refused, HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed);
            Assert.NotNull(problem["errors"]!["brandId"]);
        }

        var choices = await GetAsync(olga, $"/api/v1/calendars/{calendar}/brands");
        Assert.True((bool)choices["active"]!); // self-host: no plans, everything included
        Assert.Equal(mine, (Guid)Assert.Single(choices["items"]!.AsArray())!["id"]!);

        // A deleted brand leaves the page with the product's look.
        var slug = await CreatePageAsync(olga, calendar, mine);
        Assert.Equal("Olga", (string?)(await GetAsync(olga, $"/api/v1/public/booking-pages/{slug}"))["brand"]!["name"]);
        await Host.QueryAsync(async db =>
        {
            db.Brands.Remove(db.Brands.Single(b => b.Id == mine));
            return await db.SaveChangesAsync(Ct);
        });
        var page = await GetAsync(olga, $"/api/v1/public/booking-pages/{slug}");
        Assert.Null(page["brand"]);
        Assert.False((bool)page["poweredBy"]!);
    }

    [Fact]
    public async Task Sizes_limit_brands_and_the_pages_of_each()
    {
        await StartAsync();
        var (id, olga) = await PersonAsync("Olga");
        await GrantAsync(id, addOn: null);
        await GrantAsync(id, AddOn.Branding);
        var calendar = await olga.CreateCalendarAsync();
        var first = await CreateBrandAsync(olga, new { name = "First" });
        using (var refused = await olga.SendJsonAsync(HttpMethod.Post, "/api/v1/brands", new { name = "Second" }))
        {
            await ProblemResponse.AssertProblemAsync(refused, HttpStatusCode.Conflict, ErrorCodes.Conflict);
        }

        for (var i = 0; i < 3; i++)
        {
            await CreatePageAsync(olga, calendar, first);
        }

        using (var refused = await olga.SendJsonAsync(HttpMethod.Post, "/api/v1/booking-pages", PageSettings(calendar, first)))
        {
            var problem = await ProblemResponse.AssertProblemAsync(refused, HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed);
            Assert.NotNull(problem["errors"]!["brandId"]);
        }

        await CreatePageAsync(olga, calendar, brand: null); // pages without a brand do not count

        // A reseller: a custom size, given by an admin.
        await GrantAsync(id, AddOn.Branding, new(2, 4));
        var fourth = await CreatePageAsync(olga, calendar, first);
        var other = await CreatePageAsync(olga, calendar, await CreateBrandAsync(olga, new { name = "Second" }));
        var list = await GetAsync(olga, "/api/v1/brands");
        Assert.Equal((2, 4, 4), ((int)list["maxBrands"]!, (int)list["maxPagesPerBrand"]!, (int)list["pagesByBrand"]![first.ToString()]!));
        Assert.NotNull(await ShownAsync(fourth));
        Assert.NotNull(await ShownAsync(other));

        // Back to the normal size: the oldest keep their brand, nothing is deleted.
        await GrantAsync(id, AddOn.Branding);
        Assert.Null(await ShownAsync(fourth));
        Assert.Null(await ShownAsync(other));
        Assert.Equal(2, (await GetAsync(olga, "/api/v1/brands"))["items"]!.AsArray().Count);

        async Task<JsonNode?> ShownAsync(string slug) => (await GetAsync(olga, $"/api/v1/public/booking-pages/{slug}"))["brand"];
    }

    [Fact]
    public async Task Settings_and_logos_are_checked()
    {
        await StartAsync();
        var (_, olga) = await PersonAsync("Olga");
        foreach (var (field, body) in new (string, object)[]
        {
            ("name", new { name = " " }),
            ("name", new { name = "a\r\nBcc: b" }),
            ("color", new { name = "A", color = "red" }),
            ("theme", new { name = "A", theme = "blue" }),
            ("imprintUrl", new { name = "A", imprintUrl = "javascript:alert(1)" }),
            ("replyTo", new { name = "A", replyTo = "a@b.example, c@d.example" }),
        })
        {
            using var refused = await olga.SendJsonAsync(HttpMethod.Post, "/api/v1/brands", body);
            var problem = await ProblemResponse.AssertProblemAsync(refused, HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed);
            Assert.True(problem["errors"]![field] is not null, $"{field}: {problem}");
        }

        var brand = await CreateBrandAsync(olga, new { name = "A" });
        foreach (var content in new[] { "<svg xmlns='http://www.w3.org/2000/svg'/>"u8.ToArray(), Png(2001, 10) })
        {
            using var refused = await UploadAsync(olga, brand, content);
            var problem = await ProblemResponse.AssertProblemAsync(refused, HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed);
            Assert.NotNull(problem["errors"]!["logo"]);
        }

        foreach (var extra in new[] { 1, 100_000 })
        {
            using var large = await UploadAsync(olga, brand, [.. Png(10, 10), .. new byte[(256 * 1024) + extra]]);
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, large.StatusCode);
        }
    }

    [Fact]
    public async Task Changes_need_the_current_version_and_a_new_logo_gets_a_new_address()
    {
        await StartAsync();
        var (_, olga) = await PersonAsync("Olga");
        var brand = await CreateBrandAsync(olga, new { name = "A" });
        using var first = await olga.GetAsync(new Uri($"/api/v1/brands/{brand}", UriKind.Relative), Ct);
        var etag = first.Headers.ETag!.ToString();
        using (var updated = await olga.SendJsonAsync(HttpMethod.Put, $"/api/v1/brands/{brand}", new { name = "B" }, etag))
        {
            Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        }

        using (var stale = await olga.SendJsonAsync(HttpMethod.Put, $"/api/v1/brands/{brand}", new { name = "C" }, etag))
        {
            await ProblemResponse.AssertProblemAsync(stale, HttpStatusCode.PreconditionFailed, ErrorCodes.PreconditionFailed);
        }

        using var upload = await UploadAsync(olga, brand, Png(10, 10));
        var old = (string)(await upload.JsonAsync())["logoUrl"]!;
        using var again = await UploadAsync(olga, brand, Png(20, 10));
        Assert.NotEqual(old, (string)(await again.JsonAsync())["logoUrl"]!);
        using var gone = await olga.GetAsync(new Uri(old, UriKind.Relative), Ct);
        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);

        using var deleted = await olga.SendJsonAsync(HttpMethod.Delete, $"/api/v1/brands/{brand}", ifMatch: "*");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal(["brand.created", "brand.updated", "brand.updated", "brand.updated", "brand.deleted"], (await Host.AuditEventsAsync("brand", brand)).Select(a => a.Action));
    }

    [Fact]
    public async Task An_organization_buys_the_add_on_for_its_groups()
    {
        await StartAsync();
        var (_, olga) = await PersonAsync("Olga");
        var lions = await olga.CreateGroupAsync("Lions");
        using var created = await olga.SendJsonAsync(HttpMethod.Post, "/api/v1/orgs", new { name = "Club" });
        var org = (Guid)(await created.JsonAsync())["id"]!;
        using (await olga.SendJsonAsync(HttpMethod.Post, $"/api/v1/orgs/{org}/checkout-session", new { interval = "month" }))
        {
        }

        await SubscribeAsync("sub_1", "price_team_month", 3);
        using (var joined = await olga.SendJsonAsync(HttpMethod.Put, $"/api/v1/orgs/{org}/groups/{lions}"))
        {
            Assert.Equal(HttpStatusCode.NoContent, joined.StatusCode);
        }

        using (var checkout = await olga.SendJsonAsync(HttpMethod.Post, $"/api/v1/orgs/{org}/branding/checkout-session"))
        {
            Assert.Equal(HttpStatusCode.OK, checkout.StatusCode);
        }

        Assert.Equal("price_branding_team_month", _stripe.Requests.Last(r => r.Operation == "POST /v1/checkout/sessions").Form["line_items[0][price]"]);
        await SubscribeAsync("sub_2", "price_branding_team_month");
        var brand = await CreateBrandAsync(olga, new { name = "Club", organizationId = org });
        var slug = await CreatePageAsync(olga, await olga.CreateCalendarAsync("Club", lions), brand);

        Assert.Equal("Club", (string?)(await GetAsync(olga, $"/api/v1/public/booking-pages/{slug}"))["brand"]!["name"]);
        Assert.True((bool)(await GetAsync(olga, $"/api/v1/orgs/{org}/subscription"))["branding"]!["active"]!);
        Assert.Equal((false, true, false), await AddOnAsync(olga)); // not Olga's own
        Assert.Equal(1, _stripe.Subscriptions["sub_2"].Quantity); // seats belong to the plan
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

    private async Task<(Guid Id, HttpClient Client)> PersonAsync(string name)
    {
        var email = ApiTestHost.UniqueEmail(name);
        var id = await Host.CreateUserAsync(email, displayName: name);
        var client = await Host.SignedInClientAsync(email);
        _clients.Add(client);
        return (id, client);
    }

    /// <summary>A payment of the first customer (<c>cus_1</c>), who has opened a checkout before.</summary>
    private async Task SubscribeAsync(string id, string price, int quantity = 1)
    {
        _stripe.Subscriptions[id] = new(id, "cus_1", price, Quantity: quantity);
        await DeliverAsync();
    }

    private async Task DeliverAsync()
    {
        using var delivered = await FakeStripe.DeliverAsync(Host, "cus_1");
        Assert.Equal(HttpStatusCode.NoContent, delivered.StatusCode);
    }

    private Task<PlanGrant> GrantAsync(Guid userId, AddOn? addOn, BrandingLimits? size = null) =>
        UseGrantsAsync(s => s.GrantAsync(Guid.CreateVersion7(), BillingSubjectType.User, userId, endsAt: null, note: null, addOn, size, Ct));

    private async Task<T> UseGrantsAsync<T>(Func<PlanGrantService, Task<T>> use)
    {
        await using var scope = Host.Api.Services.CreateAsyncScope();
        return await use(scope.ServiceProvider.GetRequiredService<PlanGrantService>());
    }

    private static async Task<(bool Active, bool ForSale, bool CheckoutAvailable)> AddOnAsync(HttpClient client)
    {
        var addOn = (await GetAsync(client, "/api/v1/billing/subscription"))["branding"]!;
        return ((bool)addOn["active"]!, (bool)addOn["forSale"]!, (bool)addOn["checkoutAvailable"]!);
    }

    private static async Task<Guid> CreateBrandAsync(HttpClient client, object brand)
    {
        using var response = await client.SendJsonAsync(HttpMethod.Post, "/api/v1/brands", brand);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return (Guid)(await response.JsonAsync())["id"]!;
    }

    private static async Task<HttpResponseMessage> UploadAsync(HttpClient client, Guid brand, byte[] image)
    {
        using var content = new ByteArrayContent(image);
        content.Headers.ContentType = new("image/png");
        return await client.PutAsync(new Uri($"/api/v1/brands/{brand}/logo", UriKind.Relative), content, Ct);
    }

    private static object PageSettings(Guid calendar, Guid? brand) => new
    {
        calendarId = calendar,
        title = "First call",
        timeZone = "Europe/Berlin",
        durationMinutes = 60,
        brandId = brand,
        weeklyHours = _weekdays.Select(day => new { day, start = "00:00", end = "24:00" }),
        fields = new[] { new { key = "email", type = "email", label = "Email", required = true } },
    };

    private static async Task<string> CreatePageAsync(HttpClient client, Guid calendar, Guid? brand)
    {
        using var response = await client.SendJsonAsync(HttpMethod.Post, "/api/v1/booking-pages", PageSettings(calendar, brand));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return (string)(await response.JsonAsync())["slug"]!;
    }

    private static async Task<string> BookAsync(HttpClient guest, string slug, int slot, string email)
    {
        var day = DateTime.UtcNow.Date.AddDays(3).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var slots = (await GetAsync(guest, $"/api/v1/public/booking-pages/{slug}/slots?from={day}&to={day}"))["items"]!.AsArray();
        using var response = await guest.SendJsonAsync(
            HttpMethod.Post, $"/api/v1/public/booking-pages/{slug}/bookings", new { start = (string?)slots[slot]!["start"], name = "Mia", answers = new { email } });
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return (string)(await response.JsonAsync())["token"]!;
    }

    private static async Task<JsonNode> GetAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(new Uri(path, UriKind.Relative), Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return await response.JsonAsync();
    }
}
