using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SCalenderPlus.Application.Persistence;
using SCalenderPlus.Application.Telegram;
using SCalenderPlus.Core.Notifications;
using SCalenderPlus.Infrastructure.Identity;
using SCalenderPlus.Infrastructure.Persistence;
using SCalenderPlus.IntegrationTests.Infrastructure;
using SCalenderPlus.IntegrationTests.Jobs;
using WorkerProgram = SCalenderPlus.Worker.Program;

namespace SCalenderPlus.IntegrationTests.Notifications;

/// <summary>The worker side: <c>telegram.send</c> jobs against a fake Bot API, and the webhook registration.</summary>
[Trait(PostgresFixture.Category, PostgresFixture.Docker)]
public sealed class TelegramDeliveryTests(PostgresFixture postgres) : IAsyncLifetime
{
    private readonly MutableClock _clock = new();
    private readonly Guid _userId = Guid.CreateVersion7();
    private FakeTelegram _telegram = null!;
    private JobTestHost _host = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _telegram = await FakeTelegram.StartAsync();
        var settings = new Dictionary<string, string?>();
        _telegram.Configure(settings);
        _host = await JobTestHost.StartAsync(await postgres.CreateMigratedDatabaseAsync(), _clock, settings);
        await using var scope = _host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Users.Add(new AppUser { Id = _userId, Email = "mia@example.test", UserName = "mia@example.test", DisplayName = "Mia" });
        db.TelegramLinks.Add(new TelegramLink { UserId = _userId, ChatId = 5, ChatName = "@mia" });
        await db.SaveChangesAsync(Ct);
    }

    public async ValueTask DisposeAsync()
    {
        await _host.DisposeAsync();
        await _telegram.DisposeAsync();
    }

    [Fact]
    public async Task Sends_html_and_never_traces_the_url_with_the_token()
    {
        var activities = new ConcurrentQueue<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "System.Net.Http",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activities.Enqueue,
        };
        ActivitySource.AddActivityListener(listener);

        var job = await RunAsync(silent: true);

        Assert.Null(await _host.FindAsync(job)); // done
        var sent = Assert.Single(_telegram.Sent);
        Assert.Equal(5, (long)sent["chat_id"]!);
        Assert.Equal("<b>Hi</b>", (string?)sent["text"]);
        Assert.Equal("HTML", (string?)sent["parse_mode"]);
        Assert.True((bool)sent["disable_notification"]!);
        Assert.DoesNotContain(activities, a => a.TagObjects.Any(t => t.Value?.ToString()?.Contains(FakeTelegram.Token, StringComparison.Ordinal) == true));
    }

    [Theory]
    [InlineData(403, "Forbidden: bot was blocked by the user")]
    [InlineData(400, "Bad Request: chat not found")]
    public async Task A_gone_chat_is_unlinked(int code, string description)
    {
        _telegram.Respond = (_, _) => (code, FakeTelegram.Error(code, description));

        var job = await RunAsync();

        Assert.Null(await _host.FindAsync(job));
        Assert.Null(await ChatAsync());
    }

    [Fact]
    public async Task A_group_that_became_a_supergroup_is_followed()
    {
        _telegram.Respond = (_, body) => (long)body["chat_id"]! == 5
            ? (400, FakeTelegram.Error(400, "Bad Request: group chat was upgraded to a supergroup chat", new { migrate_to_chat_id = -1007 }))
            : null;

        await RunAsync();

        Assert.Equal([5, -1007], _telegram.Sent.Select(m => (long)m["chat_id"]!));
        Assert.Equal(-1007, await ChatAsync());
    }

    [Fact]
    public async Task Rate_limits_are_retried_and_rejected_messages_are_not()
    {
        _telegram.Respond = (_, _) => (429, FakeTelegram.Error(429, "Too Many Requests", new { retry_after = 3 }));
        var limited = await _host.FindAsync(await RunAsync());
        Assert.NotNull(limited);
        Assert.Null(limited.DeadAt);

        _telegram.Respond = (_, _) => (400, FakeTelegram.Error(400, "Bad Request: can't parse entities"));
        var rejected = await _host.FindAsync(await RunAsync());
        Assert.NotNull(rejected!.DeadAt);
        Assert.Equal(5, await ChatAsync());
    }

    [Fact]
    public async Task Unlinked_meanwhile_sends_nothing()
    {
        await _host.ExecuteSqlAsync($"UPDATE telegram_links SET chat_id = NULL");

        Assert.Null(await _host.FindAsync(await RunAsync()));

        Assert.Empty(_telegram.Sent);
    }

    [Fact]
    public async Task Worker_registers_the_webhook_with_the_secret_on_start()
    {
        var settings = TestSettings.For(await postgres.CreateDatabaseAsync());
        _telegram.Configure(settings);
        await using var worker = new HostFactory<WorkerProgram>(settings);
        _ = worker.Services;

        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (_telegram.Calls.IsEmpty && DateTime.UtcNow < deadline)
        {
            await Task.Delay(50, Ct);
        }

        var (method, body) = Assert.Single(_telegram.Calls);
        Assert.Equal("setWebhook", method);
        Assert.Equal("https://app.example.test/api/v1/telegram/webhook", (string?)body["url"]);
        Assert.Equal(new TelegramOptions { BotToken = FakeTelegram.Token }.WebhookSecret(), (string?)body["secret_token"]);
        Assert.Equal("message", (string?)Assert.Single(body["allowed_updates"]!.AsArray()));
    }

    /// <summary>Queues a message to the user and runs it once.</summary>
    private async Task<Guid> RunAsync(bool silent = false)
    {
        var id = await _host.EnqueueAsync("telegram.send", new { userId = _userId, html = "<b>Hi</b>", silent });
        Assert.True(await _host.Runner.RunNextAsync("w", null, Ct));
        return id;
    }

    private async Task<long?> ChatAsync()
    {
        await using var scope = _host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IAppDbContext>().TelegramLinks.Where(l => l.UserId == _userId).Select(l => l.ChatId).SingleAsync(Ct);
    }
}
