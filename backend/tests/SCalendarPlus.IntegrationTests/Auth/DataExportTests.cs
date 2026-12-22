using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NodaTime;
using SCalendarPlus.Application.Accounts;
using SCalendarPlus.Application.Errors;
using SCalendarPlus.Application.Jobs;
using SCalendarPlus.Core.Billing;
using SCalendarPlus.Core.CalDav;
using SCalendarPlus.Core.Calendars;
using SCalendarPlus.Core.Entitlements;
using SCalendarPlus.Core.Events;
using SCalendarPlus.Core.Groups;
using SCalendarPlus.Core.Notifications;
using SCalendarPlus.Core.Organizations;
using SCalendarPlus.Core.Permissions;
using SCalendarPlus.Core.Users;
using SCalendarPlus.Core.Webhooks;
using SCalendarPlus.Core.WebImport;
using SCalendarPlus.IntegrationTests.Calendars;
using SCalendarPlus.IntegrationTests.Events;
using SCalendarPlus.IntegrationTests.Groups;
using SCalendarPlus.IntegrationTests.Infrastructure;
using SCalendarPlus.IntegrationTests.Jobs;
using SCalendarPlus.IntegrationTests.Problems;

namespace SCalendarPlus.IntegrationTests.Auth;

/// <summary>M7 "GDPR export": every own event and membership, no events of others below <c>read</c>, no secrets.</summary>
[Trait(PostgresFixture.Category, PostgresFixture.Docker)]
public sealed class DataExportTests(PostgresFixture postgres) : IAsyncLifetime
{
    private readonly List<HttpClient> _clients = [];
    private ApiTestHost _host = null!;
    private JobTestHost _worker = null!;
    private HttpClient _olga = null!;
    private HttpClient _mia = null!;
    private Guid _miaId;
    private Guid _olgaId;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _host = await ApiTestHost.StartAsync(postgres);
        var database = _host.Api.Services.GetRequiredService<IConfiguration>().GetConnectionString("Default")!;
        _worker = await JobTestHost.StartAsync(database, SystemClock.Instance);
        (_olgaId, _olga) = await PersonAsync("olga");
        (_miaId, _mia) = await PersonAsync("mia");
    }

    public async ValueTask DisposeAsync()
    {
        _clients.ForEach(c => c.Dispose());
        await _worker.DisposeAsync();
        await _host.DisposeAsync();
    }

    [Fact]
    public async Task The_export_holds_own_events_and_memberships_but_nothing_below_read()
    {
        var groupId = await _olga.CreateGroupAsync("FC Lions");
        await _host.AddMemberAsync(groupId, _miaId, GroupRole.Member);
        var personal = await _mia.CreateCalendarAsync("Mia / privat");
        var club = await _olga.CreateCalendarAsync("Club", groupId);
        var board = await _olga.CreateCalendarAsync("Board");
        var hidden = await _olga.CreateCalendarAsync("Secret calendar");
        await _host.GrantAsync(board, _miaId, CalendarLevel.FreeBusy);

        await _mia.CreateEventAsync(EventApi.Timed(personal, "Zahnärztin", "2019-03-01T08:00:00", "2019-03-01T09:00:00"));
        var training = await _mia.CreateEventIdAsync(EventApi.Timed(club, "Training"));
        await _mia.SetOverridesAsync(training, EventApi.Everyone("free_busy"));
        await _olga.CreateEventAsync(EventApi.AllDay(club, "Tournament"));
        var masked = await _olga.CreateEventIdAsync(EventApi.Timed(club, "Masked meeting"));
        await _olga.SetOverridesAsync(masked, EventApi.Everyone("free_busy"));
        await _olga.CreateEventAsync(EventApi.Timed(board, "Busy only"));
        await _olga.CreateEventAsync(EventApi.Timed(hidden, "Invisible"));
        var shared = await _olga.CreateEventIdAsync(EventApi.Timed(hidden, "Parents evening"));
        await _olga.SetOverridesAsync(shared, EventApi.User(_miaId, "read"));

        var files = await ExportAsync(_mia);

        var data = JsonNode.Parse(files["data.json"])!;
        Assert.Equal("mia", (string?)data["account"]!["displayName"]);
        var membership = Assert.Single(data["groups"]!.AsArray())!;
        Assert.Equal(groupId, (Guid)membership["id"]!);
        Assert.Equal("member", (string?)membership["role"]);
        Assert.Equal(["Parents evening", "Tournament", "Training", "Zahnärztin"], data["events"]!.AsArray().Select(e => (string)e!["title"]!).Order(StringComparer.Ordinal));
        var own = data["events"]!.AsArray().Single(e => (Guid)e!["id"]! == training)!;
        Assert.True((bool)own["createdByMe"]!);
        Assert.Equal("everyone", (string?)Assert.Single(own["permissions"]!.AsArray())!["principal"]);
        Assert.Empty(data["createdEventsWithoutAccess"]!.AsArray());
        Assert.Contains(data["activity"]!.AsArray(), a => (string?)a!["action"] == "event.created");
        Assert.Equal(["Mia / privat", "Club", "Board"], data["calendars"]!.AsArray().Select(c => (string)c!["name"]!));

        // One file per calendar with read access, one for "Shared with me", none for the busy-only calendar.
        Assert.Equal(
            [DataExportBuilder.FileName("Club", club), DataExportBuilder.FileName("Mia / privat", personal), "calendars/shared-with-me.ics", "data.json"],
            files.Keys.Order(StringComparer.Ordinal));
        Assert.StartsWith("calendars/Mia-privat-", DataExportBuilder.FileName("Mia / privat", personal), StringComparison.Ordinal);
        Assert.Contains("SUMMARY:Zahnärztin", files[DataExportBuilder.FileName("Mia / privat", personal)], StringComparison.Ordinal);
        Assert.Contains("SUMMARY:Parents evening", files["calendars/shared-with-me.ics"], StringComparison.Ordinal);

        // Nothing of the events below read, not even by id; no secrets.
        var everything = string.Concat(files.Values);
        foreach (var absent in new[] { "Masked meeting", masked.ToString(), "Busy only", "Invisible", "Secret calendar", "Hash", "SecurityStamp" })
        {
            Assert.DoesNotContain(absent, everything, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Sessions_are_exported_without_their_ids()
    {
        var session = await _host.QueryAsync(db => db.UserSessions.AsNoTracking().SingleAsync(s => s.UserId == _miaId, Ct));

        var json = (await ExportAsync(_mia))["data.json"];

        var exported = Assert.Single(JsonNode.Parse(json)!["sessions"]!.AsArray())!;
        Assert.Equal(session.CreatedAt.ToDateTimeOffset(), (DateTimeOffset)exported["createdAt"]!);
        Assert.DoesNotContain(session.Id.ToString(), json, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Passkeys_are_exported_by_name_without_their_keys()
    {
        var key = Enumerable.Repeat((byte)5, 32).ToArray();
        await _host.QueryAsync(async db =>
        {
            db.UserPasskeys.Add(new IdentityUserPasskey<Guid>
            {
                UserId = _miaId,
                CredentialId = key,
                Data = new IdentityPasskeyData { Name = "Laptop", PublicKey = key, CreatedAt = DateTimeOffset.UtcNow, AttestationObject = key, ClientDataJson = key },
            });
            return await db.SaveChangesAsync(Ct);
        });

        var json = (await ExportAsync(_mia))["data.json"];

        Assert.Equal("Laptop", (string?)Assert.Single(JsonNode.Parse(json)!["passkeys"]!.AsArray())!["name"]);
        Assert.DoesNotContain(Convert.ToBase64String(key).TrimEnd('='), json, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Linked_logins_are_exported_with_their_address_but_not_the_providers_id()
    {
        await _host.QueryAsync(async db =>
        {
            db.UserLogins.Add(new IdentityUserLogin<Guid> { UserId = _miaId, LoginProvider = "google", ProviderKey = "subject-4711", ProviderDisplayName = "mia@gmail.com" });
            return await db.SaveChangesAsync(Ct);
        });

        var json = (await ExportAsync(_mia))["data.json"];

        var login = Assert.Single(JsonNode.Parse(json)!["account"]!["signInProviders"]!.AsArray())!;
        Assert.Equal(("google", "mia@gmail.com"), ((string)login["provider"]!, (string)login["email"]!));
        Assert.DoesNotContain("subject-4711", json, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_telegram_link_is_exported_without_its_pending_code()
    {
        var code = new byte[32];
        Array.Fill(code, (byte)7);
        await _host.QueryAsync(async db =>
        {
            var link = new TelegramLink { UserId = _miaId, SilentTypes = ["example"] };
            link.Link(4711, "mia_chat", SystemClock.Instance.GetCurrentInstant());
            link.CodeHash = code;
            db.TelegramLinks.Add(link);
            return await db.SaveChangesAsync(Ct);
        });

        var json = (await ExportAsync(_mia))["data.json"];

        var telegram = JsonNode.Parse(json)!["telegram"]!;
        Assert.Equal((4711, "mia_chat"), ((long)telegram["chatId"]!, (string)telegram["chatName"]!));
        Assert.Equal("example", (string)Assert.Single(telegram["silentTypes"]!.AsArray())!);
        Assert.DoesNotContain(Convert.ToBase64String(code), json, StringComparison.Ordinal);
        Assert.Null(JsonNode.Parse((await ExportAsync(_olga))["data.json"])!["telegram"]);
    }

    [Fact]
    public async Task Invitations_and_reminders_are_exported_only_to_the_invited_user()
    {
        var calendar = await _olga.CreateCalendarAsync("Club");
        var party = await _olga.CreateEventIdAsync(EventApi.Timed(calendar, "Party"));
        await _host.QueryAsync(async db =>
        {
            var now = SystemClock.Instance.GetCurrentInstant();
            db.EventReminders.Add(new EventReminder { EventId = party, UserId = _miaId, MinutesBefore = 30 });
            db.EventAttendees.Add(new EventAttendee { EventId = party, UserId = _miaId, Status = AttendeeStatus.Accepted, InvitedBy = _miaId, InvitedAt = now, RespondedAt = now });
            return await db.SaveChangesAsync(Ct);
        });

        var data = JsonNode.Parse((await ExportAsync(_mia))["data.json"])!;
        var invitation = Assert.Single(data["eventInvitations"]!.AsArray())!;
        Assert.Equal((party, "accepted"), ((Guid)invitation["eventId"]!, (string)invitation["answer"]!));
        var reminder = Assert.Single(data["reminders"]!.AsArray())!;
        Assert.Equal((party, 30), ((Guid)reminder["eventId"]!, (int)reminder["minutesBefore"]!));
        var other = JsonNode.Parse((await ExportAsync(_olga))["data.json"])!;
        Assert.Empty(other["eventInvitations"]!.AsArray());
        Assert.Empty(other["reminders"]!.AsArray());
    }

    [Fact]
    public async Task Access_credentials_and_subscriptions_are_exported_without_their_secrets()
    {
        var calendar = await _mia.CreateCalendarAsync("Mia");
        var secret = Enumerable.Repeat((byte)9, 32).ToArray();
        var now = SystemClock.Instance.GetCurrentInstant();
        await _host.QueryAsync(async db =>
        {
            db.ApiTokens.Add(new ApiToken { Id = Guid.CreateVersion7(), UserId = _miaId, Name = "Backup script", Prefix = "scp_abcd", TokenHash = secret, Scopes = ["events:read"], CreatedAt = now });
            db.AppPasswords.Add(new AppPassword { Id = Guid.CreateVersion7(), UserId = _miaId, Name = "iPhone", SecretHash = secret, CreatedAt = now });
            db.EventFilters.Add(new EventFilter { UserId = _miaId, Categories = ["Sport"], UpdatedAt = now });
            db.IcsSubscriptions.Add(new IcsSubscription
            {
                Id = Guid.CreateVersion7(),
                CalendarId = calendar,
                CreatedBy = _miaId,
                Name = "Holidays",
                Url = "https://ics.example.org/private-address",
                IntervalMinutes = 1440,
                Enabled = true,
                NextRunAt = now,
                CreatedAt = now,
                UpdatedAt = now,
            });
            db.WebImportSources.Add(new WebImportSource
            {
                Id = Guid.CreateVersion7(),
                CalendarId = calendar,
                CreatedBy = _miaId,
                Name = "League",
                Url = "https://league.example.org/fixtures",
                TimeZone = "Europe/Berlin",
                IntervalHours = 168,
                TermsAcceptedAt = now,
                CreatedAt = now,
                UpdatedAt = now,
            });
            db.Webhooks.Add(new Webhook
            {
                Id = Guid.CreateVersion7(),
                OwnerId = _miaId,
                Name = "Club site",
                Url = "https://hooks.example.org/private-address",
                CalendarIds = [calendar],
                Events = ["event.created"],
                ProtectedSecret = "protected-value",
                CreatedAt = now,
                UpdatedAt = now,
            });
            var connection = new CalDavConnection
            {
                Id = Guid.CreateVersion7(),
                UserId = _miaId,
                Name = "Work",
                ServerUrl = "https://dav.example.org/",
                Username = "mia.work",
                ProtectedPassword = "protected-value",
                CreatedAt = now,
                UpdatedAt = now,
            };
            connection.Links.Add(new CalDavLink
            {
                Id = Guid.CreateVersion7(),
                ConnectionId = connection.Id,
                Url = "https://dav.example.org/cal/",
                Name = "Team",
                Mode = CalDavLinkMode.PullOnly,
                CalendarId = calendar,
                NextRunAt = now,
                CreatedAt = now,
                UpdatedAt = now,
            });
            db.CalDavConnections.Add(connection);
            return await db.SaveChangesAsync(Ct);
        });

        var json = (await ExportAsync(_mia))["data.json"];

        var data = JsonNode.Parse(json)!;
        Assert.Equal("Backup script", (string)Assert.Single(data["apiTokens"]!.AsArray())!["name"]!);
        Assert.Equal("iPhone", (string)Assert.Single(data["appPasswords"]!.AsArray())!["name"]!);
        Assert.Equal("ics.example.org", (string)Assert.Single(data["icsSubscriptions"]!.AsArray())!["host"]!);
        Assert.Equal("League", (string)Assert.Single(data["webImports"]!.AsArray())!["name"]!);
        Assert.Equal("hooks.example.org", (string)Assert.Single(data["webhooks"]!.AsArray())!["host"]!);
        Assert.Equal("Sport", (string)Assert.Single(data["categoryFilter"]!.AsArray())!);
        var account = Assert.Single(data["calDavAccounts"]!.AsArray())!;
        Assert.Equal("mia.work", (string)account["username"]!);
        Assert.Equal("pull_only", (string)Assert.Single(account["calendars"]!.AsArray())!["mode"]!);
        foreach (var absent in new[] { Convert.ToBase64String(secret), "private-address", "protected-value" })
        {
            Assert.DoesNotContain(absent, json, StringComparison.Ordinal);
        }

        var other = JsonNode.Parse((await ExportAsync(_olga))["data.json"])!;
        foreach (var section in new[] { "apiTokens", "appPasswords", "icsSubscriptions", "webhooks", "webImports", "categoryFilter", "calDavAccounts" })
        {
            Assert.Empty(other[section]!.AsArray());
        }
    }

    [Fact]
    public async Task Notifications_and_calendar_app_reminders_are_exported_only_with_a_readable_event()
    {
        var groupId = await _olga.CreateGroupAsync();
        await _host.AddMemberAsync(groupId, _miaId, GroupRole.Member);
        var club = await _olga.CreateCalendarAsync("Club", groupId);
        var open = await _olga.CreateEventIdAsync(EventApi.Timed(club, "Training"));
        var masked = await _olga.CreateEventIdAsync(EventApi.Timed(club, "Board meeting"));
        await _host.QueryAsync(async db =>
        {
            var now = SystemClock.Instance.GetCurrentInstant();
            db.NotificationPreferences.Add(new NotificationPreferences { UserId = _miaId, EmailOffTypes = ["event_reminder"], PushOffTypes = ["group_invite"], Digest = DigestFrequency.Weekly, UpdatedAt = now });
            db.Notifications.Add(new Notification { UserId = _miaId, Type = "event_reminder", EventId = open, Title = "Training soon", Link = "/invite-secret", CreatedAt = now });
            db.Notifications.Add(new Notification { UserId = _miaId, Type = "event_reminder", EventId = masked, Title = "Board meeting soon", CreatedAt = now });
            db.PushSubscriptions.Add(new PushSubscription { UserId = _miaId, Endpoint = "https://push.example.test/secret-address", CreatedAt = now });
            db.PushSubscriptions.Add(new PushSubscription { UserId = _olgaId, Endpoint = "https://other.example.test/x", CreatedAt = now });
            db.EventAlarms.Add(new EventAlarms { EventId = open, UserId = _miaId, Alarms = "DESCRIPTION:Training reminder", UpdatedAt = now });
            db.EventAlarms.Add(new EventAlarms { EventId = masked, UserId = _miaId, Alarms = "DESCRIPTION:Board meeting", UpdatedAt = now });
            return await db.SaveChangesAsync(Ct);
        });
        await _olga.SetOverridesAsync(masked, EventApi.Everyone("free_busy"));

        var files = await ExportAsync(_mia);

        var data = JsonNode.Parse(files["data.json"])!;
        Assert.Equal("Training soon", (string)Assert.Single(data["notifications"]!.AsArray())!["title"]!);
        Assert.Equal("event_reminder", (string)Assert.Single(data["emailNotifications"]!["offTypes"]!.AsArray())!);
        Assert.Equal("weekly", (string)data["emailNotifications"]!["digest"]!);
        Assert.Equal("group_invite", (string)Assert.Single(data["pushNotifications"]!["offTypes"]!.AsArray())!);
        Assert.Equal("push.example.test", (string)Assert.Single(data["pushNotifications"]!["devices"]!.AsArray())!["service"]!);
        Assert.DoesNotContain("secret-address", files["data.json"], StringComparison.Ordinal);
        Assert.DoesNotContain("invite-secret", files["data.json"], StringComparison.Ordinal);
        var ev = Assert.Single(data["events"]!.AsArray())!;
        Assert.Equal("DESCRIPTION:Training reminder", (string?)ev["myCalendarAppReminders"]);
        Assert.DoesNotContain("Board meeting", string.Concat(files.Values), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Booking_pages_are_exported_with_their_appointments_but_without_the_guests_links()
    {
        var calendar = await _mia.CreateCalendarAsync();
        var weekly = Enum.GetValues<DayOfWeek>().Select(day => new { day = day.ToString().ToLowerInvariant(), start = "08:00", end = "18:00" });
        using var created = await _mia.SendJsonAsync(HttpMethod.Post, "/api/v1/booking-pages", new
        {
            calendarId = calendar,
            title = "First call",
            timeZone = "UTC",
            durationMinutes = 60,
            weeklyHours = weekly,
            fields = new[] { new { key = "topic", type = "text", label = "Topic" } },
        });
        var slug = (string)(await created.JsonAsync())["slug"]!;
        using var guest = _host.CreateClient();
        var start = $"{SystemClock.Instance.GetCurrentInstant().InUtc().Date.PlusDays(7):uuuu-MM-dd}T10:00:00Z";
        using var booked = await guest.SendJsonAsync(HttpMethod.Post, $"/api/v1/public/booking-pages/{slug}/bookings", new { start, name = "Gina Guest", answers = new { topic = "Roof" } });
        Assert.Equal(HttpStatusCode.Created, booked.StatusCode);
        var token = (string)(await booked.JsonAsync())["token"]!;

        var json = (await ExportAsync(_mia))["data.json"];

        var page = Assert.Single(JsonNode.Parse(json)!["bookingPages"]!.AsArray())!;
        Assert.Equal("First call", (string?)page["title"]);
        Assert.Equal(90, (int)page["guestDataDays"]!);
        var booking = Assert.Single(page["bookings"]!.AsArray())!;
        Assert.Equal("Gina Guest", (string?)booking["name"]);
        Assert.Equal("Roof", (string?)Assert.Single(booking["answers"]!.AsArray())!["text"]);
        Assert.Equal("confirmed", (string?)booking["status"]);
        Assert.False((bool)booking["customer"]!);
        Assert.DoesNotContain(token, json, StringComparison.Ordinal);
        Assert.Empty(JsonNode.Parse((await ExportAsync(_olga))["data.json"])!["bookingPages"]!.AsArray());
    }

    [Fact]
    public async Task Events_created_in_a_calendar_that_was_lost_appear_without_content()
    {
        var groupId = await _olga.CreateGroupAsync();
        await _host.AddMemberAsync(groupId, _miaId, GroupRole.Member);
        var club = await _olga.CreateCalendarAsync("Club", groupId);
        var training = await _mia.CreateEventIdAsync(EventApi.Timed(club, "Training"));
        using var leave = await _mia.SendJsonAsync(HttpMethod.Delete, $"/api/v1/groups/{groupId}/members/{_miaId}", ifMatch: "*");
        Assert.Equal(HttpStatusCode.NoContent, leave.StatusCode);

        var files = await ExportAsync(_mia);

        var data = JsonNode.Parse(files["data.json"])!;
        Assert.Equal(training, (Guid)Assert.Single(data["createdEventsWithoutAccess"]!.AsArray())!["id"]!);
        Assert.Empty(data["events"]!.AsArray());
        Assert.DoesNotContain("Training", string.Concat(files.Values), StringComparison.Ordinal);
    }

    [Fact]
    public async Task One_export_at_a_time_and_only_the_owner_downloads_it()
    {
        Assert.Equal("none", (string?)(await StateAsync(_mia))["status"]);
        await AssertNoDownloadAsync(_mia);

        var first = await RequestAsync(_mia);
        Assert.Equal("pending", (string?)first["status"]);
        Assert.Equal((string?)first["requestedAt"], (string?)(await RequestAsync(_mia))["requestedAt"]); // the pending one
        await AssertNoDownloadAsync(_mia);
        await RunJobsAsync();
        Assert.Equal(1, await _host.QueryAsync(db => db.DataExports.CountAsync(Ct)));

        var ready = await StateAsync(_mia);
        Assert.Equal("ready", (string?)ready["status"]);
        Assert.True((long)ready["size"]! > 0);
        await AssertNoDownloadAsync(_olga);
        using var download = await _mia.GetAsync(new Uri("/api/v1/me/export/download", UriKind.Relative), Ct);
        Assert.Equal("application/zip", download.Content.Headers.ContentType!.MediaType);
        Assert.True(download.Headers.CacheControl!.NoStore);
        Assert.EndsWith(".zip", download.Content.Headers.ContentDisposition!.FileName, StringComparison.Ordinal);
        Assert.Contains("user.data_export_downloaded", (await _host.AuditEventsAsync(_miaId)).Select(a => a.Action));

        // A new request replaces the finished export.
        Assert.Equal("pending", (string?)(await RequestAsync(_mia))["status"]);
        await AssertNoDownloadAsync(_mia);
    }

    [Fact]
    public async Task The_last_failed_attempt_marks_the_export_as_failed()
    {
        await RequestAsync(_mia);
        await using var scope = _worker.Services.CreateAsyncScope();
        var builder = ActivatorUtilities.CreateInstance<DataExportBuilder>(scope.ServiceProvider, (IEnumerable<IDataExportSection>)[new BrokenSection()]);
        var handler = ActivatorUtilities.CreateInstance<BuildDataExportJobHandler>(scope.ServiceProvider, builder);
        var id = await _host.QueryAsync(db => db.DataExports.Select(e => e.Id).SingleAsync(Ct));
        JobContext Attempt(int attempt) => new(Guid.NewGuid(), handler.Type, attempt, 3, JsonSerializer.Serialize(new DataExportJob(id), JobContext.PayloadJson));

        await Assert.ThrowsAsync<InvalidOperationException>(() => handler.HandleAsync(Attempt(2), Ct));
        Assert.Equal("pending", (string?)(await StateAsync(_mia))["status"]);
        await Assert.ThrowsAsync<InvalidOperationException>(() => handler.HandleAsync(Attempt(3), Ct));
        Assert.Equal("failed", (string?)(await StateAsync(_mia))["status"]);

        await ExportAsync(_mia); // another try works
    }

    [Fact]
    public async Task The_export_holds_the_users_own_subscriptions_and_organizations()
    {
        await _host.QueryAsync(async db =>
        {
            foreach (var subject in new[] { _miaId, _olgaId })
            {
                db.Subscriptions.Add(new()
                {
                    Id = Guid.CreateVersion7(),
                    SubjectType = BillingSubjectType.User,
                    SubjectId = subject,
                    ProviderSubscriptionId = $"sub_{subject:N}",
                    Plan = Plan.Pro,
                    Interval = BillingInterval.Year,
                    Seats = 1,
                    Status = SubscriptionStatus.PastDue,
                    StartedAt = Instant.FromUtc(2026, 1, 1, 0, 0),
                    UpdatedAt = Instant.FromUtc(2026, 1, 1, 0, 0),
                });
            }

            var now = Instant.FromUtc(2026, 1, 1, 0, 0);
            var club = new Organization { Id = Guid.CreateVersion7(), Name = "Sports club", CreatedBy = _olgaId, CreatedAt = now, UpdatedAt = now };
            db.Organizations.Add(club);
            db.OrganizationMembers.Add(new() { OrganizationId = club.Id, UserId = _olgaId, Role = OrganizationRole.Owner, JoinedAt = now });
            db.OrganizationMembers.Add(new() { OrganizationId = club.Id, UserId = _miaId, Role = OrganizationRole.Admin, JoinedAt = now });
            db.Subscriptions.Add(new()
            {
                Id = Guid.CreateVersion7(),
                SubjectType = BillingSubjectType.Organization,
                SubjectId = club.Id,
                ProviderSubscriptionId = "sub_club",
                Plan = Plan.Team,
                Seats = 7,
                Status = SubscriptionStatus.Active,
                StartedAt = now,
                UpdatedAt = now,
            });
            db.Brands.Add(new() { Id = Guid.CreateVersion7(), OwnerUserId = _miaId, Name = "Studio Mia", CreatedBy = _miaId, CreatedAt = now, UpdatedAt = now });
            db.PlanGrants.Add(new() { Id = Guid.CreateVersion7(), SubjectType = BillingSubjectType.User, SubjectId = _miaId, Plan = Plan.Pro, Note = "Pays by invoice", CreatedAt = now });
            db.PlanGrants.Add(new() { Id = Guid.CreateVersion7(), SubjectType = BillingSubjectType.Organization, SubjectId = club.Id, Plan = Plan.Team, CreatedAt = now });
            return await db.SaveChangesAsync(Ct);
        });

        var files = await ExportAsync(_mia);

        Assert.Equal("pro", (string?)Assert.Single(JsonNode.Parse(files["data.json"])!["planGrants"]!.AsArray())!["plan"]);
        Assert.Equal("Studio Mia", (string?)Assert.Single(JsonNode.Parse(files["data.json"])!["brands"]!.AsArray())!["name"]);
        Assert.DoesNotContain("Pays by invoice", files["data.json"], StringComparison.Ordinal); // for the admins only
        var organization = Assert.Single(JsonNode.Parse(files["data.json"])!["organizations"]!.AsArray())!;
        Assert.Equal(("Sports club", "admin"), ((string?)organization["name"], (string?)organization["role"]));
        Assert.Empty(organization["subscriptions"]!.AsArray()); // for its owners only
        Assert.Empty(organization["planGrants"]!.AsArray());
        var owned = Assert.Single(JsonNode.Parse((await ExportAsync(_olga))["data.json"])!["organizations"]!.AsArray())!;
        Assert.Equal(("team", 7), ((string?)Assert.Single(owned["subscriptions"]!.AsArray())!["plan"], (int)owned["subscriptions"]![0]!["seats"]!));
        Assert.Equal("team", (string?)Assert.Single(owned["planGrants"]!.AsArray())!["plan"]);

        var subscription = Assert.Single(JsonNode.Parse(files["data.json"])!["subscriptions"]!.AsArray())!;
        Assert.Equal("pro", (string?)subscription["plan"]);
        Assert.Equal("year", (string?)subscription["interval"]);
        Assert.Equal("past_due", (string?)subscription["status"]);
    }

    [Fact]
    public async Task Expired_exports_are_hidden_and_deleted()
    {
        await ExportAsync(_mia);
        await _host.ExecuteSqlAsync($"UPDATE data_exports SET expires_at = now() - interval '1 minute'");

        Assert.Equal("none", (string?)(await StateAsync(_mia))["status"]);
        await AssertNoDownloadAsync(_mia);

        // The expiry job is due after the lifetime; it deletes the row.
        Assert.False(await _worker.Runner.RunNextAsync("test", null, Ct));
        await _host.ExecuteSqlAsync($"UPDATE jobs SET run_at = now() - interval '1 minute' WHERE type = 'data_export.expire'");
        await RunJobsAsync();
        Assert.Equal(0, await _host.QueryAsync(db => db.DataExports.CountAsync(Ct)));
    }

    private async Task<IReadOnlyDictionary<string, string>> ExportAsync(HttpClient client)
    {
        await RequestAsync(client);
        await RunJobsAsync();
        using var response = await client.GetAsync(new Uri("/api/v1/me/export/download", UriKind.Relative), Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        await using var body = await response.Content.ReadAsStreamAsync(Ct);
        using var zip = new ZipArchive(body, ZipArchiveMode.Read);
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in zip.Entries)
        {
            using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
            files.Add(entry.FullName, await reader.ReadToEndAsync(Ct));
        }

        return files;
    }

    private async Task RunJobsAsync()
    {
        while (await _worker.Runner.RunNextAsync("test", null, Ct))
        {
        }
    }

    private static async Task<JsonNode> RequestAsync(HttpClient client)
    {
        using var response = await client.PostAsync(new Uri("/api/v1/me/export", UriKind.Relative), null, Ct);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        return await response.JsonAsync();
    }

    private static async Task<JsonNode> StateAsync(HttpClient client)
    {
        using var response = await client.GetAsync(new Uri("/api/v1/me/export", UriKind.Relative), Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.JsonAsync();
    }

    private static async Task AssertNoDownloadAsync(HttpClient client)
    {
        using var response = await client.GetAsync(new Uri("/api/v1/me/export/download", UriKind.Relative), Ct);
        await ProblemResponse.AssertProblemAsync(response, HttpStatusCode.NotFound, ErrorCodes.NotFound);
    }

    private async Task<(Guid Id, HttpClient Client)> PersonAsync(string name)
    {
        var email = ApiTestHost.UniqueEmail(name);
        var id = await _host.CreateUserAsync(email, displayName: name);
        var client = await _host.SignedInClientAsync(email);
        _clients.Add(client);
        return (id, client);
    }

    private sealed class BrokenSection : IDataExportSection
    {
        public string Name => "broken";

        public Task<object?> BuildAsync(PrincipalContext user, CancellationToken cancellationToken) => throw new InvalidOperationException("Broken on purpose.");
    }
}
