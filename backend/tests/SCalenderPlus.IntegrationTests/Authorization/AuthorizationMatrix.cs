using System.Net;
using System.Net.Http.Json;

namespace SCalenderPlus.IntegrationTests.Authorization;

/// <summary>
/// The authorization matrix (workflow.md §6): every operation of the OpenAPI document is either listed in
/// <see cref="AnonymousOperations"/> with a reason, or has <see cref="Cases"/> — at least
/// "anonymous → 401", plus "cross-tenant → 404" when the path has parameters, plus one case per relevant
/// actor/level. <see cref="AuthorizationMatrixCoverageTests"/> fails for any operation without an entry, and
/// <see cref="AuthorizationMatrixTests"/> executes every case against the real api and PostgreSQL.
/// See README.md in this folder for how to add an endpoint.
/// </summary>
public static class AuthorizationMatrix
{
    public static IReadOnlyList<AnonymousOperation> AnonymousOperations { get; } =
    [
        Anonymous("GET", "/health/live", "Container liveness probe; status only."),
        Anonymous("GET", "/health/ready", "Container readiness probe; check names and statuses only."),

        // Auth (#28): the ways to get or recover a session. Answers never reveal whether an account exists.
        Anonymous("POST", "/api/v1/auth/register", "Sign-up.", _ => JsonContent.Create(new
        {
            email = $"new-{Guid.NewGuid():N}@matrix.example.test",
            password = MatrixScenario.Password,
            displayName = "New",
        })),
        Anonymous("POST", "/api/v1/auth/login", "Password login.", s => JsonContent.Create(new { email = s.Get("email:user"), password = MatrixScenario.Password })),
        Anonymous("POST", "/api/v1/auth/forgot-password", "Reset request by email (always 202).", s => JsonContent.Create(new { email = s.Get("email:user") })),
        Anonymous(
            "POST",
            "/api/v1/auth/confirm-email",
            "Opened from the emailed link in any browser; the token is the credential.",
            _ => JsonContent.Create(new { userId = Guid.CreateVersion7(), token = "invalid" }),
            HttpStatusCode.BadRequest),
        Anonymous(
            "POST",
            "/api/v1/auth/reset-password",
            "Opened from the emailed link; the token is the credential.",
            _ => JsonContent.Create(new { userId = Guid.CreateVersion7(), token = "invalid", newPassword = "new password 123" }),
            HttpStatusCode.BadRequest),

        Anonymous("POST", "/api/v1/auth/passkeys/options", "Passkey login challenge; the same for everyone."),
        Anonymous(
            "POST",
            "/api/v1/auth/passkeys/login",
            "Passkey login; the signed challenge is the credential.",
            _ => JsonContent.Create(new { credential = "invalid" }),
            HttpStatusCode.BadRequest),

        // Google/Microsoft login: the cookie from the provider's answer is the credential.
        Anonymous("GET", "/api/v1/auth/external/providers", "Which login buttons to show; the same for everyone."),
        Anonymous(
            "POST",
            "/api/v1/auth/external/complete",
            "Finishes a login at the provider.",
            _ => JsonContent.Create(new { }),
            HttpStatusCode.BadRequest),
        Anonymous(
            "POST",
            "/api/v1/auth/external/confirm",
            "Finishes a login at the provider with the emailed link.",
            _ => JsonContent.Create(new { token = "invalid" }),
            HttpStatusCode.BadRequest),

        // Group invites (#55): the invite page shows what a token leads to before signing in; the token is the
        // credential (group name, inviter name, role and expiry only; per-IP rate limit).
        Anonymous(
            "POST",
            "/api/v1/invites/preview",
            "Invite page before sign-in; the token is the credential and reveals only group name, inviter, role, expiry.",
            s => JsonContent.Create(new { token = s.Get("token:acceptable") })),

        // Booking (docs/architecture/booking.md): guests have no account; per-IP rate limits. A page is public by
        // design and shows free times only; an appointment needs the token of its link.
        Anonymous("GET", "/api/v1/public/booking-pages/{slug}", "Public booking page.") with { RouteValues = LionsBookingSlug },
        Anonymous("GET", "/api/v1/public/booking-pages/{slug}/slots", "Free times of a public booking page.") with { RouteValues = LionsBookingSlug, Query = _ => "from=2026-11-02&to=2026-11-08" },
        Anonymous("GET", "/api/v1/public/booking-pages/{slug}/dates", "Dates of a public registration page.") with { RouteValues = s => Route(s, "booking-slug:registration", "slug") },
        Anonymous(
            "POST",
            "/api/v1/public/booking-pages/{slug}/bookings",
            "Guests book without an account.",
            s => JsonContent.Create(new { start = s.Get("booking-slot:lions"), name = "Mia" })) with { RouteValues = LionsBookingSlug },
        Anonymous(
            "POST",
            "/api/v1/public/booking-pages/{slug}/files",
            "Guests upload files without an account; type, size and number are limited.",
            _ => new MultipartFormDataContent { { new StringContent("plan"), "field" }, { new ByteArrayContent("%PDF-"u8.ToArray()), "file", "plan.pdf" } }) with { RouteValues = LionsBookingSlug },
        Anonymous("POST", "/api/v1/public/bookings/lookup", "Appointment link; the token is the credential.", s => JsonContent.Create(new { token = s.Get("booking-token:kept") })),
        Anonymous("POST", "/api/v1/public/bookings/cancel", "Appointment link; the token is the credential.", s => JsonContent.Create(new { token = s.Get("booking-token:cancelled-by-guest") })),

        // iCal feeds (M4): calendar apps cannot sign in; the secret in the path is the credential (stored hashed,
        // rate limited per token, redacted from logs). The feed shows what the token's owner (or a share link's
        // anonymous holder) may see, per event through the permission engine.
        Anonymous(
            "GET",
            "/ical/v1/{token}.ics",
            "Personal iCal feed for calendar apps; the token in the URL is the credential.",
            routeValues: s => Route(s, "feed-secret:user", "token")),
        Anonymous(
            "GET",
            "/ical/v1/s/{token}.ics",
            "Anonymous share-link feed; the link's level is the ceiling for every event.",
            routeValues: s => Route(s, "share-secret:lions", "token")),

        // Abuse reports: whoever got a share link can report it without an account (per-IP rate limit).
        Anonymous(
            "POST",
            "/api/v1/abuse-reports",
            "Report of a public share link or booking page; knowing the link is the only requirement, the answer says nothing about it.",
            s => JsonContent.Create(new { url = $"https://localhost/ical/v1/s/{s.Get("share-secret:lions")}.ics", reason = "spam" })),

        // Calendar widget on other websites: visitors have no account; the secret of a share link made for a website
        // is the credential (in a header) and its level the ceiling.
        Anonymous("GET", "/api/v1/embed/calendar", "Widget of a calendar; the share link's token is the credential.", headers: WebsiteLink),
        Anonymous(
            "GET",
            "/api/v1/embed/calendar/events",
            "Events of the widget; the share link's level is the ceiling for every event.",
            headers: WebsiteLink,
            query: _ => "from=2026-11-01T00:00:00Z&to=2026-12-01T00:00:00Z"),
        Anonymous("GET", "/api/v1/public/brand-logos/{id}/{hash}", "Logo on public booking pages; its address is in the page's answer.") with
        {
            RouteValues = s => new Dictionary<string, string>(StringComparer.Ordinal) { ["id"] = s.Get("brand:public"), ["hash"] = s.Get("brand-logo:public") },
        },
    ];

