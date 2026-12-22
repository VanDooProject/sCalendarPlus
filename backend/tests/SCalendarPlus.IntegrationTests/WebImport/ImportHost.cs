using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NodaTime;
using SCalendarPlus.Application;
using SCalendarPlus.Application.Email;
using SCalendarPlus.Application.Jobs;
using SCalendarPlus.Application.WebImport;
using SCalendarPlus.Infrastructure.Email;
using SCalendarPlus.Infrastructure.Jobs;
using SCalendarPlus.Infrastructure.Persistence;
using SCalendarPlus.IntegrationTests.Auth;
using SCalendarPlus.IntegrationTests.Groups;
using SCalendarPlus.IntegrationTests.Infrastructure;

namespace SCalendarPlus.IntegrationTests.WebImport;

/// <summary>The api with the worker's import handler, a scripted web page and a scripted language model.</summary>
internal sealed class ImportHost : IAsyncDisposable
{
    public const string PageUrl = "https://club.example/events";

    private readonly List<HttpClient> _clients = [];

    public ApiTestHost Api { get; private init; } = null!;

    public MutableClock Clock { get; private init; } = null!;

    public FakeWeb Web { get; private init; } = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<ImportHost> StartAsync(PostgresFixture postgres, Action<Dictionary<string, string?>>? configure = null)
    {
        var (clock, web) = (new MutableClock(), new FakeWeb());
        var api = await ApiTestHost.StartAsync(postgres, configure, s => s
            .AddJobHandlers()
            .AddSingleton<IEmailSender, DiscardingEmailSender>() // mails stay queued: only import jobs run
            .AddSingleton<IClock>(clock)
            .AddSingleton<IWebPageFetcher>(web)
            .AddSingleton<ILlmExtractor>(web));
        return new ImportHost { Api = api, Clock = clock, Web = web };
    }

    public async Task<Person> PersonAsync(string name)
    {
        var email = ApiTestHost.UniqueEmail(name);
        var id = await Api.CreateUserAsync(email, displayName: name);
        var client = await Api.SignedInClientAsync(email);
        _clients.Add(client);
        return new Person(id, email, client);
    }

    /// <summary>Runs the due <c>import.run</c> jobs like the worker would.</summary>
    public async Task RunDueAsync()
    {
        var now = Clock.GetCurrentInstant();
        var jobs = await Api.QueryAsync(db => db.Set<Job>().Where(j => j.Type == "import.run" && j.RunAt <= now).ToListAsync(Ct));
        foreach (var job in jobs)
        {
            await using var scope = Api.Api.Services.CreateAsyncScope();
            // Not from GetServices: the api host lacks what other handlers of the worker need.
            await ActivatorUtilities.CreateInstance<ImportRunJobHandler>(scope.ServiceProvider)
                .HandleAsync(new JobContext(job.Id, job.Type, 1, 1, job.Payload), Ct);
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().Set<Job>().Where(j => j.Id == job.Id).ExecuteDeleteAsync(Ct);
        }
    }

    /// <summary>Lets a week pass and runs what is due.</summary>
    public async Task NextRunAsync()
    {
        Clock.Advance(Duration.FromDays(7));
        await RunDueAsync();
    }

    public async ValueTask DisposeAsync()
    {
        _clients.ForEach(c => c.Dispose());
        await Api.DisposeAsync();
    }

    public sealed record Person(Guid Id, string Email, HttpClient Client)
    {
        public object AsApprover(bool notify = true) => new { principal = new { type = "user", id = Id }, notify };

        public async Task<JsonNode> CreateImportAsync(Guid calendarId, object? approvers = null, string approval = "always", string? hints = null, HttpStatusCode expected = HttpStatusCode.Created)
        {
            using var response = await Client.SendJsonAsync(HttpMethod.Post, $"/api/v1/calendars/{calendarId}/web-imports", new { url = PageUrl, name = "Club page", approvers, approval, hints, termsAccepted = true });
            Assert.True(response.StatusCode == expected, await response.Content.ReadAsStringAsync(Ct));
            return await response.JsonAsync();
        }

        public async Task<IReadOnlyList<JsonNode>> ApprovalsAsync()
        {
            using var response = await Client.GetAsync(new Uri("/api/v1/approvals", UriKind.Relative), Ct);
            Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
            var items = (await response.JsonAsync())["items"]!.AsArray().Select(i => i!).ToList();
            using var count = await Client.GetAsync(new Uri("/api/v1/approvals/count", UriKind.Relative), Ct);
            Assert.Equal(items.Count, (int)(await count.JsonAsync())["count"]!);
            return items;
        }

        /// <returns>The error per entry; null = decided.</returns>
        public async Task<IReadOnlyList<string?>> DecideAsync(string decision, params IEnumerable<JsonNode> approvals)
        {
            using var response = await Client.SendJsonAsync(HttpMethod.Post, "/api/v1/approvals/decisions", new { ids = approvals.Select(a => (Guid)a["id"]!), decision });
            Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
            return [.. (await response.JsonAsync())["results"]!.AsArray().Select(r => (string?)r!["error"])];
        }

        public async Task<JsonNode> ImportAsync(Guid calendarId)
        {
            using var response = await Client.GetAsync(new Uri($"/api/v1/calendars/{calendarId}/web-imports", UriKind.Relative), Ct);
            return Assert.Single((await response.JsonAsync())["items"]!.AsArray())!;
        }
    }

    /// <summary>The web page (its content changes with every run) and the model that reads it.</summary>
    internal sealed class FakeWeb : IWebPageFetcher, ILlmExtractor
    {
        private int _version;

        public List<ExtractedEvent> Events { get; set; } = [];

        public string? Failure { get; set; }

        public bool Unchanged { get; set; }

        /// <summary>What happens elsewhere while the page is read.</summary>
        public Func<Task>? DuringFetch { get; set; }

        public ExtractionRequest? LastRequest { get; private set; }

        public async Task<WebPage> FetchAsync(Uri url, string? etag, Instant? lastModified, CancellationToken cancellationToken = default)
        {
            await (DuringFetch?.Invoke() ?? Task.CompletedTask);
            return Failure is not null
                ? throw new ImportFailedException(Failure, "scripted")
                : new WebPage(Unchanged ? null : $"<p>Version {++_version}</p>", url, null, null);
        }

        public Task<ExtractionResult> ExtractAsync(ExtractionRequest request, CancellationToken cancellationToken = default)
        {
            LastRequest = request;
            return Task.FromResult(new ExtractionResult([.. Events], false, "fake", 10, 5));
        }
    }
}
