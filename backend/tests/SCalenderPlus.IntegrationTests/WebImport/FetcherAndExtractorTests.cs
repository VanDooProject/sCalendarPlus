using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using NodaTime;
using SCalenderPlus.Application.WebImport;
using SCalenderPlus.Infrastructure.WebImport;

namespace SCalenderPlus.IntegrationTests.WebImport;

/// <summary>Page fetcher and model providers against a scripted HTTP handler. No Docker.</summary>
public sealed class FetcherAndExtractorTests
{
    private static readonly Uri _page = new("https://club.example/events");
    private static readonly ExtractionRequest _request = new("Cup on 9 January", _page, "Europe/Berlin", new LocalDate(2027, 1, 4), null);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Fetches_a_page_and_asks_for_changes_only()
    {
        var web = new StubHandler(r => r.RequestUri!.AbsolutePath == "/robots.txt" ? new(HttpStatusCode.NotFound)
            : r.Headers.IfNoneMatch.Count > 0 ? new(HttpStatusCode.NotModified)
            : Html("<p>Grüße</p>", etag: "\"v1\""));
        using var fetcher = Fetcher(web);

        var first = await fetcher.FetchAsync(_page, null, null, Ct);
        var second = await fetcher.FetchAsync(_page, first.ETag, first.LastModified, Ct);

        Assert.Equal(("<p>Grüße</p>", "\"v1\""), (first.Content, first.ETag));
        Assert.Null(second.Content);
        Assert.Equal(["/robots.txt", "/events", "/events"], web.Requests.Select(r => r.AbsolutePath)); // robots.txt is cached
        Assert.All(web.UserAgents, agent => Assert.Equal("sCalenderPlusBot/1.0", agent));
    }

    [Theory]
    [InlineData("text/html", "<meta charset=\"windows-1252\">")]
    [InlineData("text/html; charset=ISO-8859-1", "")]
    public async Task Reads_legacy_encodings(string contentType, string head)
    {
        using var fetcher = Fetcher(new StubHandler(_ => Content(Encoding.Latin1.GetBytes(head + "Grüße"), contentType)), robots: false);

        Assert.Equal(head + "Grüße", (await fetcher.FetchAsync(_page, null, null, Ct)).Content);
    }

    [Fact]
    public async Task Every_redirect_is_checked_like_the_first_address()
    {
        foreach (var target in new[] { "http://club.example:8080/", "ftp://club.example/", "https://user@club.example/", "https://sub.blocked.example/" })
        {
            using var fetcher = Fetcher(new StubHandler(r => r.RequestUri == _page ? Redirect(target) : Html("internal")), robots: false);
            await AssertFailsAsync(fetcher, ImportRunErrors.AddressNotAllowed);
        }

        using var loop = Fetcher(new StubHandler(_ => Redirect("/events")), robots: false);
        await AssertFailsAsync(loop, ImportRunErrors.HttpError);

        using var fine = Fetcher(new StubHandler(r => r.RequestUri == _page ? Redirect("/new") : Html("moved")), robots: false);
        Assert.Equal(new Uri("https://club.example/new"), (await fine.FetchAsync(_page, null, null, Ct)).FinalUrl);
    }

    [Fact]
    public async Task Failures_have_codes()
    {
        await FailsAsync(ImportRunErrors.HttpError, _ => new(HttpStatusCode.Forbidden));
        await FailsAsync(ImportRunErrors.UnsupportedContent, _ => Content([1, 2], "image/png"));
        await FailsAsync(ImportRunErrors.IsCalendarFile, _ => Content("BEGIN:VCALENDAR"u8.ToArray(), "text/calendar"));
        await FailsAsync(ImportRunErrors.IsCalendarFile, _ => Content("BEGIN:VCALENDAR"u8.ToArray(), "text/plain"));
        await FailsAsync(ImportRunErrors.TooLarge, _ => Content(new byte[WebPageFetcher.MaxPageBytes + 1], "text/html"));
        await FailsAsync(ImportRunErrors.Unreachable, _ => throw new HttpRequestException("no route"));

        using var refused = Fetcher(new StubHandler(r => r.RequestUri!.AbsolutePath == "/robots.txt" ? Content("User-agent: scalenderplusbot\nDisallow: /events"u8.ToArray(), "text/plain") : Html("no")));
        await AssertFailsAsync(refused, ImportRunErrors.BlockedByRobots);
        using var down = Fetcher(new StubHandler(r => r.RequestUri!.AbsolutePath == "/robots.txt" ? new(HttpStatusCode.ServiceUnavailable) : Html("no")));
        await AssertFailsAsync(down, ImportRunErrors.HttpError);

        static async Task FailsAsync(string code, Func<HttpRequestMessage, HttpResponseMessage> respond)
        {
            using var fetcher = Fetcher(new StubHandler(respond), robots: false);
            await AssertFailsAsync(fetcher, code);
        }
    }

