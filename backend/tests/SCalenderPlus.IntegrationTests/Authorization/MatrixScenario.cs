using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing.Handlers;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NodaTime;
using NodaTime.Text;
using SCalenderPlus.Application.Accounts;
using SCalenderPlus.Application.Administration;
using SCalenderPlus.Application.Bookings;
using SCalenderPlus.Application.Branding;
using SCalenderPlus.Application.CalDav;
using SCalenderPlus.Application.Calendars;
using SCalenderPlus.Application.Events;
using SCalenderPlus.Application.Feeds;
using SCalenderPlus.Application.Groups;
using SCalenderPlus.Application.Persistence;
using SCalenderPlus.Application.Storage;
using SCalenderPlus.Application.Subscriptions;
using SCalenderPlus.Application.Webhooks;
using SCalenderPlus.Application.WebImport;
using SCalenderPlus.Core.Administration;
using SCalenderPlus.Core.Billing;
using SCalenderPlus.Core.Bookings;
using SCalenderPlus.Core.Branding;
using SCalenderPlus.Core.CalDav;
using SCalenderPlus.Core.Calendars;
using SCalenderPlus.Core.Entitlements;
using SCalenderPlus.Core.Events;
using SCalenderPlus.Core.Feeds;
using SCalenderPlus.Core.Groups;
using SCalenderPlus.Core.Notifications;
using SCalenderPlus.Core.Organizations;
using SCalenderPlus.Core.Permissions;
using SCalenderPlus.Core.Users;
using SCalenderPlus.Core.WebImport;
using SCalenderPlus.Infrastructure.Identity;
using SCalenderPlus.Infrastructure.Persistence;
using SCalenderPlus.IntegrationTests.Infrastructure;
using ApiProgram = SCalenderPlus.Api.Program;

namespace SCalenderPlus.IntegrationTests.Authorization;

/// <summary>
/// The seeded world the matrix runs in: one migrated database and api host per test class, plus named
/// resources (ids) created by <see cref="SeedAsync"/> that cases use as route values, and one signed-in session
/// (cookie jar) per actor. Seeding grows with the features: groups "lions" (one member per role), "doomed" (deleted
/// by a case) and "other" (another tenant's group), plus invite links of "lions".
/// </summary>
public sealed class MatrixScenario(PostgresFixture postgres) : IAsyncLifetime
{
    public const string Password = "matrix password 1";
    public static readonly Uri BaseAddress = new("https://localhost");

    private readonly Dictionary<string, string> _resources = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CookieContainer> _sessions = new(StringComparer.Ordinal);
    private HostFactory<ApiProgram>? _api;

    public HostFactory<ApiProgram> Api => _api ?? throw new InvalidOperationException("Scenario not initialized.");

    /// <summary>Id of a seeded resource, e.g. <c>Get("group:lions")</c>, or a seeded user's email (<c>Get("email:user")</c>).</summary>
    public string Get(string name) =>
        _resources.TryGetValue(name, out var id) ? id : throw new KeyNotFoundException($"Resource '{name}' was not seeded.");

    internal void Set(string name, string id) => _resources[name] = id;

    public HttpClient CreateAnonymousClient() => Api.CreateClient(new() { BaseAddress = BaseAddress, AllowAutoRedirect = false, HandleCookies = false });

    /// <summary>A client in the actor's seeded session; cookie updates (refreshed sessions) are kept for later cases.</summary>
    public HttpClient SessionClient(string actor) =>
        _sessions.TryGetValue(actor, out var cookies)
            ? Api.CreateDefaultClient(BaseAddress, new CookieContainerHandler(cookies))
            : throw new KeyNotFoundException($"No session seeded for actor '{actor}'.");

    /// <summary>A client with a brand-new session of the seeded user (for cases that end or replace their session).</summary>
    public async Task<HttpClient> NewSessionClientAsync(string actor)
    {
        var cookies = new CookieContainer();
        await SignInAsync(cookies, Get("email:" + actor));
        return Api.CreateDefaultClient(BaseAddress, new CookieContainerHandler(cookies));
    }

    /// <summary>A client of a 2FA user that passed the password step only (pending-login cookie, no session).</summary>
    public async Task<HttpClient> PendingSecondFactorClientAsync(string actor)
    {
        var cookies = new CookieContainer();
        await SignInAsync(cookies, Get("email:" + actor), completeSecondFactor: false);
        return Api.CreateDefaultClient(BaseAddress, new CookieContainerHandler(cookies));
    }

    /// <summary>The current authenticator code of a seeded user with an authenticator secret.</summary>
    public string CurrentTotp(string actor) => Totp.Compute(Get("totp:" + actor));