    public static IReadOnlyList<MatrixCase> Cases { get; } =
    [
        // Auth (#28)
        .. For("POST", "/api/v1/auth/logout")
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.FreshSession, HttpStatusCode.NoContent),
        .. For("POST", "/api/v1/auth/confirm-email/resend")
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.UnverifiedUser, HttpStatusCode.NoContent)
            .Expect(Actors.User, HttpStatusCode.NoContent),

        // Sessions: every user manages their own; another user's session does not exist for them.
        .. For("GET", "/api/v1/auth/sessions")
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.UnverifiedUser, HttpStatusCode.OK)
            .Expect(Actors.TwoFactorPending, HttpStatusCode.Unauthorized),
        .. For("DELETE", "/api/v1/auth/sessions/{id}")
            .WithRoute(s => Route(s, "session:session-owner"))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherUser, HttpStatusCode.NotFound)
            .Expect(Actors.SessionOwner, HttpStatusCode.NoContent),
        .. For("POST", "/api/v1/auth/sessions/revoke-others")
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.UnverifiedUser, HttpStatusCode.NoContent)
            .Expect(Actors.TwoFactorPending, HttpStatusCode.Unauthorized),

        // Me (#28)
        .. For("GET", "/api/v1/me")
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.User, HttpStatusCode.OK)
            .Expect(Actors.UnverifiedUser, HttpStatusCode.OK)
            .Expect(Actors.OtherUser, HttpStatusCode.OK)
            .Expect(Actors.TwoFactorPending, HttpStatusCode.Unauthorized), // password alone is no session

        // Personal data export (M7): one's own only, there is no id to guess.
        .. For("GET", "/api/v1/me/export")
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.UnverifiedUser, HttpStatusCode.OK)
            .Expect(Actors.TwoFactorPending, HttpStatusCode.Unauthorized),
        .. For("POST", "/api/v1/me/export")
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.User, HttpStatusCode.Accepted)
            .Expect(Actors.UnverifiedUser, HttpStatusCode.Accepted)
            .Expect(Actors.TwoFactorPending, HttpStatusCode.Unauthorized),
        .. For("GET", "/api/v1/me/export/download")
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherUser, HttpStatusCode.NotFound), // no finished export

        // My plan and limits (reverse trial): every signed-in user, only their own.
        .. For("GET", "/api/v1/me/entitlements")
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.User, HttpStatusCode.OK)
            .Expect(Actors.UnverifiedUser, HttpStatusCode.OK)
            .Expect(Actors.TwoFactorPending, HttpStatusCode.Unauthorized),

        // History: who manages the resource (HistoryTests cover events and groups, and what it contains).
        .. For("GET", "/api/v1/audit")
            .WithQuery(s => $"resourceType=calendar&resourceId={s.Get("calendar:lions")}")
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupViewer, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .Expect(Actors.CalendarEditor, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupAdmin, HttpStatusCode.OK)
            .Expect(Actors.GroupOwner, HttpStatusCode.OK),

        // Organizations: members see it, admins manage groups and plain members, owners pay, rename and delete. A role
        // in one of its groups counts for nothing here. Without a billing provider there is no subscription (404).
        .. For("GET", "/api/v1/orgs")
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.User, HttpStatusCode.OK),
        .. For("POST", "/api/v1/orgs")
            .WithBody(_ => JsonContent.Create(new { name = "New" }))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.User, HttpStatusCode.Created),
        .. For("GET", "/api/v1/orgs/{id}")
            .WithRoute(s => Route(s, "org:acme"))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.GroupViewer, HttpStatusCode.NotFound)
            .Expect(Actors.GroupMember, HttpStatusCode.OK)
            .Expect(Actors.GroupAdmin, HttpStatusCode.OK)
            .Expect(Actors.GroupOwner, HttpStatusCode.OK),
        .. For("PATCH", "/api/v1/orgs/{id}")
            .WithRoute(s => Route(s, "org:acme"))
            .WithBody(_ => JsonContent.Create(new { name = "Renamed" }))
            .WithHeaders(IfMatchAny)
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.GroupViewer, HttpStatusCode.NotFound)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupAdmin, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupOwner, HttpStatusCode.OK),
        .. For("DELETE", "/api/v1/orgs/{id}")
            .WithRoute(s => Route(s, "org:doomed"))
            .WithHeaders(IfMatchAny)
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.GroupViewer, HttpStatusCode.NotFound)
            .Expect(Actors.GroupMember, HttpStatusCode.NotFound)
            .Expect(Actors.GroupAdmin, HttpStatusCode.NotFound)
            .Expect(Actors.GroupOwner, HttpStatusCode.NoContent),
        .. For("GET", "/api/v1/orgs/{id}/members")
            .WithRoute(s => Route(s, "org:acme"))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.GroupViewer, HttpStatusCode.NotFound)
            .Expect(Actors.GroupMember, HttpStatusCode.OK)
            .Expect(Actors.GroupAdmin, HttpStatusCode.OK)
            .Expect(Actors.GroupOwner, HttpStatusCode.OK),
        .. For("PUT", "/api/v1/orgs/{id}/members/{userId}")
            .WithRoute(s => Org(s, "userId", "user:lions-kept"))
            .WithBody(_ => JsonContent.Create(new { role = "member" }))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.GroupViewer, HttpStatusCode.NotFound)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupAdmin, HttpStatusCode.NoContent)
            .Expect(Actors.GroupOwner, HttpStatusCode.NoContent),
        .. For("DELETE", "/api/v1/orgs/{id}/members/{userId}")
            .WithRoute(s => Org(s, "userId", "user:group-owner"))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.GroupViewer, HttpStatusCode.NotFound)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupAdmin, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupOwner, HttpStatusCode.Conflict, "last_owner"),
        .. For("GET", "/api/v1/orgs/{id}/groups")
            .WithRoute(s => Route(s, "org:acme"))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.GroupViewer, HttpStatusCode.NotFound)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupAdmin, HttpStatusCode.OK)
            .Expect(Actors.GroupOwner, HttpStatusCode.OK),
        .. For("PUT", "/api/v1/orgs/{id}/groups/{groupId}")
            .WithRoute(s => Org(s, "groupId", "group:acme-new"))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.GroupViewer, HttpStatusCode.NotFound)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupAdmin, HttpStatusCode.NotFound)
            .Expect(Actors.GroupOwner, HttpStatusCode.NoContent),
        .. For("DELETE", "/api/v1/orgs/{id}/groups/{groupId}")
            .WithRoute(s => Org(s, "groupId", "group:lions"))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.GroupViewer, HttpStatusCode.NotFound)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupAdmin, HttpStatusCode.NotFound)
            .Expect(Actors.GroupOwner, HttpStatusCode.NotFound),
        .. For("GET", "/api/v1/orgs/{id}/entitlements")
            .WithRoute(s => Route(s, "org:acme"))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.GroupViewer, HttpStatusCode.NotFound)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupAdmin, HttpStatusCode.OK)
            .Expect(Actors.GroupOwner, HttpStatusCode.OK),
        .. For("GET", "/api/v1/orgs/{id}/subscription")
            .WithRoute(s => Route(s, "org:acme"))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.GroupViewer, HttpStatusCode.NotFound)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupAdmin, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupOwner, HttpStatusCode.NotFound),
        .. For("POST", "/api/v1/orgs/{id}/checkout-session")
            .WithRoute(s => Route(s, "org:acme"))
            .WithBody(_ => JsonContent.Create(new { interval = "month" }))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.UnverifiedUser, HttpStatusCode.Forbidden, "email_not_verified")
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.GroupViewer, HttpStatusCode.NotFound)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupAdmin, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupOwner, HttpStatusCode.NotFound),
        .. For("POST", "/api/v1/orgs/{id}/branding/checkout-session")
            .WithRoute(s => Route(s, "org:acme"))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.UnverifiedUser, HttpStatusCode.Forbidden, "email_not_verified")
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.GroupViewer, HttpStatusCode.NotFound)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupAdmin, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupOwner, HttpStatusCode.NotFound),
        .. For("POST", "/api/v1/orgs/{id}/portal-session")
            .WithRoute(s => Route(s, "org:acme"))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.GroupViewer, HttpStatusCode.NotFound)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupAdmin, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupOwner, HttpStatusCode.NotFound),

        // What stays active over the limits: only what one bills (DowngradeTests cover the rest).
        .. For("PUT", "/api/v1/me/active-calendars")
            .WithBody(_ => JsonContent.Create(new { calendarIds = Array.Empty<Guid>() }))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.UnverifiedUser, HttpStatusCode.NoContent)
            .Expect(Actors.User, HttpStatusCode.NoContent),
        .. For("PUT", "/api/v1/me/active-groups")
            .WithBody(_ => JsonContent.Create(new { groupIds = Array.Empty<Guid>() }))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.UnverifiedUser, HttpStatusCode.NoContent)
            .Expect(Actors.User, HttpStatusCode.NoContent),

        // Billing: only one's own; the scenario runs without a billing provider, where it does not exist (BillingTests
        // cover the rest).
        .. For("GET", "/api/v1/billing/subscription")
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.User, HttpStatusCode.NotFound),
        .. For("POST", "/api/v1/billing/checkout-session")
            .WithBody(_ => JsonContent.Create(new { interval = "month" }))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.UnverifiedUser, HttpStatusCode.Forbidden, "email_not_verified")
            .Expect(Actors.User, HttpStatusCode.NotFound),
        .. For("POST", "/api/v1/billing/branding/checkout-session")
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.UnverifiedUser, HttpStatusCode.Forbidden, "email_not_verified")
            .Expect(Actors.User, HttpStatusCode.NotFound),
        .. For("POST", "/api/v1/billing/portal-session")
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.User, HttpStatusCode.NotFound),

        // Profile settings (#33)
        .. For("PATCH", "/api/v1/me")
            .WithBody(_ => JsonContent.Create(new { weekStart = "sunday" }))
            .WithHeaders(new Dictionary<string, string>(StringComparer.Ordinal) { ["If-Match"] = "*" })
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.User, HttpStatusCode.OK)
            .Expect(Actors.UnverifiedUser, HttpStatusCode.OK)
            .Expect(Actors.TwoFactorPending, HttpStatusCode.Unauthorized),

        // Account deletion (M4): only one's own account; DELETE /me needs the password and refuses sole owners.
        .. For("GET", "/api/v1/me/deletion")
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.User, HttpStatusCode.OK)
            .Expect(Actors.UnverifiedUser, HttpStatusCode.OK)
            .Expect(Actors.TwoFactorPending, HttpStatusCode.Unauthorized),
        .. For("DELETE", "/api/v1/me")
            .WithBody(_ => JsonContent.Create(new { password = MatrixScenario.Password }))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.TwoFactorPending, HttpStatusCode.Unauthorized)
            .Expect(Actors.GroupOwner, HttpStatusCode.Conflict, "account_deletion_blocked") // sole owner of "lions"
            .Expect(Actors.Leaver, HttpStatusCode.OK),
        .. For("POST", "/api/v1/me/deletion/cancel")
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.User, HttpStatusCode.OK) // nothing scheduled: unchanged
            .Expect(Actors.TwoFactorPending, HttpStatusCode.Unauthorized),

        // Notification settings and Telegram link (no bot in the matrix host: linking and testing are 409)
        .. For("GET", "/api/v1/me/notifications")
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.User, HttpStatusCode.OK)
            .Expect(Actors.UnverifiedUser, HttpStatusCode.OK)
            .Expect(Actors.TwoFactorPending, HttpStatusCode.Unauthorized),
        .. For("PATCH", "/api/v1/me/notifications")
            .WithBody(_ => JsonContent.Create(new { types = new[] { new { type = "group_invite", telegram = "on" } } }))
            .WithHeaders(new Dictionary<string, string>(StringComparer.Ordinal) { ["If-Match"] = "*" })
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.User, HttpStatusCode.OK)
            .Expect(Actors.TwoFactorPending, HttpStatusCode.Unauthorized),
        .. For("GET", "/api/v1/notifications")
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.User, HttpStatusCode.OK)
            .Expect(Actors.TwoFactorPending, HttpStatusCode.Unauthorized),
        .. For("POST", "/api/v1/notifications/read")
            .WithBody(_ => JsonContent.Create(new { ids = new[] { Guid.Empty } })) // other people's ids are ignored (NotificationTests)
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.User, HttpStatusCode.NoContent)
            .Expect(Actors.TwoFactorPending, HttpStatusCode.Unauthorized),
        .. For("PUT", "/api/v1/me/push-subscriptions")
            .WithBody(_ => JsonContent.Create(new { endpoint = "https://push.example.test/x", p256dh = "x", auth = "x" }))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.User, HttpStatusCode.Conflict) // no VAPID keys; own subscriptions only (WebPushTests)
            .Expect(Actors.TwoFactorPending, HttpStatusCode.Unauthorized),
        .. For("DELETE", "/api/v1/me/push-subscriptions/{id}")
            .WithRoute(s => Route(s, "push-subscription:user"))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherUser, HttpStatusCode.NotFound)
            .Expect(Actors.User, HttpStatusCode.NoContent)
            .Expect(Actors.TwoFactorPending, HttpStatusCode.Unauthorized),
        .. For("POST", "/api/v1/me/telegram/link")
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.User, HttpStatusCode.Conflict)
            .Expect(Actors.TwoFactorPending, HttpStatusCode.Unauthorized),
        .. For("DELETE", "/api/v1/me/telegram/link")
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.User, HttpStatusCode.NoContent)
            .Expect(Actors.TwoFactorPending, HttpStatusCode.Unauthorized),
        .. For("POST", "/api/v1/me/telegram/test")
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.User, HttpStatusCode.Conflict)
            .Expect(Actors.TwoFactorPending, HttpStatusCode.Unauthorized),

        // Two-factor authentication (#31)
        .. For("POST", "/api/v1/auth/login/2fa")
            .WithBody(s => JsonContent.Create(new { code = s.CurrentTotp(Actors.TwoFactorPending.Name) }))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherUser, HttpStatusCode.Unauthorized) // a session is not a pending login
            .Expect(Actors.TwoFactorPending, HttpStatusCode.OK),
        .. For("GET", "/api/v1/me/two-factor")
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.UnverifiedUser, HttpStatusCode.OK)
            .Expect(Actors.TwoFactorUser, HttpStatusCode.OK)
            .Expect(Actors.TwoFactorPending, HttpStatusCode.Unauthorized),
        .. For("POST", "/api/v1/me/two-factor/setup")
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.UnverifiedUser, HttpStatusCode.Forbidden, "email_not_verified")
            .Expect(Actors.OtherUser, HttpStatusCode.OK)
            .Expect(Actors.TwoFactorUser, HttpStatusCode.Conflict)
            .Expect(Actors.TwoFactorPending, HttpStatusCode.Unauthorized),
        .. For("POST", "/api/v1/me/two-factor/enable")
            .WithBody(s => JsonContent.Create(new { code = s.CurrentTotp(Actors.User.Name), password = MatrixScenario.Password }))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.UnverifiedUser, HttpStatusCode.Forbidden, "email_not_verified")
            .Expect(Actors.User, HttpStatusCode.OK)
            .Expect(Actors.TwoFactorUser, HttpStatusCode.Conflict)
            .Expect(Actors.TwoFactorPending, HttpStatusCode.Unauthorized),
        .. For("POST", "/api/v1/me/two-factor/disable")
            .WithBody(_ => JsonContent.Create(new { password = MatrixScenario.Password }))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherUser, HttpStatusCode.NoContent) // 2FA off: confirmed no-op
            .Expect(Actors.TwoFactorPending, HttpStatusCode.Unauthorized),
        .. For("POST", "/api/v1/me/two-factor/recovery-codes")
            .WithBody(_ => JsonContent.Create(new { password = MatrixScenario.Password }))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.TwoFactorUser, HttpStatusCode.OK)
            .Expect(Actors.UnverifiedUser, HttpStatusCode.Conflict)
            .Expect(Actors.TwoFactorPending, HttpStatusCode.Unauthorized),

        // Passkeys: every user manages their own; another user's passkey does not exist for them.
        .. For("GET", "/api/v1/me/passkeys")
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.UnverifiedUser, HttpStatusCode.OK)
            .Expect(Actors.TwoFactorPending, HttpStatusCode.Unauthorized),
        .. For("POST", "/api/v1/me/passkeys/options")
            .WithBody(_ => JsonContent.Create(new { password = MatrixScenario.Password }))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.UnverifiedUser, HttpStatusCode.Forbidden, "email_not_verified")
            .Expect(Actors.OtherUser, HttpStatusCode.OK)
            .Expect(Actors.TwoFactorPending, HttpStatusCode.Unauthorized),
        .. For("POST", "/api/v1/me/passkeys")
            .WithBody(_ => JsonContent.Create(new { credential = new { }, name = "Key" }))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.UnverifiedUser, HttpStatusCode.Forbidden, "email_not_verified")
            .Expect(Actors.FreshSession, HttpStatusCode.BadRequest, "validation_failed") // no ceremony started
            .Expect(Actors.TwoFactorPending, HttpStatusCode.Unauthorized),
        .. For("DELETE", "/api/v1/me/passkeys/{id}")
            .WithRoute(s => Route(s, "passkey:fresh-session"))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherUser, HttpStatusCode.NotFound)
            .Expect(Actors.FreshSession, HttpStatusCode.NoContent),

        // Google/Microsoft logins of one's own account
        .. For("GET", "/api/v1/me/external-logins")
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.UnverifiedUser, HttpStatusCode.OK)
            .Expect(Actors.TwoFactorPending, HttpStatusCode.Unauthorized),
        .. For("POST", "/api/v1/me/external-logins")
            .WithBody(_ => JsonContent.Create(new { password = MatrixScenario.Password }))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.UnverifiedUser, HttpStatusCode.Forbidden, "email_not_verified")
            .Expect(Actors.OtherUser, HttpStatusCode.BadRequest, "token_invalid") // no login at a provider before
            .Expect(Actors.TwoFactorPending, HttpStatusCode.Unauthorized),
        .. For("DELETE", "/api/v1/me/external-logins/{provider}")
            .WithRoute(_ => new Dictionary<string, string>(StringComparer.Ordinal) { ["provider"] = "google" })
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherUser, HttpStatusCode.NotFound)
            .Expect(Actors.GoogleUser, HttpStatusCode.NoContent),

        // Groups (#34): members see the group, admins change it, owners delete it; non-members get 404.
        .. For("GET", "/api/v1/groups")
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.User, HttpStatusCode.OK)
            .Expect(Actors.GroupViewer, HttpStatusCode.OK)
            .Expect(Actors.OtherTenant, HttpStatusCode.OK),
        .. For("POST", "/api/v1/groups")
            .WithBody(_ => JsonContent.Create(new { name = "New group" }))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.User, HttpStatusCode.Created)
            .Expect(Actors.UnverifiedUser, HttpStatusCode.Created),
        .. For("GET", "/api/v1/groups/{id}")
            .WithRoute(Lions)
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.GroupViewer, HttpStatusCode.OK)
            .Expect(Actors.GroupMember, HttpStatusCode.OK)
            .Expect(Actors.GroupAdmin, HttpStatusCode.OK)
            .Expect(Actors.GroupOwner, HttpStatusCode.OK),
        .. For("PATCH", "/api/v1/groups/{id}")
            .WithRoute(Lions)
            .WithBody(_ => JsonContent.Create(new { name = "lions" }))
            .WithHeaders(IfMatchAny)
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.GroupViewer, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupAdmin, HttpStatusCode.OK)
            .Expect(Actors.GroupOwner, HttpStatusCode.OK),
        .. For("DELETE", "/api/v1/groups/{id}")
            .WithRoute(Lions)
            .WithHeaders(IfMatchAny)
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.GroupViewer, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupAdmin, HttpStatusCode.Forbidden)
            .WithRoute(s => Route(s, "group:doomed"))
            .Expect(Actors.GroupOwner, HttpStatusCode.NoContent),

        // Group membership (#35): owners manage everyone, admins members/viewers, members and viewers nobody.
        .. For("GET", "/api/v1/groups/{id}/members")
            .WithRoute(Lions)
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.GroupViewer, HttpStatusCode.OK)
            .Expect(Actors.GroupMember, HttpStatusCode.OK)
            .Expect(Actors.GroupAdmin, HttpStatusCode.OK)
            .Expect(Actors.GroupOwner, HttpStatusCode.OK),
        .. For("PATCH", "/api/v1/groups/{id}/members/{userId}")
            .WithRoute(s => Member(s, "lions-role-target"))
            .WithBody(_ => JsonContent.Create(new { role = "member" }))
            .WithHeaders(IfMatchAny)
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.GroupViewer, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupAdmin, HttpStatusCode.OK)
            .Expect(Actors.GroupOwner, HttpStatusCode.OK),
        .. For("DELETE", "/api/v1/groups/{id}/members/{userId}")
            .WithRoute(s => Member(s, "lions-kept"))
            .WithHeaders(IfMatchAny)
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.GroupViewer, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .WithRoute(s => Member(s, "lions-removed-by-admin"))
            .Expect(Actors.GroupAdmin, HttpStatusCode.NoContent)
            .WithRoute(s => Member(s, "lions-removed-by-owner"))
            .Expect(Actors.GroupOwner, HttpStatusCode.NoContent),
        .. For("POST", "/api/v1/groups/{id}/transfer")
            .WithRoute(Lions)
            .WithBody(s => JsonContent.Create(new { userId = s.Get("user:" + Actors.GroupOwner.Name) })) // to oneself: no-op
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.GroupViewer, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupAdmin, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupOwner, HttpStatusCode.OK),

        // Group invites (#36): admins and owners invite (verified email required), verified users accept.
        .. For("POST", "/api/v1/groups/{id}/invites")
            .WithRoute(Lions)
            .WithBody(_ => JsonContent.Create(new { role = "member" }))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.UnverifiedUser, HttpStatusCode.Forbidden, "email_not_verified")
            .Expect(Actors.GroupViewer, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupAdmin, HttpStatusCode.Created)
            .Expect(Actors.GroupOwner, HttpStatusCode.Created),
        .. For("GET", "/api/v1/groups/{id}/invites")
            .WithRoute(Lions)
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.GroupViewer, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupAdmin, HttpStatusCode.OK)
            .Expect(Actors.GroupOwner, HttpStatusCode.OK),
        .. For("DELETE", "/api/v1/invites/{id}")
            .WithRoute(s => Route(s, "invite:revocable"))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.GroupViewer, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupAdmin, HttpStatusCode.NoContent) // idempotent: either may run first
            .Expect(Actors.GroupOwner, HttpStatusCode.NoContent),
        .. For("GET", "/api/v1/api-tokens")
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.UnverifiedUser, HttpStatusCode.OK)
            .Expect(Actors.User, HttpStatusCode.OK),
        .. For("POST", "/api/v1/api-tokens")
            .WithBody(_ => JsonContent.Create(new { name = "CLI", scopes = new[] { "events:read" } }))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.UnverifiedUser, HttpStatusCode.Forbidden, "email_not_verified")
            .Expect(Actors.User, HttpStatusCode.Created),
        .. For("DELETE", "/api/v1/api-tokens/{id}")
            .WithRoute(s => Route(s, "api-token:user"))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherUser, HttpStatusCode.NotFound)
            .Expect(Actors.User, HttpStatusCode.NoContent),
        .. For("POST", "/api/v1/invites/accept")
            .WithBody(s => JsonContent.Create(new { token = s.Get("token:acceptable") }))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.UnverifiedUser, HttpStatusCode.Forbidden, "email_not_verified")
            .Expect(Actors.User, HttpStatusCode.OK) // joins "lions" as member; no other case depends on it
            .Expect(Actors.GroupMember, HttpStatusCode.OK), // already a member: keeps the role

        // Calendars (#41): levels from the permission engine — none → 404, too low → 403.
        .. For("GET", "/api/v1/calendars")
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.User, HttpStatusCode.OK)
            .Expect(Actors.GroupViewer, HttpStatusCode.OK)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.OK)
            .Expect(Actors.OtherTenant, HttpStatusCode.OK),
        .. For("POST", "/api/v1/calendars")
            .WithBody(_ => JsonContent.Create(new { name = "Personal", defaultTimeZone = "Europe/Berlin" }))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.User, HttpStatusCode.Created)
            .Expect(Actors.UnverifiedUser, HttpStatusCode.Created)
            .WithBody(s => JsonContent.Create(new { name = "Fixtures", defaultTimeZone = "Europe/Berlin", groupId = s.Get("group:lions") }))
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarEditor, HttpStatusCode.NotFound) // a grant on a group calendar is no membership
            .Expect(Actors.GroupViewer, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupAdmin, HttpStatusCode.Created)
            .Expect(Actors.GroupOwner, HttpStatusCode.Created),
        .. For("GET", "/api/v1/calendars/{id}")
            .WithRoute(LionsCalendar)
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.OK)
            .Expect(Actors.GroupViewer, HttpStatusCode.OK)
            .Expect(Actors.GroupMember, HttpStatusCode.OK)
            .Expect(Actors.CalendarEditor, HttpStatusCode.OK)
            .Expect(Actors.GroupAdmin, HttpStatusCode.OK)
            .Expect(Actors.GroupOwner, HttpStatusCode.OK),
        .. For("PATCH", "/api/v1/calendars/{id}")
            .WithRoute(LionsCalendar)
            .WithBody(_ => JsonContent.Create(new { name = "lions" }))
            .WithHeaders(IfMatchAny)
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupViewer, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .Expect(Actors.CalendarEditor, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupAdmin, HttpStatusCode.OK)
            .Expect(Actors.GroupOwner, HttpStatusCode.OK),
        .. For("DELETE", "/api/v1/calendars/{id}")
            .WithRoute(LionsCalendar)
            .WithHeaders(IfMatchAny)
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupViewer, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .Expect(Actors.CalendarEditor, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupAdmin, HttpStatusCode.Forbidden) // manage is not owner
            .WithRoute(s => Route(s, "calendar:lions-doomed"))
            .Expect(Actors.GroupOwner, HttpStatusCode.NoContent),
        .. For("POST", "/api/v1/calendars/{id}/transfer")
            .WithRoute(LionsCalendar)
            .WithBody(_ => JsonContent.Create(new { }))
            .WithHeaders(IfMatchAny)
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupViewer, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .Expect(Actors.CalendarEditor, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupAdmin, HttpStatusCode.Forbidden) // manage is not owner
            .WithRoute(s => Route(s, "calendar:lions-transferred"))
            .Expect(Actors.GroupOwner, HttpStatusCode.OK),

        // Calendar grants (#42): managers share the calendar.
        .. For("GET", "/api/v1/calendars/{id}/grants")
            .WithRoute(LionsCalendar)
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupViewer, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .Expect(Actors.CalendarEditor, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupAdmin, HttpStatusCode.OK)
            .Expect(Actors.GroupOwner, HttpStatusCode.OK),
        .. For("POST", "/api/v1/calendars/{id}/grants")
            .WithRoute(LionsCalendar)
            .WithBody(s => GrantTo(s, "grant-target-admin"))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupViewer, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .Expect(Actors.CalendarEditor, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupAdmin, HttpStatusCode.Created)
            .WithBody(s => GrantTo(s, "grant-target-owner"))
            .Expect(Actors.GroupOwner, HttpStatusCode.Created),
        .. For("PATCH", "/api/v1/calendars/{id}/grants/{grantId}")
            .WithRoute(s => Grant(s, Actors.CalendarEditor.Name))
            .WithBody(_ => JsonContent.Create(new { level = "edit" })) // unchanged: no effect on other cases
            .WithHeaders(IfMatchAny)
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupViewer, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .Expect(Actors.CalendarEditor, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupAdmin, HttpStatusCode.OK)
            .Expect(Actors.GroupOwner, HttpStatusCode.OK),
        .. For("DELETE", "/api/v1/calendars/{id}/grants/{grantId}")
            .WithRoute(s => Grant(s, "grant-removed-by-admin"))
            .WithHeaders(IfMatchAny)
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupViewer, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .Expect(Actors.CalendarEditor, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupAdmin, HttpStatusCode.NoContent)
            .WithRoute(s => Grant(s, "grant-removed-by-owner"))
            .Expect(Actors.GroupOwner, HttpStatusCode.NoContent),

        // Imports from web pages: managers configure; the import "lions" names the viewer as approver.
        .. For("GET", "/api/v1/calendars/{id}/web-imports")
            .WithRoute(LionsCalendar)
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupViewer, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .Expect(Actors.CalendarEditor, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupAdmin, HttpStatusCode.OK)
            .Expect(Actors.GroupOwner, HttpStatusCode.OK),
        .. For("POST", "/api/v1/calendars/{id}/web-imports")
            .WithRoute(LionsCalendar)
            .WithBody(_ => JsonContent.Create(new { url = "https://club.example/events", termsAccepted = true }))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupViewer, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .Expect(Actors.CalendarEditor, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupAdmin, HttpStatusCode.Created)
            .Expect(Actors.GroupOwner, HttpStatusCode.Created),
        .. For("PATCH", "/api/v1/web-imports/{id}")
            .WithRoute(s => Route(s, "web-import:lions"))
            .WithBody(_ => JsonContent.Create(new { name = "Club" }))
            .WithHeaders(IfMatchAny)
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupViewer, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .Expect(Actors.CalendarEditor, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupAdmin, HttpStatusCode.OK)
            .Expect(Actors.GroupOwner, HttpStatusCode.OK),
        .. For("DELETE", "/api/v1/web-imports/{id}")
            .WithRoute(s => Route(s, "web-import:lions"))
            .WithHeaders(IfMatchAny)
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupViewer, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .Expect(Actors.CalendarEditor, HttpStatusCode.Forbidden)
            .WithRoute(s => Route(s, "web-import:lions-doomed"))
            .Expect(Actors.GroupAdmin, HttpStatusCode.NoContent),
        .. For("POST", "/api/v1/web-imports/{id}/run")
            .WithRoute(s => Route(s, "web-import:lions"))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupViewer, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .Expect(Actors.CalendarEditor, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupAdmin, HttpStatusCode.Accepted)
            .Expect(Actors.GroupOwner, HttpStatusCode.Accepted),
        .. For("GET", "/api/v1/web-imports/{id}/runs")
            .WithRoute(s => Route(s, "web-import:lions"))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupViewer, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .Expect(Actors.CalendarEditor, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupAdmin, HttpStatusCode.OK)
            .Expect(Actors.GroupOwner, HttpStatusCode.OK),

        // Approvals: lists hold only what the caller may approve; everybody else gets 404 for an entry.
        .. For("GET", "/api/v1/approvals")
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.User, HttpStatusCode.OK),
        .. For("GET", "/api/v1/approvals/count")
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.User, HttpStatusCode.OK),
        .. For("PATCH", "/api/v1/approvals/{id}")
            .WithRoute(s => Route(s, "approval:lions"))
            .WithBody(_ => JsonContent.Create(new { title = "Cup" }))
            .WithHeaders(IfMatchAny)
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.NotFound)
            .Expect(Actors.GroupMember, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarEditor, HttpStatusCode.NotFound)
            .Expect(Actors.GroupViewer, HttpStatusCode.OK)
            .Expect(Actors.GroupAdmin, HttpStatusCode.OK)
            .Expect(Actors.GroupOwner, HttpStatusCode.OK),
        .. For("POST", "/api/v1/approvals/decisions") // per entry: not_found in the result, see ImportApprovalTests
            .WithBody(_ => JsonContent.Create(new { ids = new[] { Guid.Empty }, decision = "reject" }))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.User, HttpStatusCode.OK),

        // Personal calendar overlay (#56): everyone who sees the calendar; nobody else.
        .. For("GET", "/api/v1/me/calendar-prefs")
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.User, HttpStatusCode.OK)
            .Expect(Actors.OtherTenant, HttpStatusCode.OK),
        .. For("GET", "/api/v1/calendars/{id}/prefs")
            .WithRoute(LionsCalendar)
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.OK)
            .Expect(Actors.GroupViewer, HttpStatusCode.OK)
            .Expect(Actors.GroupOwner, HttpStatusCode.OK),
        .. For("PUT", "/api/v1/calendars/{id}/prefs")
            .WithRoute(LionsCalendar)
            .WithBody(_ => JsonContent.Create(new { hidden = false, color = (string?)null })) // the defaults: no effect on other cases
            .WithHeaders(IfMatchAny)
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.OK)
            .Expect(Actors.GroupViewer, HttpStatusCode.OK)
            .Expect(Actors.CalendarEditor, HttpStatusCode.OK)
            .Expect(Actors.GroupOwner, HttpStatusCode.OK),

        // Events (#44, #45): calendar level contribute creates; event levels from the engine — none → 404, too low → 403.
        // The window lists what each caller sees (none-level events are left out, not refused).
        .. For("GET", "/api/v1/events")
            .WithQuery("from=2026-11-01T00:00:00Z&to=2026-12-01T00:00:00Z")
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.User, HttpStatusCode.OK)
            .Expect(Actors.OtherTenant, HttpStatusCode.OK)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.OK)
            .Expect(Actors.GroupViewer, HttpStatusCode.OK)
            .Expect(Actors.GroupOwner, HttpStatusCode.OK),
        .. For("GET", "/api/v1/changes")
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.NonMember, HttpStatusCode.OK)
            .Expect(Actors.GroupViewer, HttpStatusCode.OK),
        .. For("POST", "/api/v1/availability")
            .WithBody(s => JsonContent.Create(new { principals = new[] { new { type = "group", id = s.Get("group:lions") } }, from = "2026-11-01T00:00:00Z", to = "2026-11-08T00:00:00Z" }))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.NonMember, HttpStatusCode.OK) // known: false (AvailabilityTests)
            .Expect(Actors.GroupViewer, HttpStatusCode.OK),
        .. For("GET", "/api/v1/events/search")
            .WithQuery("q=lions")
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.OK)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.OK)
            .Expect(Actors.GroupViewer, HttpStatusCode.OK),
        .. For("GET", "/api/v1/events/categories")
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.OK)
            .Expect(Actors.GroupViewer, HttpStatusCode.OK),
        .. For("GET", "/api/v1/me/event-filter")
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.User, HttpStatusCode.OK),
        .. For("PUT", "/api/v1/me/event-filter")
            .WithBody(_ => JsonContent.Create(new { categories = (string[])["sport"] }))
            .WithHeaders(IfMatchAny)
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.User, HttpStatusCode.OK),
        .. For("POST", "/api/v1/events")
            .WithBody(s => JsonContent.Create(new
            {
                calendarId = s.Get("calendar:lions"),
                title = "Matrix",
                start = new { dateTime = "2026-11-03T18:00:00" },
                end = new { dateTime = "2026-11-03T19:00:00" },
            }))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupViewer, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupMember, HttpStatusCode.Created)
            .Expect(Actors.CalendarEditor, HttpStatusCode.Created)
            .Expect(Actors.GroupAdmin, HttpStatusCode.Created)
            .Expect(Actors.GroupOwner, HttpStatusCode.Created),
        .. For("GET", "/api/v1/events/{id}")
            .WithRoute(LionsEvent)
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.OK) // busy projection
            .Expect(Actors.GroupViewer, HttpStatusCode.OK)
            .Expect(Actors.GroupMember, HttpStatusCode.OK)
            .Expect(Actors.CalendarEditor, HttpStatusCode.OK)
            .Expect(Actors.GroupAdmin, HttpStatusCode.OK)
            .Expect(Actors.GroupOwner, HttpStatusCode.OK),
        .. For("PATCH", "/api/v1/events/{id}")
            .WithRoute(LionsEvent)
            .WithBody(_ => JsonContent.Create(new { title = "lions" })) // unchanged: no effect on other cases
            .WithHeaders(IfMatchAny)
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupViewer, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden) // not the creator: read
            .Expect(Actors.CalendarEditor, HttpStatusCode.OK)
            .Expect(Actors.GroupAdmin, HttpStatusCode.OK)
            .Expect(Actors.GroupOwner, HttpStatusCode.OK),
        .. For("DELETE", "/api/v1/events/{id}")
            .WithRoute(LionsEvent)
            .WithHeaders(IfMatchAny)
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupViewer, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .WithRoute(s => Route(s, "event:lions-deleted-by-editor"))
            .Expect(Actors.CalendarEditor, HttpStatusCode.NoContent)
            .WithRoute(s => Route(s, "event:lions-deleted-by-admin"))
            .Expect(Actors.GroupAdmin, HttpStatusCode.NoContent)
            .WithRoute(s => Route(s, "event:lions-deleted-by-owner"))
            .Expect(Actors.GroupOwner, HttpStatusCode.NoContent),

        // Overrides (#46): only floor holders (event level manage) read and replace them; others who see the event 403.
        .. For("GET", "/api/v1/events/{id}/overrides")
            .WithRoute(LionsEvent)
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupViewer, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden) // not the creator: read
            .Expect(Actors.CalendarEditor, HttpStatusCode.Forbidden) // edit is not a floor
            .Expect(Actors.GroupAdmin, HttpStatusCode.OK)
            .Expect(Actors.GroupOwner, HttpStatusCode.OK),
        .. For("PUT", "/api/v1/events/{id}/overrides")
            .WithRoute(s => Route(s, "event:lions-overrides"))
            .WithBody(_ => JsonContent.Create(new { overrides = new[] { new { principal = new { type = "everyone" }, level = "free_busy" } } }))
            .WithHeaders(IfMatchAny)
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupViewer, HttpStatusCode.Forbidden)
            .Expect(Actors.CalendarEditor, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupAdmin, HttpStatusCode.OK)
            .WithBody(_ => JsonContent.Create(new { overrides = new[] { new { principal = new { type = "everyone" }, level = "manage" } } }))
            .Expect(Actors.GroupOwner, HttpStatusCode.UnprocessableEntity, "override_invalid") // manage only through floors
            .WithRoute(s => Route(s, "event:lions-by-member"))
            .WithBody(s => JsonContent.Create(new { overrides = new[] { new { principal = new { type = "user", id = s.Get("user:" + Actors.CalendarFreeBusy.Name) }, level = "read" } } }))
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden, "external_sharing_not_allowed"), // creator floor, but the free_busy user is outside the audience

        // Explain (#47): one's own level for everyone who sees the event; other users' only for calendar managers.
        .. For("GET", "/api/v1/events/{id}/access/explain")
            .WithRoute(LionsEvent)
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.OK) // own level
            .Expect(Actors.GroupViewer, HttpStatusCode.OK)
            .WithQuery(s => "userId=" + s.Get("user:" + Actors.GroupViewer.Name))
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden) // contribute: not a calendar manager
            .Expect(Actors.CalendarEditor, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupAdmin, HttpStatusCode.OK)
            .Expect(Actors.GroupOwner, HttpStatusCode.OK),

        // Attendees: readers see the list, edit invites readers, sharing with the invitation needs manage (EventAttendeeTests).
        .. For("GET", "/api/v1/events/{id}/attendees")
            .WithRoute(LionsEvent)
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupViewer, HttpStatusCode.OK)
            .Expect(Actors.CalendarEditor, HttpStatusCode.OK),
        .. For("POST", "/api/v1/events/{id}/attendees")
            .WithRoute(LionsEvent)
            .WithBody(s => JsonContent.Create(new { userIds = new[] { s.Get("user:" + Actors.GroupViewer.Name) } }))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupViewer, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden) // not the creator: read
            .Expect(Actors.GroupAdmin, HttpStatusCode.OK)
            .WithBody(s => JsonContent.Create(new { userIds = new[] { s.Get("user:" + Actors.CalendarFreeBusy.Name) } }))
            .Expect(Actors.CalendarEditor, HttpStatusCode.Forbidden), // the free_busy user cannot read it: needs manage
        .. For("DELETE", "/api/v1/events/{id}/attendees/{userId}")
            .WithRoute(s => new Dictionary<string, string> { ["id"] = s.Get("event:lions"), ["userId"] = s.Get("user:" + Actors.GroupOwner.Name) })
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupViewer, HttpStatusCode.Forbidden)
            .Expect(Actors.CalendarEditor, HttpStatusCode.NotFound), // allowed, but the owner is not invited
        .. For("POST", "/api/v1/events/{id}/rsvp")
            .WithRoute(LionsEvent)
            .WithBody(_ => JsonContent.Create(new { response = "accepted" }))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupOwner, HttpStatusCode.NotFound), // sees it, but is not invited

        // Reminders: everyone who reads the event sets their own (ReminderTests).
        .. For("GET", "/api/v1/events/{id}/reminders")
            .WithRoute(LionsEvent)
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupViewer, HttpStatusCode.OK),
        .. For("PUT", "/api/v1/events/{id}/reminders")
            .WithRoute(LionsEvent)
            .WithBody(_ => JsonContent.Create(new { minutesBefore = new[] { 10 } }))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupViewer, HttpStatusCode.OK),

        // Move (#48): manage on the event and contribute on the target.
        .. For("GET", "/api/v1/events/{id}/revisions")
            .WithRoute(LionsEvent)
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupViewer, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden) // not the creator
            .Expect(Actors.CalendarEditor, HttpStatusCode.OK)
            .Expect(Actors.GroupOwner, HttpStatusCode.OK),
        .. For("POST", "/api/v1/events/{id}/revisions/{revision}/restore")
            .WithRoute(s => new Dictionary<string, string>(StringComparer.Ordinal) { ["id"] = s.Get("event:lions"), ["revision"] = "1" })
            .WithHeaders(IfMatchAny)
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupViewer, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden),
        .. For("POST", "/api/v1/events/{id}/move")
            .WithRoute(LionsEvent)
            .WithBody(s => JsonContent.Create(new { targetCalendarId = s.Get("calendar:lions-target") }))
            .WithHeaders(IfMatchAny)
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupViewer, HttpStatusCode.Forbidden)
            .Expect(Actors.CalendarEditor, HttpStatusCode.Forbidden) // edit, no floor
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden) // not the creator
            .WithRoute(s => Route(s, "event:lions-moved-by-admin"))
            .Expect(Actors.GroupAdmin, HttpStatusCode.OK)
            .WithRoute(s => Route(s, "event:lions-moved-by-owner"))
            .Expect(Actors.GroupOwner, HttpStatusCode.OK),

        // Occurrence edits (#51): edit on the series (exceptions have no ACL of their own); member reads only.
        .. For("PATCH", "/api/v1/events/{id}/occurrences/{recurrenceId}")
            .WithRoute(s => Occurrence(s, "event:lions-series", "2026-11-09T17:00:00Z"))
            .WithBody(_ => JsonContent.Create(new { title = "lions-series" })) // the series' title: no exception, no effect on other cases
            .WithHeaders(IfMatchAny)
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupViewer, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .Expect(Actors.CalendarEditor, HttpStatusCode.OK)
            .Expect(Actors.GroupAdmin, HttpStatusCode.OK)
            .Expect(Actors.GroupOwner, HttpStatusCode.OK),
        .. For("DELETE", "/api/v1/events/{id}/occurrences/{recurrenceId}")
            .WithRoute(s => Occurrence(s, "event:lions-series", "2026-11-09T17:00:00Z"))
            .WithHeaders(IfMatchAny)
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupViewer, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .WithRoute(s => Occurrence(s, "event:lions-series", "2026-11-16T17:00:00Z"))
            .Expect(Actors.CalendarEditor, HttpStatusCode.NoContent)
            .WithRoute(s => Occurrence(s, "event:lions-series", "2026-11-23T17:00:00Z"))
            .Expect(Actors.GroupAdmin, HttpStatusCode.NoContent)
            .WithRoute(s => Occurrence(s, "event:lions-series", "2026-11-30T17:00:00Z"))
            .Expect(Actors.GroupOwner, HttpStatusCode.NoContent),
        .. For("POST", "/api/v1/events/{id}/split")
            .WithRoute(s => Route(s, "event:lions-series"))
            .WithBody(_ => JsonContent.Create(new { recurrenceId = "2026-12-07T17:00:00Z", title = "Later" }))
            .WithHeaders(IfMatchAny)
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupViewer, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .WithRoute(s => Route(s, "event:lions-split-by-editor"))
            .Expect(Actors.CalendarEditor, HttpStatusCode.Created) // edit suffices: the new series keeps the admin as creator
            .WithRoute(s => Route(s, "event:lions-split-by-admin"))
            .Expect(Actors.GroupAdmin, HttpStatusCode.Created)
            .WithRoute(s => Route(s, "event:lions-split-by-owner"))
            .Expect(Actors.GroupOwner, HttpStatusCode.Created),

        // Booking pages: managers of the calendar; the guests' side is in AnonymousOperations.
        .. For("GET", "/api/v1/booking-pages")
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.User, HttpStatusCode.OK),
        .. For("GET", "/api/v1/booking-pages/remote-calendars")
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.User, HttpStatusCode.OK),
        .. For("POST", "/api/v1/booking-pages")
            .WithBody(s => BookingPageBody(s.Get("calendar:lions")))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupViewer, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .Expect(Actors.CalendarEditor, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupAdmin, HttpStatusCode.Created)
            .Expect(Actors.GroupOwner, HttpStatusCode.Created),
        .. For("GET", "/api/v1/booking-pages/{id}")
            .WithRoute(LionsBookingPage)
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupViewer, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .Expect(Actors.CalendarEditor, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupAdmin, HttpStatusCode.OK)
            .Expect(Actors.GroupOwner, HttpStatusCode.OK),
        .. For("PUT", "/api/v1/booking-pages/{id}")
            .WithRoute(LionsBookingPage)
            .WithBody(_ => BookingPageBody(null))
            .WithHeaders(IfMatchAny)
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupViewer, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .Expect(Actors.CalendarEditor, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupAdmin, HttpStatusCode.OK)
            .Expect(Actors.GroupOwner, HttpStatusCode.OK),
        .. For("DELETE", "/api/v1/booking-pages/{id}")
            .WithRoute(LionsBookingPage)
            .WithHeaders(IfMatchAny)
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupViewer, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .Expect(Actors.CalendarEditor, HttpStatusCode.Forbidden)
            .WithRoute(s => Route(s, "booking-page:lions-deleted-by-admin"))
            .Expect(Actors.GroupAdmin, HttpStatusCode.NoContent)
            .WithRoute(s => Route(s, "booking-page:lions-deleted-by-owner"))
            .Expect(Actors.GroupOwner, HttpStatusCode.NoContent),
        .. For("GET", "/api/v1/booking-pages/{id}/bookings")
            .WithRoute(LionsBookingPage)
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupViewer, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .Expect(Actors.CalendarEditor, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupAdmin, HttpStatusCode.OK)
            .Expect(Actors.GroupOwner, HttpStatusCode.OK),
        .. For("GET", "/api/v1/booking-pages/{id}/bookings/{bookingId}/files/{fileId}")
            .WithRoute(s => new Dictionary<string, string>(LionsBooking(s, "kept"), StringComparer.Ordinal) { ["fileId"] = s.Get("booking-file:kept") })
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupViewer, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .Expect(Actors.CalendarEditor, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupAdmin, HttpStatusCode.OK)
            .Expect(Actors.GroupOwner, HttpStatusCode.OK),
        .. For("POST", "/api/v1/booking-pages/{id}/bookings/{bookingId}/cancel")
            .WithRoute(s => LionsBooking(s, "kept"))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupViewer, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .Expect(Actors.CalendarEditor, HttpStatusCode.Forbidden)
            .WithRoute(s => LionsBooking(s, "cancelled-by-admin"))
            .Expect(Actors.GroupAdmin, HttpStatusCode.OK)
            .WithRoute(s => LionsBooking(s, "cancelled-by-owner"))
            .Expect(Actors.GroupOwner, HttpStatusCode.OK),
        .. For("PUT", "/api/v1/booking-pages/{id}/bookings/{bookingId}/customer")
            .WithRoute(s => LionsBooking(s, "kept"))
            .WithBody(_ => JsonContent.Create(new { customer = true }))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupViewer, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .Expect(Actors.CalendarEditor, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupAdmin, HttpStatusCode.NoContent)
            .Expect(Actors.GroupOwner, HttpStatusCode.NoContent),
        .. For("DELETE", "/api/v1/booking-pages/{id}/bookings/{bookingId}")
            .WithRoute(s => LionsBooking(s, "kept"))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupViewer, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .Expect(Actors.CalendarEditor, HttpStatusCode.Forbidden)
            .WithRoute(s => LionsBooking(s, "deleted-by-admin"))
            .Expect(Actors.GroupAdmin, HttpStatusCode.NoContent)
            .WithRoute(s => LionsBooking(s, "deleted-by-owner"))
            .Expect(Actors.GroupOwner, HttpStatusCode.NoContent),

        // Registration for events: managers like the rest of the page; numbers for every reader of the event.
        .. For("GET", "/api/v1/booking-pages/{id}/dates")
            .WithRoute(s => Route(s, "booking-page:registration"))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupViewer, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .Expect(Actors.CalendarEditor, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupAdmin, HttpStatusCode.OK)
            .Expect(Actors.GroupOwner, HttpStatusCode.OK),
        .. For("PUT", "/api/v1/booking-pages/{id}/events/{eventId}")
            .WithRoute(s => RegistrationEvent(s, "kept"))
            .WithBody(_ => JsonContent.Create(new { maxAttendees = 50 }))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupViewer, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .Expect(Actors.CalendarEditor, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupAdmin, HttpStatusCode.OK)
            .Expect(Actors.GroupOwner, HttpStatusCode.OK),
        .. For("DELETE", "/api/v1/booking-pages/{id}/events/{eventId}")
            .WithRoute(s => RegistrationEvent(s, "kept"))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupViewer, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .Expect(Actors.CalendarEditor, HttpStatusCode.Forbidden)
            .WithRoute(s => RegistrationEvent(s, "unlinked-by-admin"))
            .Expect(Actors.GroupAdmin, HttpStatusCode.NoContent)
            .WithRoute(s => RegistrationEvent(s, "unlinked-by-owner"))
            .Expect(Actors.GroupOwner, HttpStatusCode.NoContent),
        .. For("POST", "/api/v1/booking-pages/{id}/dates/cancel")
            .WithRoute(s => Route(s, "booking-page:registration"))
            .WithBody(s => JsonContent.Create(new { date = s.Get("event:registration-kept") }))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupViewer, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .Expect(Actors.CalendarEditor, HttpStatusCode.Forbidden)
            .WithBody(s => JsonContent.Create(new { date = s.Get("event:registration-cancelled-by-admin") }))
            .Expect(Actors.GroupAdmin, HttpStatusCode.NoContent)
            .WithBody(s => JsonContent.Create(new { date = s.Get("event:registration-cancelled-by-owner") }))
            .Expect(Actors.GroupOwner, HttpStatusCode.NoContent),
        .. For("POST", "/api/v1/booking-pages/{id}/bookings/{bookingId}/approve")
            .WithRoute(s => RegistrationBooking(s, "kept"))
            .WithBody(_ => JsonContent.Create(new { message = "Hello" }))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupViewer, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .Expect(Actors.CalendarEditor, HttpStatusCode.Forbidden)
            .WithRoute(s => RegistrationBooking(s, "approved-by-admin"))
            .Expect(Actors.GroupAdmin, HttpStatusCode.OK)
            .WithRoute(s => RegistrationBooking(s, "approved-by-owner"))
            .Expect(Actors.GroupOwner, HttpStatusCode.OK),
        .. For("POST", "/api/v1/booking-pages/{id}/bookings/{bookingId}/decline")
            .WithRoute(s => RegistrationBooking(s, "kept"))
            .WithBody(_ => JsonContent.Create(new { message = "Hello" }))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupViewer, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .Expect(Actors.CalendarEditor, HttpStatusCode.Forbidden)
            .WithRoute(s => RegistrationBooking(s, "declined-by-admin"))
            .Expect(Actors.GroupAdmin, HttpStatusCode.OK)
            .WithRoute(s => RegistrationBooking(s, "declined-by-owner"))
            .Expect(Actors.GroupOwner, HttpStatusCode.OK),
        .. For("GET", "/api/v1/events/{id}/registrations")
            .WithRoute(s => Route(s, "event:registration-kept"))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupViewer, HttpStatusCode.OK)
            .Expect(Actors.GroupMember, HttpStatusCode.OK)
            .Expect(Actors.CalendarEditor, HttpStatusCode.OK)
            .Expect(Actors.GroupAdmin, HttpStatusCode.OK)
            .Expect(Actors.GroupOwner, HttpStatusCode.OK),

        // App passwords for CalDAV: every user manages only their own; others' are 404.
        .. For("GET", "/api/v1/app-passwords")
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.TwoFactorPending, HttpStatusCode.Unauthorized)
            .Expect(Actors.User, HttpStatusCode.OK),
        .. For("POST", "/api/v1/app-passwords")
            .WithBody(_ => JsonContent.Create(new { name = "Phone" }))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.TwoFactorPending, HttpStatusCode.Unauthorized)
            .Expect(Actors.User, HttpStatusCode.Created),
        .. For("DELETE", "/api/v1/app-passwords/{id}")
            .WithRoute(s => Route(s, "app-password:user"))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.TwoFactorPending, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherUser, HttpStatusCode.NotFound)
            .Expect(Actors.User, HttpStatusCode.NoContent),

        // Accounts on external CalDAV servers: every user manages only their own; others' are 404. The addresses are
        // blocked ones (422 caldav_failed), so no case leaves the machine.
        .. For("GET", "/api/v1/caldav-connections")
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.TwoFactorPending, HttpStatusCode.Unauthorized)
            .Expect(Actors.User, HttpStatusCode.OK),
        .. For("POST", "/api/v1/caldav-connections")
            .WithBody(_ => JsonContent.Create(new { serverUrl = "https://127.0.0.1/", username = "u", password = "p" }))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.TwoFactorPending, HttpStatusCode.Unauthorized)
            .Expect(Actors.UnverifiedUser, HttpStatusCode.Forbidden, "email_not_verified")
            .Expect(Actors.User, HttpStatusCode.UnprocessableEntity, "caldav_failed"),
        .. For("PATCH", "/api/v1/caldav-connections/{id}")
            .WithRoute(s => Route(s, "caldav-connection:user"))
            .WithBody(_ => JsonContent.Create(new { name = "Mine" }))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.TwoFactorPending, HttpStatusCode.Unauthorized)
            .Expect(Actors.UnverifiedUser, HttpStatusCode.Forbidden, "email_not_verified")
            .Expect(Actors.OtherUser, HttpStatusCode.NotFound)
            .Expect(Actors.User, HttpStatusCode.OK),
        .. For("GET", "/api/v1/caldav-connections/{id}/calendars")
            .WithRoute(s => Route(s, "caldav-connection:user"))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.TwoFactorPending, HttpStatusCode.Unauthorized)
            .Expect(Actors.UnverifiedUser, HttpStatusCode.Forbidden, "email_not_verified")
            .Expect(Actors.OtherUser, HttpStatusCode.NotFound)
            .Expect(Actors.User, HttpStatusCode.UnprocessableEntity, "caldav_failed"),
        .. For("POST", "/api/v1/caldav-connections/{id}/links")
            .WithRoute(s => Route(s, "caldav-connection:user"))
            .WithBody(_ => JsonContent.Create(new { url = "https://127.0.0.1/x/", mode = "live_only" }))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.TwoFactorPending, HttpStatusCode.Unauthorized)
            .Expect(Actors.UnverifiedUser, HttpStatusCode.Forbidden, "email_not_verified")
            .Expect(Actors.OtherUser, HttpStatusCode.NotFound)
            .Expect(Actors.User, HttpStatusCode.UnprocessableEntity, "caldav_failed"),
        .. For("DELETE", "/api/v1/caldav-connections/{id}")
            .WithRoute(s => Route(s, "caldav-connection:user-deleted"))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.TwoFactorPending, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherUser, HttpStatusCode.NotFound)
            .Expect(Actors.User, HttpStatusCode.NoContent),
        .. For("PATCH", "/api/v1/caldav-links/{id}")
            .WithRoute(s => Route(s, "caldav-link:user"))
            .WithBody(_ => JsonContent.Create(new { sendRestricted = true }))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.TwoFactorPending, HttpStatusCode.Unauthorized)
            .Expect(Actors.UnverifiedUser, HttpStatusCode.Forbidden, "email_not_verified")
            .Expect(Actors.OtherUser, HttpStatusCode.NotFound)
            .Expect(Actors.User, HttpStatusCode.OK),
        .. For("POST", "/api/v1/caldav-links/{id}/sync")
            .WithRoute(s => Route(s, "caldav-link:user"))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.TwoFactorPending, HttpStatusCode.Unauthorized)
            .Expect(Actors.UnverifiedUser, HttpStatusCode.Forbidden, "email_not_verified")
            .Expect(Actors.OtherUser, HttpStatusCode.NotFound)
            .Expect(Actors.User, HttpStatusCode.Conflict, "conflict"),
        .. For("DELETE", "/api/v1/caldav-links/{id}")
            .WithRoute(s => Route(s, "caldav-link:user-link-deleted"))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.TwoFactorPending, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherUser, HttpStatusCode.NotFound)
            .Expect(Actors.User, HttpStatusCode.NoContent),

        // Feed links (M4): every user manages only their own; others' are 404.
        .. For("GET", "/api/v1/feed-tokens")
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.User, HttpStatusCode.OK)
            .Expect(Actors.UnverifiedUser, HttpStatusCode.OK)
            .Expect(Actors.TwoFactorPending, HttpStatusCode.Unauthorized),
        .. For("POST", "/api/v1/feed-tokens")
            .WithBody(_ => JsonContent.Create(new { scope = "aggregate" }))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.User, HttpStatusCode.Created)
            .Expect(Actors.UnverifiedUser, HttpStatusCode.Created)
            .Expect(Actors.TwoFactorPending, HttpStatusCode.Unauthorized)
            .WithBody(s => JsonContent.Create(new { scope = "calendar", calendarId = s.Get("calendar:lions") }))
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound) // a calendar feed needs a calendar the caller sees
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.Created),
        .. For("POST", "/api/v1/feed-tokens/rotate-all")
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.TwoFactorPending, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherUser, HttpStatusCode.OK), // not "user": the anonymous feed case uses their secret
        .. For("GET", "/api/v1/feed-tokens/{id}")
            .WithRoute(s => Route(s, "feed-token:user"))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.TwoFactorPending, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherUser, HttpStatusCode.NotFound)
            .Expect(Actors.User, HttpStatusCode.OK),
        .. For("PATCH", "/api/v1/feed-tokens/{id}")
            .WithRoute(s => Route(s, "feed-token:user"))
            .WithBody(_ => JsonContent.Create(new { name = "Phone" }))
            .WithHeaders(IfMatchAny)
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.TwoFactorPending, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherUser, HttpStatusCode.NotFound)
            .Expect(Actors.User, HttpStatusCode.OK),
        .. For("DELETE", "/api/v1/feed-tokens/{id}")
            .WithRoute(s => Route(s, "feed-token:user-revoked"))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.TwoFactorPending, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherUser, HttpStatusCode.NotFound)
            .Expect(Actors.User, HttpStatusCode.NoContent),
        .. For("POST", "/api/v1/feed-tokens/{id}/rotate")
            .WithRoute(s => Route(s, "feed-token:user-rotated"))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.TwoFactorPending, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherUser, HttpStatusCode.NotFound)
            .Expect(Actors.User, HttpStatusCode.OK),

        // ICS upload (M4): calendar contribute (permissions.md §4.5 "create events") and a verified email; dry runs
        // here, so no case changes the calendar.
        .. For("POST", "/api/v1/calendars/{id}/ics-upload")
            .WithRoute(LionsCalendar)
            .WithQuery("dryRun=true")
            .WithBody(_ => IcsFile())
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.UnverifiedUser, HttpStatusCode.Forbidden, "email_not_verified")
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupViewer, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupMember, HttpStatusCode.OK)
            .Expect(Actors.CalendarEditor, HttpStatusCode.OK)
            .Expect(Actors.GroupAdmin, HttpStatusCode.OK)
            .Expect(Actors.GroupOwner, HttpStatusCode.OK),

        // Share links (M4): calendar manage (permissions.md §4.5); creating needs a verified email.
        .. For("GET", "/api/v1/calendars/{id}/share-links")
            .WithRoute(LionsCalendar)
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.UnverifiedUser, HttpStatusCode.NotFound)
            .Expect(Actors.TwoFactorPending, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupViewer, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .Expect(Actors.CalendarEditor, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupAdmin, HttpStatusCode.OK)
            .Expect(Actors.GroupOwner, HttpStatusCode.OK),
        .. For("POST", "/api/v1/calendars/{id}/share-links")
            .WithRoute(LionsCalendar)
            .WithBody(_ => JsonContent.Create(new { level = "free_busy" }))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.TwoFactorPending, HttpStatusCode.Unauthorized)
            .Expect(Actors.UnverifiedUser, HttpStatusCode.Forbidden, "email_not_verified")
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupViewer, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .Expect(Actors.CalendarEditor, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupAdmin, HttpStatusCode.Created)
            .Expect(Actors.GroupOwner, HttpStatusCode.Created),
        .. For("DELETE", "/api/v1/share-links/{id}")
            .WithRoute(s => Route(s, "share-link:lions"))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.UnverifiedUser, HttpStatusCode.NotFound)
            .Expect(Actors.TwoFactorPending, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupViewer, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .Expect(Actors.CalendarEditor, HttpStatusCode.Forbidden)
            .WithRoute(s => Route(s, "share-link:lions-revoked-by-admin"))
            .Expect(Actors.GroupAdmin, HttpStatusCode.NoContent)
            .WithRoute(s => Route(s, "share-link:lions-revoked-by-owner"))
            .Expect(Actors.GroupOwner, HttpStatusCode.NoContent),

        // Admin console: 404 for everybody but admins, 403 for admins without two-factor authentication.
        .. For("GET", "/api/v1/admin/overview")
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.User, HttpStatusCode.NotFound)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.InstanceAdminWithoutTwoFactor, HttpStatusCode.Forbidden, "two_factor_required")
            .Expect(Actors.InstanceAdmin, HttpStatusCode.OK),
        .. For("GET", "/api/v1/admin/users")
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.User, HttpStatusCode.NotFound)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.InstanceAdminWithoutTwoFactor, HttpStatusCode.Forbidden, "two_factor_required")
            .Expect(Actors.InstanceAdmin, HttpStatusCode.OK),
        .. For("GET", "/api/v1/admin/users/{id}")
            .WithRoute(s => Route(s, "user:suspendable"))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.User, HttpStatusCode.NotFound)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.InstanceAdminWithoutTwoFactor, HttpStatusCode.Forbidden, "two_factor_required")
            .Expect(Actors.InstanceAdmin, HttpStatusCode.OK),
        .. For("GET", "/api/v1/admin/organizations")
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.User, HttpStatusCode.NotFound)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.InstanceAdminWithoutTwoFactor, HttpStatusCode.Forbidden, "two_factor_required")
            .Expect(Actors.InstanceAdmin, HttpStatusCode.OK),
        .. For("GET", "/api/v1/admin/organizations/{id}")
            .WithRoute(s => Route(s, "org:acme"))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.User, HttpStatusCode.NotFound)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.InstanceAdminWithoutTwoFactor, HttpStatusCode.Forbidden, "two_factor_required")
            .Expect(Actors.InstanceAdmin, HttpStatusCode.OK),
        .. For("GET", "/api/v1/admin/plan-grants")
            .WithQuery(s => $"subjectType=organization&subjectId={s.Get("org:acme")}")
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.User, HttpStatusCode.NotFound)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.InstanceAdminWithoutTwoFactor, HttpStatusCode.Forbidden, "two_factor_required")
            .Expect(Actors.InstanceAdmin, HttpStatusCode.OK),
        // The scenario runs without billing, where nothing can be given (PlanGrantTests).
        .. For("POST", "/api/v1/admin/plan-grants")
            .WithBody(s => JsonContent.Create(new { subjectType = "organization", subjectId = s.Get("org:acme") }))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.User, HttpStatusCode.NotFound)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.InstanceAdminWithoutTwoFactor, HttpStatusCode.Forbidden, "two_factor_required")
            .Expect(Actors.InstanceAdmin, HttpStatusCode.Conflict),
        .. For("DELETE", "/api/v1/admin/plan-grants/{id}")
            .WithRoute(s => Route(s, "plan-grant:acme"))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.User, HttpStatusCode.NotFound)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.InstanceAdminWithoutTwoFactor, HttpStatusCode.Forbidden, "two_factor_required")
            .Expect(Actors.InstanceAdmin, HttpStatusCode.NoContent),
        .. For("POST", "/api/v1/admin/users/{id}/suspend")
            .WithRoute(s => Route(s, "user:suspendable"))
            .WithBody(_ => JsonContent.Create(new { reason = "Spam" }))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.User, HttpStatusCode.NotFound)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.InstanceAdminWithoutTwoFactor, HttpStatusCode.Forbidden, "two_factor_required")
            .Expect(Actors.InstanceAdmin, HttpStatusCode.OK),
        .. For("POST", "/api/v1/admin/users/{id}/unsuspend")
            .WithRoute(s => Route(s, "user:suspendable"))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.User, HttpStatusCode.NotFound)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.InstanceAdminWithoutTwoFactor, HttpStatusCode.Forbidden, "two_factor_required")
            .Expect(Actors.InstanceAdmin, HttpStatusCode.OK),
        .. For("GET", "/api/v1/admin/abuse-reports")
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.User, HttpStatusCode.NotFound)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.InstanceAdminWithoutTwoFactor, HttpStatusCode.Forbidden, "two_factor_required")
            .Expect(Actors.InstanceAdmin, HttpStatusCode.OK),
        .. For("POST", "/api/v1/admin/abuse-reports/{id}/resolve")
            .WithRoute(s => Route(s, "abuse-report"))
            .WithBody(_ => JsonContent.Create(new { resolution = "dismissed" }))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.User, HttpStatusCode.NotFound)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.InstanceAdminWithoutTwoFactor, HttpStatusCode.Forbidden, "two_factor_required")
            .Expect(Actors.InstanceAdmin, HttpStatusCode.OK),
        .. For("GET", "/api/v1/admin/features")
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.User, HttpStatusCode.NotFound)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.InstanceAdminWithoutTwoFactor, HttpStatusCode.Forbidden, "two_factor_required")
            .Expect(Actors.InstanceAdmin, HttpStatusCode.OK),
        .. For("PUT", "/api/v1/admin/features/{key}")
            .WithRoute(_ => new Dictionary<string, string>(StringComparer.Ordinal) { ["key"] = "ics_import" })
            .WithBody(_ => JsonContent.Create(new { enabled = true }))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.User, HttpStatusCode.NotFound)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.InstanceAdminWithoutTwoFactor, HttpStatusCode.Forbidden, "two_factor_required")
            .Expect(Actors.InstanceAdmin, HttpStatusCode.OK),
        // ICS subscriptions (v1): calendar manage (permissions.md §4.5 "configure imports"); adding, changing and
        // syncing need a verified email. Previews of a loopback address end after authorization, without a request.
        .. For("GET", "/api/v1/calendars/{id}/ics-subscriptions")
            .WithRoute(LionsCalendar)
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.TwoFactorPending, HttpStatusCode.Unauthorized)
            .Expect(Actors.UnverifiedUser, HttpStatusCode.NotFound)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupViewer, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .Expect(Actors.CalendarEditor, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupAdmin, HttpStatusCode.OK)
            .Expect(Actors.GroupOwner, HttpStatusCode.OK),
        .. For("POST", "/api/v1/calendars/{id}/ics-subscriptions/preview")
            .WithRoute(LionsCalendar)
            .WithBody(_ => JsonContent.Create(new { url = "http://127.0.0.1/matrix.ics" }))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.TwoFactorPending, HttpStatusCode.Unauthorized)
            .Expect(Actors.UnverifiedUser, HttpStatusCode.Forbidden, "email_not_verified")
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupViewer, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .Expect(Actors.CalendarEditor, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupAdmin, HttpStatusCode.UnprocessableEntity, "ics_fetch_failed")
            .Expect(Actors.GroupOwner, HttpStatusCode.UnprocessableEntity, "ics_fetch_failed"),
        .. For("POST", "/api/v1/calendars/{id}/ics-subscriptions")
            .WithRoute(LionsCalendar)
            .WithBody(_ => JsonContent.Create(new { url = $"https://example.test/{Guid.NewGuid()}.ics" }))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.TwoFactorPending, HttpStatusCode.Unauthorized)
            .Expect(Actors.UnverifiedUser, HttpStatusCode.Forbidden, "email_not_verified")
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupViewer, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .Expect(Actors.CalendarEditor, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupAdmin, HttpStatusCode.Created)
            .Expect(Actors.GroupOwner, HttpStatusCode.Created),
        .. For("PATCH", "/api/v1/ics-subscriptions/{id}")
            .WithRoute(s => Route(s, "ics-subscription:lions"))
            .WithBody(_ => JsonContent.Create(new { name = "Matrix" }))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.TwoFactorPending, HttpStatusCode.Unauthorized)
            .Expect(Actors.UnverifiedUser, HttpStatusCode.Forbidden, "email_not_verified")
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupViewer, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .Expect(Actors.CalendarEditor, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupAdmin, HttpStatusCode.OK)
            .Expect(Actors.GroupOwner, HttpStatusCode.OK),
        .. For("POST", "/api/v1/ics-subscriptions/{id}/sync")
            .WithRoute(s => Route(s, "ics-subscription:lions"))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.TwoFactorPending, HttpStatusCode.Unauthorized)
            .Expect(Actors.UnverifiedUser, HttpStatusCode.Forbidden, "email_not_verified")
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupViewer, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .Expect(Actors.CalendarEditor, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupAdmin, HttpStatusCode.Accepted)
            .Expect(Actors.GroupOwner, HttpStatusCode.Accepted),
        .. For("DELETE", "/api/v1/ics-subscriptions/{id}")
            .WithRoute(s => Route(s, "ics-subscription:lions"))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.TwoFactorPending, HttpStatusCode.Unauthorized)
            .Expect(Actors.UnverifiedUser, HttpStatusCode.NotFound)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupViewer, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .Expect(Actors.CalendarEditor, HttpStatusCode.Forbidden)
            .WithRoute(s => Route(s, "ics-subscription:lions-removed-by-admin"))
            .Expect(Actors.GroupAdmin, HttpStatusCode.NoContent)
            .WithRoute(s => Route(s, "ics-subscription:lions-removed-by-owner"))
            .Expect(Actors.GroupOwner, HttpStatusCode.NoContent),

        // Webhooks (v1): every user manages only their own, others' are 404 (also for the calendar's owner). Writes
        // except DELETE need a verified email, watching a calendar any level on it.
        .. For("GET", "/api/v1/webhooks")
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.TwoFactorPending, HttpStatusCode.Unauthorized)
            .Expect(Actors.UnverifiedUser, HttpStatusCode.OK)
            .Expect(Actors.User, HttpStatusCode.OK),
        .. For("POST", "/api/v1/webhooks")
            .WithBody(s => JsonContent.Create(new { url = "https://example.test/hook", calendarIds = new[] { s.Get("calendar:lions") }, events = new[] { "event.created" } }))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.TwoFactorPending, HttpStatusCode.Unauthorized)
            .Expect(Actors.UnverifiedUser, HttpStatusCode.Forbidden, "email_not_verified")
            .Expect(Actors.OtherTenant, HttpStatusCode.BadRequest, "validation_failed")
            .Expect(Actors.NonMember, HttpStatusCode.BadRequest, "validation_failed")
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.Created)
            .Expect(Actors.GroupViewer, HttpStatusCode.Created),
        .. For("PATCH", "/api/v1/webhooks/{id}")
            .WithRoute(s => Route(s, "webhook:lions"))
            .WithBody(_ => JsonContent.Create(new { name = "Matrix" }))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.TwoFactorPending, HttpStatusCode.Unauthorized)
            .Expect(Actors.UnverifiedUser, HttpStatusCode.Forbidden, "email_not_verified")
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.GroupOwner, HttpStatusCode.NotFound)
            .Expect(Actors.GroupMember, HttpStatusCode.OK),
        .. For("GET", "/api/v1/webhooks/{id}/deliveries")
            .WithRoute(s => Route(s, "webhook:lions"))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.TwoFactorPending, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.GroupOwner, HttpStatusCode.NotFound)
            .Expect(Actors.GroupMember, HttpStatusCode.OK),
        .. For("POST", "/api/v1/webhooks/{id}/test")
            .WithRoute(s => Route(s, "webhook:lions"))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.TwoFactorPending, HttpStatusCode.Unauthorized)
            .Expect(Actors.UnverifiedUser, HttpStatusCode.Forbidden, "email_not_verified")
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.GroupOwner, HttpStatusCode.NotFound)
            .Expect(Actors.GroupMember, HttpStatusCode.Accepted),
        .. For("DELETE", "/api/v1/webhooks/{id}")
            .WithRoute(s => Route(s, "webhook:lions-removed"))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.TwoFactorPending, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.GroupOwner, HttpStatusCode.NotFound)
            .Expect(Actors.GroupMember, HttpStatusCode.NoContent),
        // Brands: a user's own are theirs alone (404 for everyone else), an organization's are managed by its admins and
        // owners. A calendar's managers see those of whoever pays for it.
        .. For("GET", "/api/v1/brands")
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.User, HttpStatusCode.OK),
        .. For("POST", "/api/v1/brands")
            .WithBody(_ => JsonContent.Create(new { name = "Mine" }))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.User, HttpStatusCode.Created)
            .WithBody(s => JsonContent.Create(new { name = "Acme", organizationId = s.Get("org:acme") }))
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupAdmin, HttpStatusCode.Created)
            .Expect(Actors.GroupOwner, HttpStatusCode.Created),
        .. For("GET", "/api/v1/brands/{id}")
            .WithRoute(s => Route(s, "brand:acme"))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.GroupViewer, HttpStatusCode.NotFound)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupAdmin, HttpStatusCode.OK)
            .Expect(Actors.GroupOwner, HttpStatusCode.OK),
        .. For("PUT", "/api/v1/brands/{id}")
            .WithRoute(s => Route(s, "brand:acme"))
            .WithBody(_ => JsonContent.Create(new { name = "Acme" }))
            .WithHeaders(IfMatchAny)
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.GroupViewer, HttpStatusCode.NotFound)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupAdmin, HttpStatusCode.OK)
            .Expect(Actors.GroupOwner, HttpStatusCode.OK),
        .. For("PUT", "/api/v1/brands/{id}/logo")
            .WithRoute(s => Route(s, "brand:acme"))
            .WithBody(_ => PngBody())
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.GroupViewer, HttpStatusCode.NotFound)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupAdmin, HttpStatusCode.OK)
            .Expect(Actors.GroupOwner, HttpStatusCode.OK),
        .. For("DELETE", "/api/v1/brands/{id}")
            .WithRoute(s => Route(s, "brand:acme"))
            .WithHeaders(IfMatchAny)
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.GroupViewer, HttpStatusCode.NotFound)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .WithRoute(s => Route(s, "brand:user"))
            .Expect(Actors.OtherUser, HttpStatusCode.NotFound)
            .WithRoute(s => Route(s, "brand:acme-deleted-by-admin"))
            .Expect(Actors.GroupAdmin, HttpStatusCode.NoContent)
            .WithRoute(s => Route(s, "brand:acme-deleted-by-owner"))
            .Expect(Actors.GroupOwner, HttpStatusCode.NoContent),
        .. For("DELETE", "/api/v1/brands/{id}/logo")
            .WithRoute(s => Route(s, "brand:user"))
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherUser, HttpStatusCode.NotFound)
            .Expect(Actors.User, HttpStatusCode.OK),
        .. For("GET", "/api/v1/calendars/{id}/brands")
            .WithRoute(LionsCalendar)
            .Expect(Actors.Anonymous, HttpStatusCode.Unauthorized)
            .Expect(Actors.OtherTenant, HttpStatusCode.NotFound)
            .Expect(Actors.NonMember, HttpStatusCode.NotFound)
            .Expect(Actors.CalendarFreeBusy, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupViewer, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupMember, HttpStatusCode.Forbidden)
            .Expect(Actors.CalendarEditor, HttpStatusCode.Forbidden)
            .Expect(Actors.GroupAdmin, HttpStatusCode.OK)
            .Expect(Actors.GroupOwner, HttpStatusCode.OK),
    ];

    // A property, not a field: Cases is initialized first (static initializers run in declaration order).
    private static IReadOnlyDictionary<string, string> IfMatchAny => new Dictionary<string, string>(StringComparer.Ordinal) { ["If-Match"] = "*" };

    private static IReadOnlyDictionary<string, string> Lions(MatrixScenario s) => Route(s, "group:lions");

    private static StringContent IcsFile() =>
        new("BEGIN:VCALENDAR\r\nVERSION:2.0\r\nBEGIN:VEVENT\r\nUID:matrix@example.test\r\nSUMMARY:Matrix\r\nDTSTART;VALUE=DATE:20261102\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n", System.Text.Encoding.UTF8, "text/calendar");

    private static IReadOnlyDictionary<string, string> LionsCalendar(MatrixScenario s) => Route(s, "calendar:lions");

    private static IReadOnlyDictionary<string, string> LionsEvent(MatrixScenario s) => Route(s, "event:lions");

    private static ByteArrayContent PngBody()
    {
        var content = new ByteArrayContent(Branding.BrandTests.Png(2, 2));
        content.Headers.ContentType = new("image/png");
        return content;
    }

    private static Dictionary<string, string> Occurrence(MatrixScenario s, string series, string recurrenceId) =>
        new(StringComparer.Ordinal) { ["id"] = s.Get(series), ["recurrenceId"] = recurrenceId };

    private static Dictionary<string, string> Grant(MatrixScenario s, string holder) =>
        new(StringComparer.Ordinal) { ["id"] = s.Get("calendar:lions"), ["grantId"] = s.Get($"grant:lions:{holder}") };

    private static JsonContent GrantTo(MatrixScenario s, string user) =>
        JsonContent.Create(new { principal = new { type = "user", id = s.Get("user:" + user) }, level = "read" });

    private static Dictionary<string, string> Member(MatrixScenario s, string user) =>
        new(StringComparer.Ordinal) { ["id"] = s.Get("group:lions"), ["userId"] = s.Get("user:" + user) };

    private static Dictionary<string, string> Org(MatrixScenario s, string name, string resource) =>
        new(StringComparer.Ordinal) { ["id"] = s.Get("org:acme"), [name] = s.Get(resource) };

    private static Dictionary<string, string> Route(MatrixScenario s, string resource, string name = "id") =>
        new(StringComparer.Ordinal) { [name] = s.Get(resource) };

    private static IReadOnlyDictionary<string, string> LionsBookingPage(MatrixScenario s) => Route(s, "booking-page:lions");

    private static Dictionary<string, string> LionsBookingSlug(MatrixScenario s) => Route(s, "booking-slug:lions", "slug");

    private static Dictionary<string, string> LionsBooking(MatrixScenario s, string booking) =>
        new(StringComparer.Ordinal) { ["id"] = s.Get("booking-page:lions"), ["bookingId"] = s.Get("booking:" + booking) };

    private static Dictionary<string, string> RegistrationEvent(MatrixScenario s, string name) =>
        new(StringComparer.Ordinal) { ["id"] = s.Get("booking-page:registration"), ["eventId"] = s.Get("event:registration-" + name) };

    private static Dictionary<string, string> RegistrationBooking(MatrixScenario s, string name) =>
        new(StringComparer.Ordinal) { ["id"] = s.Get("booking-page:registration"), ["bookingId"] = s.Get("booking:registration-" + name) };

    /// <summary>Settings like the seeded page's; <paramref name="calendarId"/> only when creating.</summary>
    private static JsonContent BookingPageBody(string? calendarId) => JsonContent.Create(new
    {
        calendarId,
        title = "lions",
        timeZone = "Europe/Berlin",
        durationMinutes = 60,
        weeklyHours = Enum.GetValues<NodaTime.IsoDayOfWeek>().Where(d => d != NodaTime.IsoDayOfWeek.None).Select(d => new { day = d.ToString().ToLowerInvariant(), start = "00:00", end = "24:00" }),
        fields = new[] { new { key = "plan", type = "file", label = "Plan" } },
    });

    private static AnonymousOperation Anonymous(
        string method,
        string path,
        string reason,
        Func<MatrixScenario, HttpContent?>? body = null,
        HttpStatusCode? expected = null,
        Func<MatrixScenario, IReadOnlyDictionary<string, string>>? routeValues = null,
        Func<MatrixScenario, IReadOnlyDictionary<string, string>>? headers = null,
        Func<MatrixScenario, string>? query = null) =>
        new(new ApiOperation(method, path), reason, body, expected, routeValues, headers, query);

    private static Dictionary<string, string> WebsiteLink(MatrixScenario s) =>
        new(StringComparer.Ordinal) { ["X-Share-Token"] = s.Get("share-secret:lions-website") };

    /// <summary>Starts the cases of one operation: <c>.. For("GET", "/api/v1/groups/{id}").Expect(...)</c>.</summary>
    internal static OperationCases For(string method, string path) => new(new ApiOperation(method, path));
}

