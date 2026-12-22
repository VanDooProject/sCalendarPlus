using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace SCalendarPlus.IntegrationTests.Notifications;

/// <summary>A local Bot API server (<c>Telegram:ApiBaseUrl</c>): records calls and answers like Telegram.</summary>
internal sealed class FakeTelegram : IAsyncDisposable
{
    public const string Token = "123456:AAtest_token-x";
    public const string BotUsername = "scal_test_bot";

    private readonly WebApplication _app;

    private FakeTelegram(WebApplication app) => _app = app;

    public ConcurrentQueue<(string Method, JsonObject Body)> Calls { get; } = new();

    /// <summary>Answers instead of the default success: (status, body) by method and request, null = default.</summary>
    public Func<string, JsonObject, (int Status, string Body)?> Respond { get; set; } = (_, _) => null;

    public string Url => _app.Urls.Single();

    public static async Task<FakeTelegram> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var app = builder.Build();
        var fake = new FakeTelegram(app);
        app.MapPost("/bot{token}/{method}", async (string token, string method, HttpRequest request) =>
        {
            var body = (await JsonNode.ParseAsync(request.Body))!.AsObject();
            if (token != Token)
            {
                return Results.Text("""{"ok":false,"error_code":401,"description":"Unauthorized"}""", "application/json", statusCode: 401);
            }

            fake.Calls.Enqueue((method, body));
            var (status, answer) = fake.Respond(method, body) ?? (200, method switch
            {
                "getMe" => JsonSerializer.Serialize(new { ok = true, result = new { id = 1, is_bot = true, username = BotUsername } }),
                "sendMessage" => """{"ok":true,"result":{"message_id":7}}""",
                _ => """{"ok":true,"result":true}""",
            });
            return Results.Text(answer, "application/json", statusCode: status);
        });
        await app.StartAsync();
        return fake;
    }

    public void Configure(IDictionary<string, string?> settings)
    {
        settings["Telegram:BotToken"] = Token;
        settings["Telegram:ApiBaseUrl"] = Url;
    }

    public IReadOnlyList<JsonObject> Sent => [.. Calls.Where(c => c.Method == "sendMessage").Select(c => c.Body)];

    public static string Error(int code, string description, object? parameters = null) =>
        JsonSerializer.Serialize(new { ok = false, error_code = code, description, parameters });

    public ValueTask DisposeAsync() => _app.DisposeAsync();
}