    public async ValueTask InitializeAsync()
    {
        _api = new HostFactory<ApiProgram>(TestSettings.For(await postgres.CreateMigratedDatabaseAsync(), autoMigrate: true), s => s.AddSingleton<IFileStorage, MemoryStorage>());
        using var _ = _api.CreateClient(); // start the host: migrations run before it serves
        await SeedAsync();
    }

    private async Task SeedAsync()
    {
        // "user" has an authenticator secret but 2FA off (the enable case turns it on).
        await SeedUserAsync(Actors.User.Name, emailConfirmed: true, twoFactor: TwoFactorSeed.SecretOnly);
        await SeedUserAsync(Actors.UnverifiedUser.Name, emailConfirmed: false);
        await SeedUserAsync(Actors.OtherUser.Name, emailConfirmed: true);
        await SeedUserAsync(Actors.FreshSession.Name, emailConfirmed: true, signIn: false);
        await SeedUserAsync(Actors.Leaver.Name, emailConfirmed: true);
        await SeedUserAsync(Actors.SessionOwner.Name, emailConfirmed: true, signIn: false);
        await SeedSessionAsync(Actors.SessionOwner.Name);
        await SeedPasskeyAsync(Actors.FreshSession.Name);
        await SeedUserAsync(Actors.GoogleUser.Name, emailConfirmed: true);
        await SeedExternalLoginAsync(Actors.GoogleUser.Name);
        await SeedUserAsync(Actors.TwoFactorUser.Name, emailConfirmed: true, twoFactor: TwoFactorSeed.Enabled);
        await SeedUserAsync(Actors.TwoFactorPending.Name, emailConfirmed: true, twoFactor: TwoFactorSeed.Enabled, signIn: false);

        // Admin console: the role is set on the server only, never through the api.
        await SeedUserAsync(Actors.InstanceAdmin.Name, emailConfirmed: true, twoFactor: TwoFactorSeed.Enabled);
        await SeedUserAsync(Actors.InstanceAdminWithoutTwoFactor.Name, emailConfirmed: true);
        await SeedUserAsync("suspendable", emailConfirmed: true, signIn: false);
        await using (var scope = Api.Services.CreateAsyncScope())
        {
            var admins = new[] { Actors.InstanceAdmin, Actors.InstanceAdminWithoutTwoFactor }.Select(a => Guid.Parse(Get("user:" + a.Name))).ToList();
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().Users
                .Where(u => admins.Contains(u.Id)).ExecuteUpdateAsync(set => set.SetProperty(u => u.IsAdmin, true));
        }
        await SeedApiTokenAsync("user", Actors.User.Name);

        // Groups (#34–#36).
        foreach (var actor in new[] { Actors.GroupOwner, Actors.GroupAdmin, Actors.GroupMember, Actors.GroupViewer, Actors.NonMember, Actors.OtherTenant })
        {
            await SeedUserAsync(actor.Name, emailConfirmed: true);
        }

        // Members without a session that membership cases change or remove (one per destructive case).
        foreach (var target in LionsTargets)
        {
            await SeedUserAsync(target.Name, emailConfirmed: true, signIn: false);
        }

        await SeedGroupAsync(
            "lions",
            [
                (Actors.GroupOwner.Name, GroupRole.Owner), (Actors.GroupAdmin.Name, GroupRole.Admin), (Actors.GroupMember.Name, GroupRole.Member), (Actors.GroupViewer.Name, GroupRole.Viewer),
                .. LionsTargets.Select(t => (t.Name, t.Role)),
            ]);
        await SeedGroupAsync("doomed", (Actors.GroupOwner.Name, GroupRole.Owner));
        await SeedInviteAsync("lions", "revocable");
        await SeedInviteAsync("lions", "acceptable");
        await SeedGroupAsync("other", (Actors.OtherTenant.Name, GroupRole.Owner));

        // Organizations: "acme" with an owner, an admin and a member, paying for the group "acme"; its owner also
        // bills "acme-new" (brought in by a case) and owns "doomed" (deleted by a case).
        await SeedGroupAsync("acme", (Actors.GroupOwner.Name, GroupRole.Owner));
        await SeedGroupAsync("acme-new", (Actors.GroupOwner.Name, GroupRole.Owner));
        await SeedOrganizationAsync("acme", "acme", (Actors.GroupOwner.Name, OrganizationRole.Owner), (Actors.GroupAdmin.Name, OrganizationRole.Admin), (Actors.GroupMember.Name, OrganizationRole.Member));
        await SeedOrganizationAsync("doomed", null, (Actors.GroupOwner.Name, OrganizationRole.Owner));

        // Calendars (#41, #42): "lions" (group calendar, default role defaults) with user grants for the editor and
        // free/busy actors; "lions-doomed" and "lions-transferred" (deleted and handed over by a case); "other" (another tenant's calendar).
        await SeedUserAsync(Actors.CalendarEditor.Name, emailConfirmed: true);
        await SeedUserAsync(Actors.CalendarFreeBusy.Name, emailConfirmed: true);
        await SeedUserAsync("grant-removed-by-admin", emailConfirmed: true, signIn: false);
        await SeedUserAsync("grant-removed-by-owner", emailConfirmed: true, signIn: false);
        await SeedCalendarAsync(
            "lions",
            "lions",
            (Actors.CalendarEditor.Name, CalendarLevel.Edit),
            (Actors.CalendarFreeBusy.Name, CalendarLevel.FreeBusy),
            ("grant-removed-by-admin", CalendarLevel.FreeBusy),
            ("grant-removed-by-owner", CalendarLevel.FreeBusy));
        await SeedCalendarAsync("lions-doomed", "lions");
        await SeedCalendarAsync("lions-transferred", "lions");
        await SeedCalendarAsync("lions-target", "lions"); // target of moves (#48): the member contributes there
        await SeedCalendarAsync("other", "other");

        // Events (#44): in "lions", created by the admin (the member reads it, the editor edits it); one per
        // successful delete case.
        foreach (var name in new[] { "lions", "lions-deleted-by-editor", "lions-deleted-by-admin", "lions-deleted-by-owner", "lions-overrides" })
        {
            await SeedEventAsync(name, "lions", Actors.GroupAdmin.Name);
        }

        // Overrides (#46): an event of the member (creator floor: manage on it).
        await SeedEventAsync("lions-by-member", "lions", Actors.GroupMember.Name);

        // Moves (#48): one event per successful move.
        await SeedEventAsync("lions-moved-by-admin", "lions", Actors.GroupAdmin.Name);
        await SeedEventAsync("lions-moved-by-owner", "lions", Actors.GroupAdmin.Name);

        // Occurrence edits (#51): weekly series of the admin from 2 Nov 2026 18:00 Berlin (occurrence 2: 9 Nov 17:00Z);
        // cancellations use distinct occurrences, every successful split its own series.
        foreach (var name in new[] { "lions-series", "lions-split-by-editor", "lions-split-by-admin", "lions-split-by-owner" })
        {
            await SeedEventAsync(name, "lions", Actors.GroupAdmin.Name, new EventRecurrenceInput("FREQ=WEEKLY;COUNT=10"));
        }

        // Imports from web pages: "lions" with one waiting entry, approved by the viewer besides the managers.
        await SeedWebImportAsync("lions");
        await SeedWebImportAsync("lions-doomed");

        // Booking pages: "lions" (admin and owner manage the calendar) with one appointment per successful cancel,
        // and one page per successful delete.
        await SeedBookingPageAsync("lions", "lions", Actors.GroupAdmin.Name, "kept", "cancelled-by-admin", "cancelled-by-owner", "cancelled-by-guest", "deleted-by-admin", "deleted-by-owner");
        await SeedBookingPageAsync("lions-deleted-by-admin", "lions", Actors.GroupAdmin.Name);
        await SeedBookingPageAsync("lions-deleted-by-owner", "lions", Actors.GroupAdmin.Name);

        // Registration for events: one linked event per successful unlink and cancelled date, one waiting guest per decision.
        await SeedRegistrationPageAsync();

        // Feeds (M4): feed links of "user" (one read by the anonymous feed case, one each for revoke and rotate) and
        // share links of "lions" (one read by the anonymous share-link feed case, one per successful revoke).
        foreach (var name in new[] { "user", "user-revoked", "user-rotated" })
        {
            await SeedFeedTokenAsync(name, Actors.User.Name);
        }

        await SeedAppPasswordAsync("user", Actors.User.Name);
        await SeedPushSubscriptionAsync("user", Actors.User.Name);
        await SeedCalDavConnectionAsync("user", Actors.User.Name);
        await SeedCalDavConnectionAsync("user-deleted", Actors.User.Name);
        await SeedCalDavConnectionAsync("user-link-deleted", Actors.User.Name);
        foreach (var name in new[] { "lions", "lions-revoked-by-admin", "lions-revoked-by-owner" })
        {
            await SeedShareLinkAsync(name, "lions");
        }

        // An abuse report about a link of its own.
        await SeedShareLinkAsync("reported", "lions");
        await using (var scope = Api.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<AbuseReportService>()
                .CreateAsync($"https://localhost/ical/v1/s/{Get("share-secret:reported")}.ics", AbuseReason.Spam, null, null);
            var report = await scope.ServiceProvider.GetRequiredService<IAppDbContext>().AbuseReports.SingleAsync();
            Set("abuse-report", report.Id.ToString());
        }

        foreach (var name in new[] { "lions", "lions-removed-by-admin", "lions-removed-by-owner" })
        {
            await SeedIcsSubscriptionAsync(name, "lions");
        }

        foreach (var name in new[] { "lions", "lions-removed" })
        {
            await SeedWebhookAsync(name, "lions");
        }

        await SeedShareLinkAsync("lions-website", "lions", embed: true);

        // Brands: one of "acme" (its admin and owner manage it), one per successful delete, and one of the user.
        await SeedBrandAsync("acme", Actors.GroupOwner.Name, "acme");
        await SeedBrandAsync("acme-deleted-by-admin", Actors.GroupOwner.Name, "acme");
        await SeedBrandAsync("acme-deleted-by-owner", Actors.GroupOwner.Name, "acme");
        await SeedBrandAsync("public", Actors.OtherUser.Name, organization: null);
        await SeedBrandAsync("user", Actors.User.Name, organization: null);
    }

