using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NodaTime;
using SCalenderPlus.Application.Configuration;
using SCalenderPlus.Application.Email;
using SCalenderPlus.Application.Errors;
using SCalenderPlus.Application.Notifications;
using SCalenderPlus.Application.Persistence;
using SCalenderPlus.Application.Push;
using SCalenderPlus.Core.Notifications;
using SCalenderPlus.Infrastructure.Identity;
using SCalenderPlus.Infrastructure.Jobs;
using SCalenderPlus.Infrastructure.Persistence;
using SCalenderPlus.Infrastructure.Push;
using SCalenderPlus.IntegrationTests.Auth;
using SCalenderPlus.IntegrationTests.Groups;
using SCalenderPlus.IntegrationTests.Infrastructure;
using SCalenderPlus.IntegrationTests.Jobs;
using SCalenderPlus.IntegrationTests.Problems;

namespace SCalenderPlus.IntegrationTests.Notifications;

/// <summary>Browsers subscribe and unsubscribe, what is queued for them, and the delivery to the push service.</summary>
[Trait(PostgresFixture.Category, PostgresFixture.Docker)]
public sealed class WebPushTests(PostgresFixture postgres)
{
    private const string Settings = "/api/v1/me/notifications";
    private const string Subscriptions = "/api/v1/me/push-subscriptions";

    private readonly (string Public, string Private) _vapid = NewKeys();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_browser_gets_the_wanted_types_of_whoever_signed_in_last()
    {
        await using var host = await ApiTestHost.StartAsync(postgres, Configure);
        var (mia, miaClient) = await PersonAsync(host, "mia");
        var (max, maxClient) = await PersonAsync(host, "max");
        using (var settings = await miaClient.GetAsync(new Uri(Settings, UriKind.Relative), Ct))
        {
            Assert.Equal(_vapid.Public, (string?)(await settings.JsonAsync())["push"]!["publicKey"]);
        }

        var id = await SubscribeAsync(miaClient, "https://push.example.test/a");
        Assert.Equal(id, await SubscribeAsync(miaClient, "https://push.example.test/a"));
        await NotifyAsync(host, NotificationType.EventReminder, mia, max);
        var queued = Assert.Single(await QueuedAsync(host));
        Assert.Equal(id, (Guid)queued["subscriptionId"]!);
        Assert.Equal("For mia", (string?)queued["content"]!["title"]);
        Assert.Equal("One\nTwo", (string?)queued["content"]!["body"]);
        Assert.Equal("/calendar?view=day", (string?)queued["content"]!["url"]);

        await NotifyAsync(host, NotificationType.Digest, mia);
        using (var off = await miaClient.SendJsonAsync(HttpMethod.Patch, Settings, new { types = new[] { new { type = "event_reminder", push = false } } }, "*"))
        {
            var type = (await off.JsonAsync())["types"]!.AsArray().Single(t => (string?)t!["type"] == "event_reminder")!;
            Assert.False((bool)type["push"]!);
            Assert.True((bool)type["email"]!);
        }

        await NotifyAsync(host, NotificationType.EventReminder, mia);
        Assert.Single(await QueuedAsync(host));

        Assert.Equal(id, await SubscribeAsync(maxClient, "https://push.example.test/a")); // same browser, other account
        await NotifyAsync(host, NotificationType.EventReminder, max);
        Assert.Equal(2, (await QueuedAsync(host)).Count);

        await UnsubscribeAsync(miaClient, id, HttpStatusCode.NotFound); // no longer hers
        Assert.Equal(1, await host.QueryAsync(db => db.PushSubscriptions.CountAsync(Ct)));
        await UnsubscribeAsync(maxClient, id);
        Assert.Equal(0, await host.QueryAsync(db => db.PushSubscriptions.CountAsync(Ct)));
    }

    [Fact]
    public async Task Discreet_messages_leave_the_app_without_the_text()
    {
        await using var host = await ApiTestHost.StartAsync(postgres, Configure);
        var (mia, client) = await PersonAsync(host, "mia");
        await SubscribeAsync(client, "https://push.example.test/a");

        await NotifyAsync(host, NotificationType.EventReminder, new BrandOptions { DiscreetMessages = true }, mia);

        var queued = Assert.Single(await QueuedAsync(host));
        Assert.Equal("You have a new notification", (string?)queued["content"]!["title"]);
        Assert.Equal("/calendar?view=day", (string?)queued["content"]!["url"]);
        Assert.All( // push and email
            await host.QueryAsync(db => db.Set<Job>().Select(j => j.Payload).ToListAsync(Ct)),
            payload => Assert.DoesNotContain("For mia", payload, StringComparison.Ordinal));
        Assert.Equal("For mia", await host.QueryAsync(db => db.Notifications.Select(n => n.Title).SingleAsync(Ct)));
    }

