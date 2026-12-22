using Microsoft.EntityFrameworkCore;
using SCalendarPlus.Core.Administration;
using SCalendarPlus.Core.Billing;
using SCalendarPlus.Core.Bookings;
using SCalendarPlus.Core.Branding;
using SCalendarPlus.Core.CalDav;
using SCalendarPlus.Core.Calendars;
using SCalendarPlus.Core.Events;
using SCalendarPlus.Core.Feeds;
using SCalendarPlus.Core.Groups;
using SCalendarPlus.Core.Notifications;
using SCalendarPlus.Core.Organizations;
using SCalendarPlus.Core.Users;
using SCalendarPlus.Core.Webhooks;
using SCalendarPlus.Core.WebImport;

namespace SCalendarPlus.Application.Persistence;

/// <summary>
/// The unit of work of a use case (implemented by the EF Core <c>AppDbContext</c>): changes staged by
/// services such as <c>IJobScheduler.Enqueue</c> or <c>IAuditLog.Record</c> are committed together, in one
/// transaction, by <see cref="SaveChangesAsync"/>. Entity sets are added here as the domain grows.
/// </summary>
public interface IAppDbContext
{
    /// <summary>Personal access tokens (<c>api_tokens</c>); used only by <c>Accounts.ApiTokenService</c>.</summary>
    DbSet<ApiToken> ApiTokens { get; }

    DbSet<Group> Groups { get; }

    DbSet<GroupMember> GroupMembers { get; }

    DbSet<GroupInvite> GroupInvites { get; }

    DbSet<Calendar> Calendars { get; }

    DbSet<CalendarGrantEntry> CalendarGrants { get; }

    /// <summary>Personal overlays of calendars (<c>user_calendar_prefs</c>): hidden, color.</summary>
    DbSet<CalendarPrefs> CalendarPrefs { get; }

    /// <summary>Personal category filters (<c>user_event_filters</c>).</summary>
    DbSet<EventFilter> EventFilters { get; }

    /// <summary>
    /// Events: read only through <c>Events.EventQueryService</c> (permission-aware) and added only through
    /// <c>Events.EventWriter</c> — an architecture test forbids every other use (tenant isolation, permissions.md §8).
    /// </summary>
    DbSet<Event> Events { get; }

    /// <summary>
    /// Modified and cancelled occurrences of series (<c>event_exceptions</c>): event data like <see cref="Events"/>,
    /// so the same rule applies — only <c>Events.EventQueryService</c> and <c>Events.EventWriter</c> use it.
    /// </summary>
    DbSet<EventExceptionEntry> EventExceptions { get; }

    /// <summary>The sync log (<c>calendar_changes</c>), appended by <c>Events.EventWriter</c>.</summary>
    DbSet<CalendarChange> CalendarChanges { get; }

    /// <summary>Earlier versions of events (<c>event_revisions</c>), appended by <c>Events.EventWriter</c>; read only after a level check on the event.</summary>
    DbSet<EventRevision> EventRevisions { get; }

    /// <summary>Event permission overrides (<c>event_overrides</c>), changed only by the override use cases and the membership lifecycle.</summary>
    DbSet<EventOverrideEntry> EventOverrides { get; }

    /// <summary>Public appointment pages (<c>booking_pages</c>).</summary>
    DbSet<BookingPage> BookingPages { get; }

    /// <summary>Additional calendars that block a page's slots.</summary>
    DbSet<BookingBusyCalendar> BookingBusyCalendars { get; }

    /// <summary>Appointments with the guests' answers (<c>bookings</c>).</summary>
    DbSet<Booking> Bookings { get; }

    /// <summary>The events guests register for on booking pages of kind <c>event</c>.</summary>
    DbSet<BookingPageEvent> BookingPageEvents { get; }

    /// <summary>Files guests uploaded (<c>booking_files</c>); the content is in the object storage.</summary>
    DbSet<BookingFile> BookingFiles { get; }

    DbSet<Organization> Organizations { get; }

    DbSet<OrganizationMember> OrganizationMembers { get; }

    /// <summary>Billing accounts at the payment provider (<c>billing_customers</c>).</summary>
    DbSet<BillingCustomer> BillingCustomers { get; }

    /// <summary>Mirrored subscriptions, written only by <c>Billing.SubscriptionSync</c>.</summary>
    DbSet<Subscription> Subscriptions { get; }

    /// <summary>Plans given by admins (<c>plan_grants</c>), written only by <c>Billing.PlanGrantService</c>.</summary>
    DbSet<PlanGrant> PlanGrants { get; }

    /// <summary>Processed webhook events of the payment provider (<c>billing_events</c>).</summary>
    DbSet<ProcessedBillingEvent> BillingEvents { get; }

    /// <summary>Personal reminders (<c>event_reminders</c>).</summary>
    DbSet<EventReminder> EventReminders { get; }

    /// <summary>Anonymous share links of calendars (<c>share_links</c>): only the hash of the secret is stored.</summary>
    DbSet<ShareLink> ShareLinks { get; }


    /// <summary>Personal iCal feed tokens (<c>feed_tokens</c>): only the hash of the secret is stored.</summary>
    DbSet<FeedToken> FeedTokens { get; }

    /// <summary>Reports about public share links (<c>abuse_reports</c>).</summary>
    DbSet<AbuseReport> AbuseReports { get; }

    /// <summary>Switches set by admins (<c>feature_flags</c>); read through <c>FeatureFlagService</c>.</summary>
    DbSet<FeatureFlag> FeatureFlags { get; }