    /// <summary>An import of the calendar "lions" with an entry that waits for approval; resources <c>web-import:{name}</c> and <c>approval:{name}</c>.</summary>
    private async Task SeedWebImportAsync(string name)
    {
        await using var scope = Api.Services.CreateAsyncScope();
        var viewer = Principal.User(Guid.Parse(Get("user:" + Actors.GroupViewer.Name)));
        var view = await scope.ServiceProvider.GetRequiredService<ImportSourceService>().CreateAsync(
            Guid.Parse(Get("user:" + Actors.GroupOwner.Name)),
            Guid.Parse(Get("calendar:lions")),
            new ImportSourceInput(Name: name, Url: "https://club.example/events", Approvers: [new ApproverInput(viewer, Notify: false)]),
            termsAccepted: true);
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        var now = SystemClock.Instance.GetCurrentInstant();
        var day = LocalDatePattern.Iso.Format(now.InUtc().Date.PlusDays(30));
        var content = new ImportedEvent("Cup", false, day + "T18:00:00", day + "T20:00:00", "Europe/Berlin", null, null, null, EventStatus.Confirmed);
        var candidate = new ImportCandidate
        {
            Id = Guid.CreateVersion7(),
            SourceId = view.Source.Id,
            Key = "cup",
            Proposed = content,
            Original = content,
            Fields = ImportFields.All,
            Confidence = 1,
            EndsAt = content.ToTimes()!.EndUtc,
            CreatedAt = now,
            UpdatedAt = now,
        };
        db.ImportCandidates.Add(candidate);
        await db.SaveChangesAsync();
        Set("web-import:" + name, view.Source.Id.ToString());
        Set("approval:" + name, candidate.Id.ToString());
    }

