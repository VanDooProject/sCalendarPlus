using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NodaTime;
using SCalendarPlus.Application.Configuration;
using SCalendarPlus.Application.Email;
using SCalendarPlus.Application.Errors;
using SCalendarPlus.Application.Notifications;
using SCalendarPlus.Application.Persistence;
using SCalendarPlus.Application.Telegram;
using SCalendarPlus.Core.Notifications;
using SCalendarPlus.Infrastructure.Jobs;
using SCalendarPlus.IntegrationTests.Auth;
using SCalendarPlus.IntegrationTests.Groups;
using SCalendarPlus.IntegrationTests.Infrastructure;
using SCalendarPlus.IntegrationTests.Problems;

namespace SCalendarPlus.IntegrationTests.Notifications;

/// <summary>Linking a chat through settings API and webhook, the per-type settings, and what gets queued.</summary>
[Trait(PostgresFixture.Category, PostgresFixture.Docker)]
public sealed class TelegramApiTests(PostgresFixture postgres) : IAsyncLifetime
{
    private const string Settings = "/api/v1/me/notifications";
    private const string Link = "/api/v1/me/telegram/link";
    private const string Webhook = "/api/v1/telegram/webhook";

    private readonly MutableClock _clock = new();
    private FakeTelegram _telegram = null!;
    private ApiTestHost _host = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _telegram = await FakeTelegram.StartAsync();
        _host = await ApiTestHost.StartAsync(postgres, _telegram.Configure, services => services.AddSingleton<IClock>(_clock));
    }

    public async ValueTask DisposeAsync()
    {
        await _host.DisposeAsync();
        await _telegram.DisposeAsync();
    }

    [Fact]
    public async Task Opening_the_link_connects_the_chat_once_and_stop_disconnects_it()
    {
        var (id, client) = await PersonAsync("Mia <3");
        var (before, etag) = await GetSettingsAsync(client);
        Assert.True((bool)before["telegram"]!["available"]!);
        Assert.False((bool)before["telegram"]!["linked"]!);

        var (code, link) = await CreateLinkAsync(client);
        Assert.Equal($"https://t.me/{FakeTelegram.BotUsername}?start={code}", (string?)link["url"]);
        Assert.Equal($"https://t.me/{FakeTelegram.BotUsername}?startgroup={code}", (string?)link["groupUrl"]);
        Assert.Matches("^[A-Za-z0-9_-]{1,64}$", code); // Telegram's limits of a start parameter

        var reply = await SendToBotAsync(4711, $"/start {code}");
        Assert.Equal("sendMessage", (string?)reply!["method"]);
        Assert.Equal(4711, (long)reply["chat_id"]!);
        Assert.Equal("HTML", (string?)reply["parse_mode"]);
        Assert.Contains("Linked to the sCalendarPlus account of <b>Mia &lt;3</b>", (string?)reply["text"], StringComparison.Ordinal);

        var (linked, sameEtag) = await GetSettingsAsync(client);
        Assert.True((bool)linked["telegram"]!["linked"]!);
        Assert.Equal("@mia_tg", (string?)linked["telegram"]!["chatName"]);
        Assert.Equal(etag, sameEtag); // linking must not make a change of the types stale

        // One-time: somebody else who sees the link later gets nothing.
        Assert.Contains("invalid or expired", (string?)(await SendToBotAsync(666, $"/start {code}"))!["text"], StringComparison.Ordinal);
        Assert.Equal(4711, await ChatOfAsync(id));

        Assert.Contains("Unlinked", (string?)(await SendToBotAsync(4711, "/stop@scal_test_bot"))!["text"], StringComparison.Ordinal);
        Assert.Null(await ChatOfAsync(id));
        Assert.Equal(["user.telegram_linked", "user.telegram_unlinked"], (await _host.AuditEventsAsync(id)).Select(e => e.Action).Where(a => a.Contains("telegram", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Codes_expire_and_a_new_one_replaces_the_old()
    {
        var (id, client) = await PersonAsync("mia");
        var (replaced, _) = await CreateLinkAsync(client);
        var (code, _) = await CreateLinkAsync(client);

        await SendToBotAsync(1, $"/start {replaced}");
        Assert.Null(await ChatOfAsync(id));

        _clock.Advance(TelegramLink.CodeLifetime + Duration.FromSeconds(1));
        await SendToBotAsync(1, $"/start {code}");
        Assert.Null(await ChatOfAsync(id));
    }

    [Fact]
    public async Task Unlinking_in_the_app_also_voids_a_pending_code_and_keeps_the_types()
    {
        var (id, client) = await PersonAsync("mia");
        await LinkAsync(client, 5);
        await SetModeAsync(client, "silent");
        var (code, _) = await CreateLinkAsync(client);

        using var unlinked = await client.SendJsonAsync(HttpMethod.Delete, Link);
        Assert.Equal(HttpStatusCode.NoContent, unlinked.StatusCode);
        await SendToBotAsync(6, $"/start {code}");

        Assert.Null(await ChatOfAsync(id));
        Assert.Equal("silent", (string?)(await GetSettingsAsync(client)).Body["types"]![0]!["telegram"]);
    }

    [Fact]
    public async Task Webhook_needs_the_secret_and_ignores_other_messages()
    {
        using var wrong = await PostUpdateAsync(new { message = new { chat = new { id = 1 }, text = "/start" } }, "wrong");
        await ProblemResponse.AssertProblemAsync(wrong, HttpStatusCode.Unauthorized, ErrorCodes.Unauthenticated);

        Assert.Null(await SendToBotAsync(1, "hello"));
        using var other = await PostUpdateAsync(new { update_id = 1, edited_message = new { } }, Secret);
        Assert.Equal(HttpStatusCode.OK, other.StatusCode);
        Assert.Contains("Einstellungen", (string?)(await SendToBotAsync(1, "/start", "de-AT"))!["text"], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Types_change_with_if_match_and_known_values_only()
    {
        var (_, client) = await PersonAsync("mia");
        var (_, etag) = await GetSettingsAsync(client);
        object Body(string type, string mode) => new { types = new[] { new { type, telegram = mode } } };

        using var missing = await client.SendJsonAsync(HttpMethod.Patch, Settings, Body("group_invite", "off"));
        await ProblemResponse.AssertProblemAsync(missing, HttpStatusCode.PreconditionRequired, ErrorCodes.PreconditionRequired);
        foreach (var body in new[] { Body("nope", "off"), Body("group_invite", "loud") })
        {
            using var invalid = await client.SendJsonAsync(HttpMethod.Patch, Settings, body, etag);
            await ProblemResponse.AssertProblemAsync(invalid, HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed);
        }

        using var changed = await client.SendJsonAsync(HttpMethod.Patch, Settings, Body("group_invite", "off"), etag);
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        using var stale = await client.SendJsonAsync(HttpMethod.Patch, Settings, Body("group_invite", "on"), etag);
        await ProblemResponse.AssertProblemAsync(stale, HttpStatusCode.PreconditionFailed, ErrorCodes.PreconditionFailed);
        Assert.Equal("off", (string?)(await GetSettingsAsync(client)).Body["types"]![0]!["telegram"]);
    }

    [Fact]
    public async Task Test_message_needs_a_chat_and_is_queued_once()
    {
        var (_, client) = await PersonAsync("mia");
        using var refused = await client.SendJsonAsync(HttpMethod.Post, "/api/v1/me/telegram/test");
        await ProblemResponse.AssertProblemAsync(refused, HttpStatusCode.Conflict, ErrorCodes.Conflict);

        await LinkAsync(client, 5);
        for (var i = 0; i < 2; i++)
        {
            using var accepted = await client.SendJsonAsync(HttpMethod.Post, "/api/v1/me/telegram/test");
            Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        }

        Assert.Single(await QueuedAsync());
    }

    [Fact]
    public async Task Email_invite_also_goes_to_the_invited_accounts_chat_unless_turned_off()
    {
        var (_, owner) = await PersonAsync("olga");
        var groupId = await owner.CreateGroupAsync("FC Lions");
        var bob = ApiTestHost.UniqueEmail("bob");
        var bobId = await _host.CreateUserAsync(bob, displayName: "bob");
        using var bobClient = await _host.SignedInClientAsync(bob);
        await LinkAsync(bobClient, 5);

        async Task InviteAsync()
        {
            using var created = await owner.SendJsonAsync(HttpMethod.Post, $"/api/v1/groups/{groupId}/invites", new { email = bob, role = "member" });
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        }

        await SetModeAsync(bobClient, "silent");
        await InviteAsync();
        var message = Assert.Single(await QueuedAsync());
        Assert.Equal(bobId, (Guid)message["userId"]!);
        Assert.True((bool)message["silent"]!);
        Assert.Contains("olga invites you to join as a member.", (string?)message["html"], StringComparison.Ordinal);
        Assert.Contains("https://app.example.test/invite?token=", (string?)message["html"], StringComparison.Ordinal);

        await SetModeAsync(bobClient, "off");
        await InviteAsync();
        Assert.Single(await QueuedAsync());
        Assert.Equal(2, (await _host.EmailsToAsync(bob)).Count); // email does not depend on the Telegram setting
    }

    [Fact]
    public async Task Notifier_reaches_each_channel_and_a_shared_group_chat_once()
    {
        var (mia, miaClient) = await PersonAsync("mia");
        var (max, maxClient) = await PersonAsync("max");
        var unverifiedEmail = ApiTestHost.UniqueEmail("una");
        var una = await _host.CreateUserAsync(unverifiedEmail, emailConfirmed: false, displayName: "una");
        await LinkAsync(miaClient, -100);
        await LinkAsync(maxClient, -100);
        await SetModeAsync(miaClient, "silent", "event_reminder");

        await using (var scope = _host.Api.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<IUserNotifier>().QueueAsync(
                [mia, max, una, max],
                NotificationType.EventReminder,
                user => new EmailTemplate(new BrandOptions(), "For " + user.DisplayName, ["Text"]),
                cancellationToken: Ct);
            Assert.Empty(await QueuedAsync()); // nothing before the unit of work is saved
            await scope.ServiceProvider.GetRequiredService<IAppDbContext>().SaveChangesAsync(Ct);
        }

        var message = Assert.Single(await QueuedAsync());
        Assert.Equal(max, (Guid)message["userId"]!); // with sound wins
        Assert.Empty(await _host.EmailsToAsync(unverifiedEmail));
        Assert.Equal(2, await _host.QueryAsync(db => db.Set<Job>().CountAsync(j => j.Type == "email.send", Ct)));
        Assert.Equal([mia, max, una], await _host.QueryAsync(db => db.Notifications.OrderBy(n => n.UserId).Select(n => n.UserId).ToListAsync(Ct)));
    }

    [Fact]
    public async Task Bot_replies_use_the_configured_product_name_encoded()
    {
        await using var host = await ApiTestHost.StartAsync(postgres, settings =>
        {
            _telegram.Configure(settings);
            settings["Brand:ProductName"] = "Us & Them";
        });
        using var client = host.CreateClient(csrfHeader: false);
        client.DefaultRequestHeaders.Add("X-Telegram-Bot-Api-Secret-Token", Secret);

        using var response = await client.SendJsonAsync(HttpMethod.Post, Webhook, new { message = new { chat = new { id = 1 }, text = "/start" } });

        var text = (string?)(await response.Content.ReadFromJsonAsync<JsonObject>(Ct))!["text"];
        Assert.Contains("This is the bot of Us &amp; Them.", text, StringComparison.Ordinal);
        Assert.DoesNotContain("sCalendarPlus", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_a_bot_nothing_is_available()
    {
        await using var host = await ApiTestHost.StartAsync(postgres);
        var email = ApiTestHost.UniqueEmail();
        await host.CreateUserAsync(email);
        using var client = await host.SignedInClientAsync(email);

        Assert.False((bool)(await GetSettingsAsync(client)).Body["telegram"]!["available"]!);
        using var link = await client.SendJsonAsync(HttpMethod.Post, Link);
        await ProblemResponse.AssertProblemAsync(link, HttpStatusCode.Conflict, ErrorCodes.Conflict);
        using var webhook = await client.SendJsonAsync(HttpMethod.Post, Webhook, new { });
        await ProblemResponse.AssertProblemAsync(webhook, HttpStatusCode.NotFound, ErrorCodes.NotFound);
    }

    [Fact]
    public async Task Telegram_outage_is_503_when_creating_a_link()
    {
        var (_, client) = await PersonAsync("mia");
        _telegram.Respond = (_, _) => (502, "<html>bad gateway</html>");

        using var link = await client.SendJsonAsync(HttpMethod.Post, Link);

        await ProblemResponse.AssertProblemAsync(link, HttpStatusCode.ServiceUnavailable, ErrorCodes.ServiceUnavailable);
    }

    private static string Secret => new TelegramOptions { BotToken = FakeTelegram.Token }.WebhookSecret();

    private async Task<(Guid Id, HttpClient Client)> PersonAsync(string name)
    {
        var email = ApiTestHost.UniqueEmail();
        var id = await _host.CreateUserAsync(email, displayName: name);
        return (id, await _host.SignedInClientAsync(email));
    }

    private static async Task<(JsonNode Body, string ETag)> GetSettingsAsync(HttpClient client)
    {
        using var response = await client.SendJsonAsync(HttpMethod.Get, Settings);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.JsonAsync(), response.Headers.ETag!.ToString());
    }

    private static async Task SetModeAsync(HttpClient client, string mode, string type = "group_invite")
    {
        using var response = await client.SendJsonAsync(HttpMethod.Patch, Settings, new { types = new[] { new { type, telegram = mode } } }, "*");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task<(string Code, JsonNode Body)> CreateLinkAsync(HttpClient client)
    {
        using var response = await client.SendJsonAsync(HttpMethod.Post, Link);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.JsonAsync();
        return (((string)body["command"]!)["/start ".Length..], body);
    }

    private async Task LinkAsync(HttpClient client, long chatId) =>
        await SendToBotAsync(chatId, $"/start@{FakeTelegram.BotUsername} {(await CreateLinkAsync(client)).Code}");

    /// <summary>A chat message as Telegram posts it (no CSRF header, no session); returns the reply, if any.</summary>
    private async Task<JsonNode?> SendToBotAsync(long chatId, string text, string language = "en")
    {
        using var response = await PostUpdateAsync(
            new { update_id = 1, message = new { message_id = 1, chat = new { id = chatId, type = "private", username = "mia_tg" }, from = new { id = 9, language_code = language }, text } },
            Secret);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(Ct);
        return body.Length == 0 ? null : JsonNode.Parse(body);
    }

    private async Task<HttpResponseMessage> PostUpdateAsync(object update, string secret)
    {
        using var client = _host.CreateClient(csrfHeader: false);
        client.DefaultRequestHeaders.Add("X-Telegram-Bot-Api-Secret-Token", secret);
        return await client.SendJsonAsync(HttpMethod.Post, Webhook, update);
    }

    private Task<long?> ChatOfAsync(Guid userId) =>
        _host.QueryAsync(db => db.TelegramLinks.Where(l => l.UserId == userId).Select(l => l.ChatId).SingleOrDefaultAsync(Ct));

    private Task<List<JsonNode>> QueuedAsync() => _host.QueryAsync(async db =>
        (await db.Set<Job>().AsNoTracking().Where(j => j.Type == "telegram.send").Select(j => j.Payload).ToListAsync(Ct))
            .ConvertAll(p => JsonNode.Parse(p)!));
}