    /// <summary>External calendars that calendars subscribe to (<c>ics_subscriptions</c>).</summary>
    DbSet<IcsSubscription> IcsSubscriptions { get; }

    /// <summary>Invited users and their answers (<c>event_attendees</c>).</summary>
    DbSet<EventAttendee> EventAttendees { get; }

    /// <summary>Linked Telegram chats and per-type settings (<c>telegram_links</c>).</summary>
    DbSet<TelegramLink> TelegramLinks { get; }

    /// <summary>Web pages events are imported from (<c>web_import_sources</c>).</summary>
    DbSet<WebImportSource> WebImportSources { get; }

    DbSet<ImportApprover> ImportApprovers { get; }

    DbSet<ImportRun> ImportRuns { get; }

    /// <summary>Which event came from which entry of a source (<c>web_import_items</c>).</summary>
    DbSet<ImportItem> ImportItems { get; }

    /// <summary>Imported entries waiting for (or decided by) an approver (<c>web_import_candidates</c>).</summary>
    DbSet<ImportCandidate> ImportCandidates { get; }

    /// <summary>Browsers with notifications turned on (<c>push_subscriptions</c>).</summary>
    DbSet<PushSubscription> PushSubscriptions { get; }

    /// <summary>The app's notification list (<c>notifications</c>).</summary>
    DbSet<Notification> Notifications { get; }

    /// <summary>Notification types turned off per user (<c>notification_preferences</c>).</summary>
    DbSet<NotificationPreferences> NotificationPreferences { get; }

    /// <summary>Per-device credentials of CalDAV clients (<c>app_passwords</c>).</summary>
    DbSet<AppPassword> AppPasswords { get; }

    /// <summary>Resource names chosen by CalDAV clients (<c>caldav_resources</c>).</summary>
    DbSet<CalDavResource> CalDavResources { get; }

    /// <summary>Personal reminders set in CalDAV clients (<c>event_alarms</c>).</summary>
    DbSet<EventAlarms> EventAlarms { get; }

    /// <summary>Accounts on external CalDAV servers (<c>caldav_connections</c>), with encrypted passwords.</summary>
    DbSet<CalDavConnection> CalDavConnections { get; }

    /// <summary>Remote calendars that are synced or used live (<c>caldav_links</c>).</summary>
    DbSet<CalDavLink> CalDavLinks { get; }

    /// <summary>Remote events of synced links (<c>caldav_linked_events</c>).</summary>
    DbSet<CalDavLinkedEvent> CalDavLinkedEvents { get; }

    /// <summary>Personal data exports (<c>data_exports</c>), one per user.</summary>
    DbSet<DataExport> DataExports { get; }

    /// <summary>Users' webhooks (<c>webhooks</c>).</summary>
    DbSet<Webhook> Webhooks { get; }

    /// <summary>Messages to webhooks, waiting or done (the delivery log).</summary>
    DbSet<WebhookDelivery> WebhookDeliveries { get; }

    /// <summary>Customers' own brands (<c>brands</c>), changed only by <c>Branding.BrandService</c>.</summary>
    DbSet<Brand> Brands { get; }

    /// <summary>The brands' logos, apart so that reading a brand does not load them.</summary>
    DbSet<BrandLogo> BrandLogos { get; }

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Stops tracking everything loaded or staged so far, for long jobs that save item by item: otherwise every save
    /// looks through all earlier items, and a failed one is tried again with the next.
    /// </summary>
    void StopTracking();

    /// <summary>
    /// Runs <paramref name="operation"/> in one database transaction, for use cases whose collaborators save on
    /// their own (e.g. ASP.NET Core Identity's user manager): every <see cref="SaveChangesAsync"/> inside commits
    /// only when the operation completes; an exception rolls all of them back.
    /// </summary>
    Task<T> InTransactionAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken cancellationToken = default);

    /// <summary>
    /// Takes a transaction-scoped exclusive lock on <paramref name="key"/> (PostgreSQL advisory lock, released at
    /// commit or rollback): serializes check-then-insert sequences such as plan-limit counts. Call it inside
    /// <see cref="InTransactionAsync"/>.
    /// </summary>
    Task LockAsync(Guid key, CancellationToken cancellationToken = default);


    /// <summary>
    /// Locks the existing rows <paramref name="ids"/> of <paramref name="table"/> until the commit or rollback, in id
    /// order: exclusively (<c>FOR NO KEY UPDATE</c>, the lock of an <c>UPDATE</c>) or shared (<c>FOR SHARE</c>). Call it
    /// inside <see cref="InTransactionAsync"/>, before reading what the lock protects; use cases go through
    /// <c>Calendars.AccessFence</c>, which keeps the lock order.
    /// </summary>
    Task LockRowsAsync(LockedTable table, IReadOnlyCollection<Guid> ids, bool exclusive, CancellationToken cancellationToken = default);

    /// <summary>
    /// The end of the readable sync log: every <see cref="CalendarChange"/> with a smaller <see cref="CalendarChange.Xid"/>
    /// is committed (or rolled back). <c>DatabaseId</c> tells databases of one server apart (a restored backup has
    /// another one), since transaction numbers mean nothing across them.
    /// </summary>
    Task<ChangeHorizon> ChangeHorizonAsync(CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="IAppDbContext.ChangeHorizonAsync"/>
public sealed record ChangeHorizon(uint DatabaseId, ulong Xid);

/// <summary>The tables whose rows fence access (<see cref="IAppDbContext.LockRowsAsync"/>).</summary>
public enum LockedTable
{
    Calendars,
    Groups,
    Users,

    /// <summary>Exclusive only, after the access locks: numbers the revisions of an event one after another.</summary>
    Events,
}