    /// <summary>A brand with a logo: resources <c>brand:{name}</c> and <c>brand-logo:{name}</c> (its hash).</summary>
    private async Task SeedBrandAsync(string name, string actor, string? organization)
    {
        await using var scope = Api.Services.CreateAsyncScope();
        var brands = scope.ServiceProvider.GetRequiredService<BrandService>();
        var actorId = Guid.Parse(Get("user:" + actor));
        var brand = await brands.CreateAsync(
            actorId,
            organization is null ? null : Guid.Parse(Get("org:" + organization)),
            new BrandSettings(name, Color: null, BrandTheme.System, TransparentBackground: false, ImprintUrl: null, ReplyTo: null));
        brand = await brands.SetLogoAsync(actorId, brand.Id, Branding.BrandTests.Png(1, 1));
        Set("brand:" + name, brand.Id.ToString());
        Set("brand-logo:" + name, brand.LogoHash!);
    }

    /// <summary>
    /// A booking page of a seeded calendar, open around the clock, with one appointment per name: resources
    /// <c>booking-page:{calendar}{suffix}</c>, <c>booking-slug:…</c>, <c>booking-slot:…</c> (a time that stays free),
    /// <c>booking:{name}</c>, <c>booking-token:{name}</c> and <c>booking-file:{name}</c>.
    /// </summary>
    private async Task SeedBookingPageAsync(string name, string calendar, string actor, params string[] bookings)
    {
        await using var scope = Api.Services.CreateAsyncScope();
        var page = (await scope.ServiceProvider.GetRequiredService<BookingPageService>().CreateAsync(
            Guid.Parse(Get("user:" + actor)),
            Guid.Parse(Get("calendar:" + calendar)),
            new BookingPageSettings(
                name,
                "Europe/Berlin",
                DurationMinutes: 60,
                new BookingHours(Enum.GetValues<IsoDayOfWeek>().Where(d => d != IsoDayOfWeek.None).ToDictionary(d => d, _ => (IReadOnlyList<MinuteRange>)[new MinuteRange(0, 1440)]), []),
                new BookingForm([new BookingField("plan", BookingFieldType.File, "Plan")])))).Page;
        Set("booking-page:" + name, page.Id.ToString());
        Set("booking-slug:" + name, page.Slug);

        var service = scope.ServiceProvider.GetRequiredService<BookingService>();
        var tomorrow = SystemClock.Instance.GetCurrentInstant().InZone(DateTimeZoneProviders.Tzdb["Europe/Berlin"]).Date.PlusDays(1);
        var slots = (await service.SlotsAsync(page.Slug, tomorrow, tomorrow)).Slots;
        for (var i = 0; i < bookings.Length; i++)
        {
            var upload = await service.UploadAsync(page.Slug, "plan", "plan.pdf", "%PDF-"u8.ToArray());
            var created = await service.BookAsync(page.Slug, new NewBooking(slots[i].Start, "Guest", new Dictionary<string, JsonElement> { ["plan"] = JsonSerializer.SerializeToElement(new[] { upload.Token }) }));
            Set("booking-file:" + bookings[i], created.View.Booking.Answers.Items[0].Files![0].Id.ToString());
            Set("booking:" + bookings[i], created.View.Booking.Id.ToString());
            Set("booking-token:" + bookings[i], created.Token);
        }

        Set("booking-slot:" + name, slots[^1].Start.ToString());
    }