    [Fact]
    public async Task The_oldest_browser_makes_room_and_invalid_ones_are_refused()
    {
        await using var host = await ApiTestHost.StartAsync(postgres, Configure);
        var (_, client) = await PersonAsync(host, "mia");
        for (var i = 0; i <= PushSubscriptionService.MaxPerUser; i++)
        {
            await SubscribeAsync(client, $"https://push.example.test/{i}");
        }

        var endpoints = await host.QueryAsync(db => db.PushSubscriptions.Select(s => s.Endpoint).ToListAsync(Ct));
        Assert.Equal(PushSubscriptionService.MaxPerUser, endpoints.Count);
        Assert.DoesNotContain("https://push.example.test/0", endpoints);

        using var browser = new Browser();
        foreach (var body in new[]
        {
            new { endpoint = "http://push.example.test/x", p256dh = browser.P256dh, auth = browser.Auth },
            new { endpoint = "https://push.example.test/x", p256dh = Base64Url.EncodeToString(new byte[65]), auth = browser.Auth },
            new { endpoint = "https://push.example.test/x", p256dh = browser.P256dh, auth = "AAAA" },
            new { endpoint = "https://push.example.test/x", p256dh = browser.P256dh, auth = "%" },
        })
        {
            using var response = await client.SendJsonAsync(HttpMethod.Put, Subscriptions, body);
            await ProblemResponse.AssertProblemAsync(response, HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed);
        }
    }

    [Fact]
    public async Task The_browser_can_read_what_the_push_service_gets()
    {
        using var browser = new Browser();
        using var service = new PushService(HttpStatusCode.Created);

        Assert.True(await SendAsync(service, browser, "Grüße 🦁"));

        var (request, body) = service.Request!.Value;
        Assert.Equal("https://push.example.test/secret", request.RequestUri!.AbsoluteUri);
        Assert.Equal("3600", request.Headers.GetValues("TTL").Single());
        Assert.StartsWith("vapid t=", request.Headers.GetValues("Authorization").Single(), StringComparison.Ordinal);
        Assert.Equal("aes128gcm", request.Content!.Headers.ContentEncoding.Single());
        Assert.Equal("Grüße 🦁", browser.Decrypt(body));
    }

    [Fact]
    public async Task Gone_subscriptions_are_told_apart_from_errors()
    {
        using var browser = new Browser();
        foreach (var status in new[] { HttpStatusCode.NotFound, HttpStatusCode.Gone })
        {
            using var gone = new PushService(status);
            Assert.False(await SendAsync(gone, browser, "x"));
        }

        using var forbidden = new PushService(HttpStatusCode.Forbidden);
        Assert.True((await Assert.ThrowsAsync<WebPushException>(() => SendAsync(forbidden, browser, "x"))).IsPermanent);
        using var limited = new PushService(HttpStatusCode.TooManyRequests);
        Assert.False((await Assert.ThrowsAsync<WebPushException>(() => SendAsync(limited, browser, "x"))).IsPermanent);
    }

    /// <summary>The endpoint comes from the user: the worker must not call internal addresses.</summary>
    [Fact]
    public async Task An_internal_address_is_never_called_and_the_subscription_removed()
    {
        using var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var settings = new Dictionary<string, string?>();
        Configure(settings);
        await using var host = await JobTestHost.StartAsync(await postgres.CreateMigratedDatabaseAsync(), new MutableClock(), settings);
        using var browser = new Browser();
        var subscription = browser.Subscription($"https://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/");
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Users.Add(new AppUser { Id = subscription.UserId, Email = "mia@example.test", UserName = "mia@example.test", DisplayName = "Mia" });
            db.PushSubscriptions.Add(subscription);
            await db.SaveChangesAsync(Ct);
        }

        var job = await host.EnqueueAsync("push.send", new { subscriptionId = subscription.Id, content = new { title = "x", body = "y" }, ttlSeconds = 60 });
        Assert.True(await host.Runner.RunNextAsync("w", null, Ct));