/// <summary>Fluent builder for the cases of one operation; enumerate it into <see cref="AuthorizationMatrix.Cases"/>.</summary>
internal sealed class OperationCases(ApiOperation operation) : IEnumerable<MatrixCase>
{
    private readonly List<MatrixCase> _cases = [];
    private Func<MatrixScenario, IReadOnlyDictionary<string, string>>? _routeValues;
    private Func<MatrixScenario, HttpContent?>? _body;
    private IReadOnlyDictionary<string, string>? _headers;
    private Func<MatrixScenario, string>? _query;

    /// <summary>Route values for every following case, e.g. <c>s => new() { ["id"] = s.Get("group:lions") }</c>.</summary>
    public OperationCases WithRoute(Func<MatrixScenario, IReadOnlyDictionary<string, string>> routeValues)
    {
        _routeValues = routeValues;
        return this;
    }

    /// <summary>A valid request body for every following case (authorization must be checked before validation).</summary>
    public OperationCases WithBody(Func<MatrixScenario, HttpContent?> body)
    {
        _body = body;
        return this;
    }

    /// <summary>Extra request headers for every following case, e.g. <c>If-Match: *</c> for conditional updates.</summary>
    public OperationCases WithHeaders(IReadOnlyDictionary<string, string> headers)
    {
        _headers = headers;
        return this;
    }

    /// <summary>A query string (without <c>?</c>) for every following case, e.g. the required window of <c>GET /events</c>.</summary>
    public OperationCases WithQuery(string query) => WithQuery(_ => query);

    /// <summary>A query string built from the scenario (e.g. a seeded user id) for every following case.</summary>
    public OperationCases WithQuery(Func<MatrixScenario, string> query)
    {
        _query = query;
        return this;
    }

    /// <param name="code">The problem code of an error status when it is not the default of <see cref="MatrixCase.ExpectedProblemCode"/>.</param>
    public OperationCases Expect(MatrixActor actor, HttpStatusCode expected, string? code = null)
    {
        _cases.Add(new MatrixCase(operation, actor, expected, _routeValues, _body, _headers, code, _query));
        return this;
    }

    public IEnumerator<MatrixCase> GetEnumerator() => _cases.GetEnumerator();

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}