    /// <summary>
    /// A page of "lions" for registrations with approval: resources <c>booking-page:registration</c>,
    /// <c>booking-slug:registration</c>, <c>event:registration-{name}</c> per linked event and <c>booking:registration-{name}</c>
    /// per waiting guest (all on the "kept" event).
    /// </summary>
    private async Task SeedRegistrationPageAsync()
    {
        await using var scope = Api.Services.CreateAsyncScope();
        var actor = Guid.Parse(Get("user:" + Actors.GroupAdmin.Name));
        var calendar = Guid.Parse(Get("calendar:lions"));
        var page = (await scope.ServiceProvider.GetRequiredService<BookingPageService>().CreateAsync(
            actor,
            calendar,
            new BookingPageSettings("Workshops", "Europe/Berlin", 60, new BookingHours(new Dictionary<IsoDayOfWeek, IReadOnlyList<MinuteRange>>(), []), new BookingForm([]), Kind: BookingPageKind.Event, RequiresApproval: true))).Page;
        Set("booking-page:registration", page.Id.ToString());
        Set("booking-slug:registration", page.Slug);

        var registrations = scope.ServiceProvider.GetRequiredService<RegistrationService>();
        var day = LocalDatePattern.Iso.Format(SystemClock.Instance.GetCurrentInstant().InUtc().Date.PlusDays(7));
        foreach (var name in new[] { "kept", "unlinked-by-admin", "unlinked-by-owner", "cancelled-by-admin", "cancelled-by-owner" })
        {
            var created = await scope.ServiceProvider.GetRequiredService<EventService>().CreateAsync(
                actor,
                new NewEvent(calendar, new EventTimeInput($"{day}T10:00:00", "Europe/Berlin"), new EventTimeInput($"{day}T12:00:00"), new EventDetails(Title: name)));
            await registrations.LinkAsync(actor, page.Id, created.View.Event.Id, null);
            Set("event:registration-" + name, created.View.Event.Id.ToString());
        }

        foreach (var name in new[] { "kept", "approved-by-admin", "approved-by-owner", "declined-by-admin", "declined-by-owner" })
        {
            var created = await registrations.RegisterAsync(page.Slug, Get("event:registration-kept"), new NewBooking(default, name, new Dictionary<string, JsonElement>()));
            Set("booking:registration-" + name, created.View.Booking.Id.ToString());
        }
    }

    /// <summary>An aggregate feed link of <paramref name="actor"/>: resources <c>feed-token:{name}</c> and <c>feed-secret:{name}</c>.</summary>
    private async Task SeedFeedTokenAsync(string name, string actor)
    {
        await using var scope = Api.Services.CreateAsyncScope();
        var issued = await scope.ServiceProvider.GetRequiredService<FeedTokenService>()
            .CreateAsync(Guid.Parse(Get("user:" + actor)), new NewFeedToken(FeedScope.Aggregate));
        Set("feed-token:" + name, issued.Token.Id.ToString());
        Set("feed-secret:" + name, issued.Secret);
    }

    /// <summary>An app password of <paramref name="actor"/>: resource <c>app-password:{name}</c>.</summary>
    private async Task SeedAppPasswordAsync(string name, string actor)
    {
        await using var scope = Api.Services.CreateAsyncScope();
        var issued = await scope.ServiceProvider.GetRequiredService<AppPasswordService>().CreateAsync(Guid.Parse(Get("user:" + actor)), "Phone");
        Set("app-password:" + name, issued.Password.Id.ToString());
    }