        Assert.Null(await host.FindAsync(job)); // done
        await using var check = host.Services.CreateAsyncScope();
        Assert.Empty(await check.ServiceProvider.GetRequiredService<AppDbContext>().PushSubscriptions.ToListAsync(Ct));
        Assert.False(listener.Pending());
    }

    private void Configure(IDictionary<string, string?> settings)
    {
        settings["WebPush:VapidPublicKey"] = _vapid.Public;
        settings["WebPush:VapidPrivateKey"] = _vapid.Private;
    }

    private async Task<bool> SendAsync(PushService service, Browser browser, string text)
    {
        using var http = new HttpClient(service, disposeHandler: false);
        var client = new WebPushClient(
            http,
            Options.Create(new WebPushOptions { VapidPublicKey = _vapid.Public, VapidPrivateKey = _vapid.Private }),
            Options.Create(new AppOptions { PublicBaseUrl = "https://app.example.test" }),
            SystemClock.Instance);
        return await client.SendAsync(browser.Subscription("https://push.example.test/secret"), System.Text.Encoding.UTF8.GetBytes(text), Duration.FromHours(1), Ct);
    }

    private static async Task<(Guid Id, HttpClient Client)> PersonAsync(ApiTestHost host, string name)
    {
        var email = ApiTestHost.UniqueEmail(name);
        var id = await host.CreateUserAsync(email, displayName: name);
        return (id, await host.SignedInClientAsync(email));
    }

    private static async Task<Guid> SubscribeAsync(HttpClient client, string endpoint)
    {
        using var browser = new Browser();
        using var response = await client.SendJsonAsync(HttpMethod.Put, Subscriptions, new { endpoint, p256dh = browser.P256dh, auth = browser.Auth });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        return (Guid)(await response.JsonAsync())["id"]!;
    }

    private static async Task UnsubscribeAsync(HttpClient client, Guid id, HttpStatusCode expected = HttpStatusCode.NoContent)
    {
        using var response = await client.SendJsonAsync(HttpMethod.Delete, $"{Subscriptions}/{id}");
        Assert.Equal(expected, response.StatusCode);
    }

    private static Task NotifyAsync(ApiTestHost host, NotificationType type, params Guid[] users) => NotifyAsync(host, type, new BrandOptions(), users);

    private static async Task NotifyAsync(ApiTestHost host, NotificationType type, BrandOptions brand, params Guid[] users)
    {
        await using var scope = host.Api.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IUserNotifier>().QueueAsync(
            users,
            type,
            user => new EmailTemplate(brand, "For " + user.DisplayName, ["One", "Two"], new EmailAction("Open", new Uri("https://app.example.test/calendar?view=day"))),
            cancellationToken: Ct);
        await scope.ServiceProvider.GetRequiredService<IAppDbContext>().SaveChangesAsync(Ct);
    }

    private static async Task<List<JsonNode>> QueuedAsync(ApiTestHost host) =>
        [.. (await host.QueryAsync(db => db.Set<Job>().Where(j => j.Type == "push.send").OrderBy(j => j.Id).Select(j => j.Payload).ToListAsync(Ct))).Select(p => JsonNode.Parse(p)!)];

    private static (string Public, string Private) NewKeys()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var parameters = key.ExportParameters(includePrivateParameters: true);
        return (Base64Url.EncodeToString(Point(parameters.Q)), Base64Url.EncodeToString(parameters.D));
    }

    private static byte[] Point(ECPoint q) => [4, .. q.X!, .. q.Y!];

    private sealed class PushService(HttpStatusCode status) : HttpMessageHandler
    {
        public (HttpRequestMessage Message, byte[] Body)? Request { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Request = (request, await request.Content!.ReadAsByteArrayAsync(cancellationToken));
            return new HttpResponseMessage(status);
        }
    }

    /// <summary>The receiving side of RFC 8291.</summary>
    private sealed class Browser : IDisposable
    {
        private readonly ECDiffieHellman _key = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        private readonly byte[] _auth = RandomNumberGenerator.GetBytes(16);

        private byte[] PublicKey => Point(_key.ExportParameters(includePrivateParameters: false).Q);

        public string P256dh => Base64Url.EncodeToString(PublicKey);

        public string Auth => Base64Url.EncodeToString(_auth);

        public PushSubscription Subscription(string endpoint) => new() { UserId = Guid.CreateVersion7(), Endpoint = endpoint, P256dh = PublicKey, Auth = _auth };

        public string Decrypt(byte[] body)
        {
            var salt = body[..16];
            var senderKey = body[21..86];
            using var sender = ECDiffieHellman.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = senderKey[1..33], Y = senderKey[33..] } });
            var input = HKDF.DeriveKey(HashAlgorithmName.SHA256, _key.DeriveRawSecretAgreement(sender.PublicKey), 32, _auth, [.. "WebPush: info\0"u8, .. PublicKey, .. senderKey]);
            using var aes = new AesGcm(HKDF.DeriveKey(HashAlgorithmName.SHA256, input, 16, salt, "Content-Encoding: aes128gcm\0"u8.ToArray()), 16);
            var plain = new byte[body.Length - 86 - 16];
            aes.Decrypt(HKDF.DeriveKey(HashAlgorithmName.SHA256, input, 12, salt, "Content-Encoding: nonce\0"u8.ToArray()), body.AsSpan(86, plain.Length), body.AsSpan(86 + plain.Length), plain);
            Assert.Equal(2, plain[^1]);
            return System.Text.Encoding.UTF8.GetString(plain.AsSpan(0, plain.Length - 1));
        }

        public void Dispose() => _key.Dispose();
    }
}