    [Fact]
    public async Task The_real_handler_refuses_internal_addresses()
    {
        using var fetcher = new WebPageFetcher(Options.Create(new ImportOptions()), SystemClock.Instance);

        await AssertFailsAsync(fetcher, ImportRunErrors.AddressNotAllowed, new Uri("http://localhost/"));
        await AssertFailsAsync(fetcher, ImportRunErrors.AddressNotAllowed, new Uri("http://169.254.169.254/latest/meta-data"));
    }

    [Fact]
    public async Task Anthropic_request_and_answer()
    {
        var api = new StubHandler(_ => Json(AnthropicAnswer("end_turn", """{"events":[{"title":"Cup","start":"2027-01-09","end":null,"allDay":true,"timeZone":null,"location":null,"description":null,"url":null,"status":"confirmed","externalId":null,"confidence":0.9}],"hasMoreEvents":false}""")));
        using var http = new HttpClient(api);
        using var extractor = new AnthropicExtractor(Options.Create(new LlmOptions { Provider = LlmProvider.Anthropic, ApiKey = "test-key" }), http);

        var result = await extractor.ExtractAsync(_request, Ct);

        Assert.Equal("Cup", Assert.Single(result.Events).Title);
        Assert.Equal((LlmOptions.DefaultAnthropicModel, 115L, 20L), (result.Model, result.TokensIn, result.TokensOut));
        var body = JsonNode.Parse(Assert.Single(api.Bodies))!;
        Assert.Equal(LlmOptions.DefaultAnthropicModel, (string?)body["model"]);
        Assert.Equal("json_schema", (string?)body["output_config"]!["format"]!["type"]);
        Assert.Equal("ephemeral", (string?)body["system"]![0]!["cache_control"]!["type"]);
        Assert.Contains("Cup on 9 January", body["messages"]![0]!["content"]!.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("refusal")]
    [InlineData("max_tokens")]
    [InlineData("schema_enforcement_failed")]
    public async Task Anthropic_answers_that_stopped_early_fail_the_run(string stopReason)
    {
        using var http = new HttpClient(new StubHandler(_ => Json(AnthropicAnswer(stopReason, """{"events":[],"hasMoreEvents":false}"""))));
        using var extractor = new AnthropicExtractor(Options.Create(new LlmOptions { Provider = LlmProvider.Anthropic, ApiKey = "test-key" }), http);

        Assert.Equal(ImportRunErrors.LlmFailed, (await Assert.ThrowsAsync<ImportFailedException>(() => extractor.ExtractAsync(_request, Ct))).Code);
    }

    [Fact]
    public async Task Anthropic_errors_fail_the_run()
    {
        using var http = new HttpClient(new StubHandler(_ => new(HttpStatusCode.Unauthorized) { Content = new StringContent("""{"type":"error","error":{"type":"authentication_error","message":"invalid x-api-key"}}""", Encoding.UTF8, "application/json") }));
        using var extractor = new AnthropicExtractor(Options.Create(new LlmOptions { Provider = LlmProvider.Anthropic, ApiKey = "test-key" }), http);

        Assert.Equal(ImportRunErrors.LlmFailed, (await Assert.ThrowsAsync<ImportFailedException>(() => extractor.ExtractAsync(_request, Ct))).Code);
    }

    [Fact]
    public async Task OpenAi_compatible_request_and_answer()
    {
        var finish = "stop";
        var api = new StubHandler(_ => Json(new JsonObject
        {
            ["choices"] = new JsonArray(new JsonObject { ["finish_reason"] = finish, ["message"] = new JsonObject { ["role"] = "assistant", ["content"] = """{"events":[],"hasMoreEvents":true}""" } }),
            ["usage"] = new JsonObject { ["prompt_tokens"] = 100, ["completion_tokens"] = 20 },
        }));
        using var extractor = new OpenAiCompatibleExtractor(Options.Create(new LlmOptions { Provider = LlmProvider.OpenAiCompatible, BaseUrl = "http://ollama:11434/v1", Model = "qwen3" }), api);

        var result = await extractor.ExtractAsync(_request, Ct);

        Assert.Equal((0, true, "qwen3", 100L, 20L), (result.Events.Count, result.HasMoreEvents, result.Model, result.TokensIn, result.TokensOut));
        Assert.Equal(new Uri("http://ollama:11434/v1/chat/completions"), Assert.Single(api.Requests));
        Assert.True((bool)JsonNode.Parse(api.Bodies[0])!["response_format"]!["json_schema"]!["strict"]!);

        finish = "length";
        Assert.Equal(ImportRunErrors.LlmFailed, (await Assert.ThrowsAsync<ImportFailedException>(() => extractor.ExtractAsync(_request, Ct))).Code);
    }

    private static async Task AssertFailsAsync(WebPageFetcher fetcher, string code, Uri? url = null) =>
        Assert.Equal(code, (await Assert.ThrowsAsync<ImportFailedException>(() => fetcher.FetchAsync(url ?? _page, null, null, Ct))).Code);

    private static WebPageFetcher Fetcher(StubHandler handler, bool robots = true)
    {
        if (!robots)
        {
            var respond = handler.Respond;
            handler.Respond = r => r.RequestUri!.AbsolutePath == "/robots.txt" ? new(HttpStatusCode.NotFound) : respond(r);
        }

        return new WebPageFetcher(Options.Create(new ImportOptions { BlockedDomains = "blocked.example, other.example" }), SystemClock.Instance, handler);
    }

    private static JsonObject AnthropicAnswer(string stopReason, string text) => new()
    {
        ["id"] = "msg_1",
        ["type"] = "message",
        ["role"] = "assistant",
        ["model"] = LlmOptions.DefaultAnthropicModel,
        ["content"] = new JsonArray(
            new JsonObject { ["type"] = "thinking", ["thinking"] = string.Empty, ["signature"] = "s" },
            new JsonObject { ["type"] = "text", ["text"] = text }),
        ["stop_reason"] = stopReason,
        ["stop_sequence"] = null,
        ["usage"] = new JsonObject { ["input_tokens"] = 100, ["cache_read_input_tokens"] = 10, ["cache_creation_input_tokens"] = 5, ["output_tokens"] = 20 },
    };

    private static HttpResponseMessage Json(JsonNode body) => new(HttpStatusCode.OK) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Html(string html, string? etag = null)
    {
        var response = Content(Encoding.UTF8.GetBytes(html), "text/html; charset=utf-8");
        response.Headers.ETag = etag is null ? null : EntityTagHeaderValue.Parse(etag);
        return response;
    }

    private static HttpResponseMessage Content(byte[] body, string contentType)
    {
        var content = new ByteArrayContent(body);
        content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    private static HttpResponseMessage Redirect(string location)
    {
        var response = new HttpResponseMessage(HttpStatusCode.Found);
        response.Headers.Location = new Uri(location, UriKind.RelativeOrAbsolute);
        return response;
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public Func<HttpRequestMessage, HttpResponseMessage> Respond { get; set; } = respond;

        public List<Uri> Requests { get; } = [];

        public List<string> Bodies { get; } = [];

        public List<string> UserAgents { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            UserAgents.Add(request.Headers.UserAgent.ToString());
            if (request.Content is not null)
            {
                Bodies.Add(await request.Content.ReadAsStringAsync(cancellationToken));
            }

            return Respond(request);
        }
    }
}