    /// <summary>A browser of <paramref name="actor"/>: resource <c>push-subscription:{name}</c>.</summary>
    private async Task SeedPushSubscriptionAsync(string name, string actor)
    {
        await using var scope = Api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var subscription = new PushSubscription { UserId = Guid.Parse(Get("user:" + actor)), Endpoint = "https://push.example.test/" + name };
        db.PushSubscriptions.Add(subscription);
        await db.SaveChangesAsync();
        Set("push-subscription:" + name, subscription.Id.ToString());
    }

    /// <summary>
    /// A connected account of <paramref name="actor"/> (on an address that is never reached) with a live-only link:
    /// resources <c>caldav-connection:{name}</c> and <c>caldav-link:{name}</c>.
    /// </summary>
    private async Task SeedCalDavConnectionAsync(string name, string actor)
    {
        await using var scope = Api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var connection = new CalDavConnection
        {
            Id = Guid.CreateVersion7(),
            UserId = Guid.Parse(Get("user:" + actor)),
            Name = name,
            ServerUrl = "https://127.0.0.1/",
            Username = "user",
            ProtectedPassword = scope.ServiceProvider.GetRequiredService<ICredentialProtector>().Protect("secret"),
        };
        connection.Links.Add(new CalDavLink { Id = Guid.CreateVersion7(), Url = "https://127.0.0.1/c/", Name = name, Mode = CalDavLinkMode.LiveOnly });
        db.CalDavConnections.Add(connection);
        await db.SaveChangesAsync();
        Set("caldav-connection:" + name, connection.Id.ToString());
        Set("caldav-link:" + name, connection.Links[0].Id.ToString());
    }

    /// <summary>A read share link of the calendar, created by the group admin: resources <c>share-link:{name}</c> and <c>share-secret:{name}</c>.</summary>
    private async Task SeedShareLinkAsync(string name, string calendar, bool embed = false)
    {
        await using var scope = Api.Services.CreateAsyncScope();
        var issued = await scope.ServiceProvider.GetRequiredService<ShareLinkService>()
            .CreateAsync(Guid.Parse(Get("user:" + Actors.GroupAdmin.Name)), Guid.Parse(Get("calendar:" + calendar)), CalendarLevel.Read, name, null, embed);
        Set("share-link:" + name, issued.Link.Id.ToString());
        Set("share-secret:" + name, issued.Secret);
    }

    /// <summary>A webhook of the group member on the calendar: resource <c>webhook:{name}</c>.</summary>
    private async Task SeedWebhookAsync(string name, string calendar)
    {
        await using var scope = Api.Services.CreateAsyncScope();
        var (view, _) = await scope.ServiceProvider.GetRequiredService<WebhookService>().CreateAsync(
            Guid.Parse(Get("user:" + Actors.GroupMember.Name)),
            new WebhookInput(name, "https://example.test/hook", [Guid.Parse(Get("calendar:" + calendar))], [Core.Webhooks.WebhookEventTypes.EventCreated], null));
        Set("webhook:" + name, view.Webhook.Id.ToString());
    }

    /// <summary>A subscription of the calendar, added by the group admin: resource <c>ics-subscription:{name}</c>.</summary>
    private async Task SeedIcsSubscriptionAsync(string name, string calendar)
    {
        await using var scope = Api.Services.CreateAsyncScope();
        var view = await scope.ServiceProvider.GetRequiredService<IcsSubscriptionService>()
            .CreateAsync(Guid.Parse(Get("user:" + Actors.GroupAdmin.Name)), Guid.Parse(Get("calendar:" + calendar)), $"https://example.test/{name}.ics", name, null);
        Set("ics-subscription:" + name, view.Subscription.Id.ToString());
    }

    /// <summary>An API token of <paramref name="actor"/>; resource <c>api-token:{name}</c>.</summary>
    private async Task SeedApiTokenAsync(string name, string actor)
    {
        await using var scope = Api.Services.CreateAsyncScope();
        var tokens = scope.ServiceProvider.GetRequiredService<ApiTokenService>();
        var created = await tokens.CreateAsync(Guid.Parse(Get("user:" + actor)), new NewApiToken(name, [ApiScopes.AccountRead], null));
        Set("api-token:" + name, created.Token.Id.ToString());
    }

    /// <summary>A timed event (a series with <paramref name="recurrence"/>) created by <paramref name="actor"/> through the use case; resource <c>event:{name}</c>.</summary>
    private async Task SeedEventAsync(string name, string calendar, string actor, EventRecurrenceInput? recurrence = null)
    {
        await using var scope = Api.Services.CreateAsyncScope();
        var events = scope.ServiceProvider.GetRequiredService<EventService>();
        var created = await events.CreateAsync(
            Guid.Parse(Get("user:" + actor)),
            new NewEvent(
                Guid.Parse(Get("calendar:" + calendar)),
                new EventTimeInput("2026-11-02T18:00:00", "Europe/Berlin"),
                new EventTimeInput("2026-11-02T20:00:00"),
                new EventDetails(Title: name),
                Recurrence: recurrence));
        Set("event:" + name, created.View.Event.Id.ToString());
    }

    /// <summary>A calendar owned by a seeded group with user grants; resource <c>calendar:{name}</c>.</summary>
    private async Task SeedCalendarAsync(string name, string group, params (string Actor, CalendarLevel Level)[] grants)
    {
        await using var scope = Api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        var now = SystemClock.Instance.GetCurrentInstant();
        var calendar = new Calendar
        {
            Id = Guid.CreateVersion7(),
            OwnerGroupId = Guid.Parse(Get("group:" + group)),
            Name = name,
            DefaultTimeZone = "Europe/Berlin",
            CreatedAt = now,
            UpdatedAt = now,
        };
        db.Calendars.Add(calendar);
        foreach (var (actor, level) in grants)
        {
            var grant = CalendarGrantEntry.For(calendar.Id, Principal.User(Guid.Parse(Get("user:" + actor))), level);
            grant.CreatedBy = Guid.Parse(Get("user:" + Actors.GroupOwner.Name));
            grant.CreatedAt = grant.UpdatedAt = now;
            db.CalendarGrants.Add(grant);
            Set($"grant:{name}:{actor}", grant.Id.ToString());
        }

        await db.SaveChangesAsync();
        Set("calendar:" + name, calendar.Id.ToString());
    }

    /// <summary>An invite link (role member) of the group, created by its owner: resources <c>invite:{name}</c> and <c>token:{name}</c>.</summary>
    private async Task SeedInviteAsync(string group, string name)
    {
        await using var scope = Api.Services.CreateAsyncScope();
        var invites = scope.ServiceProvider.GetRequiredService<GroupInviteService>();
        var created = await invites.CreateAsync(
            Guid.Parse(Get("user:" + Actors.GroupOwner.Name)),
            Guid.Parse(Get("group:" + group)),
            new NewInvite(Email: null, GroupRole.Member, MaxUses: GroupInvite.MaxLinkUses));
        Set("invite:" + name, created.Invite.Id.ToString());
        Set("token:" + name, System.Web.HttpUtility.ParseQueryString(created.Link!.Query)["token"]!);
    }

    /// <summary>Further members of "lions" (resource <c>user:{name}</c>): targets of role changes and removals.</summary>
    public static IReadOnlyList<(string Name, GroupRole Role)> LionsTargets { get; } =
    [
        ("lions-role-target", GroupRole.Member),
        ("lions-removed-by-owner", GroupRole.Member),
        ("lions-removed-by-admin", GroupRole.Viewer),
        ("lions-kept", GroupRole.Member),
        ("grant-target-admin", GroupRole.Viewer), // shares "lions" with the managers: selectable for grants
        ("grant-target-owner", GroupRole.Viewer),
    ];

    /// <summary>A group whose first member is its billing owner; resource <c>group:{name}</c>.</summary>
    private async Task SeedGroupAsync(string name, params (string Actor, GroupRole Role)[] members)
    {
        await using var scope = Api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        var now = SystemClock.Instance.GetCurrentInstant();
        var group = new Group
        {
            Id = Guid.CreateVersion7(),
            Name = name,
            OwnerUserId = Guid.Parse(Get("user:" + members[0].Actor)),
            CreatedAt = now,
            UpdatedAt = now,
        };
        db.Groups.Add(group);
        foreach (var (actor, role) in members)
        {
            db.GroupMembers.Add(new GroupMember { GroupId = group.Id, UserId = Guid.Parse(Get("user:" + actor)), Role = role, JoinedAt = now, UpdatedAt = now });
        }

        await db.SaveChangesAsync();
        Set("group:" + name, group.Id.ToString());
    }

    /// <summary>Another browser of the actor, without a client; resource <c>session:{actor}</c>.</summary>
    private async Task SeedSessionAsync(string actor)
    {
        await using var scope = Api.Services.CreateAsyncScope();
        var id = await scope.ServiceProvider.GetRequiredService<UserSessions>().StartAsync(Guid.Parse(Get("user:" + actor)), userAgent: null);
        Set("session:" + actor, id.ToString());
    }

    /// <summary>A passkey of the actor (no usable key pair); resource <c>passkey:{actor}</c>.</summary>
    private async Task SeedPasskeyAsync(string actor)
    {
        await using var scope = Api.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var credentialId = Guid.NewGuid().ToByteArray();
        var passkey = new UserPasskeyInfo(credentialId, [1], DateTimeOffset.UtcNow, 0, null, true, false, false, [1], [1]) { Name = actor };
        var added = await users.AddOrUpdatePasskeyAsync((await users.FindByIdAsync(Get("user:" + actor)))!, passkey);
        Assert.True(added.Succeeded);
        Set("passkey:" + actor, WebEncoders.Base64UrlEncode(credentialId));
    }

    /// <summary>A Google login linked to the actor.</summary>
    private async Task SeedExternalLoginAsync(string actor)
    {
        await using var scope = Api.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var login = new UserLoginInfo("google", Guid.NewGuid().ToString("N"), "actor@gmail.com");
        Assert.True((await users.AddLoginAsync((await users.FindByIdAsync(Get("user:" + actor)))!, login)).Succeeded);
    }

    /// <summary>An organization and the group it pays for; resource <c>org:{name}</c>.</summary>
    private async Task SeedOrganizationAsync(string name, string? group, params (string Actor, OrganizationRole Role)[] members)
    {
        await using var scope = Api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        var now = SystemClock.Instance.GetCurrentInstant();
        var organization = new Organization { Id = Guid.CreateVersion7(), Name = name, CreatedAt = now, UpdatedAt = now };
        db.Organizations.Add(organization);
        foreach (var (actor, role) in members)
        {
            db.OrganizationMembers.Add(new OrganizationMember { OrganizationId = organization.Id, UserId = Guid.Parse(Get("user:" + actor)), Role = role, JoinedAt = now });
        }

        if (group is not null)
        {
            var id = Guid.Parse(Get("group:" + group));
            (await db.Groups.SingleAsync(g => g.Id == id)).OrganizationId = organization.Id;
        }

        var grant = new PlanGrant { Id = Guid.CreateVersion7(), SubjectType = BillingSubjectType.Organization, SubjectId = organization.Id, Plan = Plan.Team, CreatedAt = now, RevokedAt = now };
        db.PlanGrants.Add(grant);
        await db.SaveChangesAsync();
        Set("plan-grant:" + name, grant.Id.ToString());
        Set("org:" + name, organization.Id.ToString());
    }

    private enum TwoFactorSeed
    {
        None,
        SecretOnly,
        Enabled,
    }

    private async Task SeedUserAsync(string actor, bool emailConfirmed, bool signIn = true, TwoFactorSeed twoFactor = TwoFactorSeed.None)
    {
        var email = $"{actor}@matrix.example.test";
        await using (var scope = Api.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
            var user = new AppUser
            {
                Id = Guid.CreateVersion7(),
                Email = email,
                UserName = email,
                DisplayName = actor,
                EmailConfirmed = emailConfirmed,
            };
            var result = await users.CreateAsync(user, Password);
            Assert.True(result.Succeeded, string.Join(", ", result.Errors.Select(e => e.Description)));
            Set("user:" + actor, user.Id.ToString());

            if (twoFactor != TwoFactorSeed.None)
            {
                await users.ResetAuthenticatorKeyAsync(user);
                Set("totp:" + actor, (await users.GetAuthenticatorKeyAsync(user))!);
                if (twoFactor == TwoFactorSeed.Enabled)
                {
                    await users.SetTwoFactorEnabledAsync(user, true);
                    await users.GenerateNewTwoFactorRecoveryCodesAsync(user, 10);
                }
            }
        }

        Set("email:" + actor, email);
        if (signIn)
        {
            var cookies = new CookieContainer();
            await SignInAsync(cookies, email);
            _sessions[actor] = cookies;
        }
    }

    private async Task SignInAsync(CookieContainer cookies, string email, bool completeSecondFactor = true)
    {
        using var client = Api.CreateDefaultClient(BaseAddress, new CookieContainerHandler(cookies));
        client.DefaultRequestHeaders.Add("X-Requested-With", "scal");
        using var response = await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password = Password });
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"Seeding: login of {email} failed with {(int)response.StatusCode}.");

        var body = await response.Content.ReadFromJsonAsync<JsonObject>();
        if (completeSecondFactor && (bool)body!["twoFactorRequired"]!)
        {
            var actor = email[..email.IndexOf('@', StringComparison.Ordinal)];
            using var second = await client.PostAsJsonAsync("/api/v1/auth/login/2fa", new { code = CurrentTotp(actor) });
            Assert.True(second.StatusCode == HttpStatusCode.OK, $"Seeding: second factor of {email} failed with {(int)second.StatusCode}.");
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_api is not null)
        {
            await _api.DisposeAsync();
        }
    }
}
