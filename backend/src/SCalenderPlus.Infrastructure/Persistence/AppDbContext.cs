using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using SCalenderPlus.Application.Persistence;
using SCalenderPlus.Core.Administration;
using SCalenderPlus.Core.Billing;
using SCalenderPlus.Core.Bookings;
using SCalenderPlus.Core.Branding;
using SCalenderPlus.Core.CalDav;
using SCalenderPlus.Core.Calendars;
using SCalenderPlus.Core.Events;
using SCalenderPlus.Core.Feeds;
using SCalenderPlus.Core.Groups;
using SCalenderPlus.Core.Notifications;
using SCalenderPlus.Core.Organizations;
using SCalenderPlus.Core.Users;
using SCalenderPlus.Core.Webhooks;
using SCalenderPlus.Core.WebImport;
using SCalenderPlus.Infrastructure.Identity;

namespace SCalenderPlus.Infrastructure.Persistence;

/// <summary>
/// The system of record (PostgreSQL). Tables use snake_case names; instants map to <c>timestamptz</c>
/// via NodaTime. Includes the ASP.NET Core Identity user tables (<c>users</c>, <c>user_claims</c>,
/// <c>user_logins</c>, <c>user_tokens</c>, <c>user_passkeys</c>, <c>user_sessions</c>; no Identity roles: roles are per group). See docs/architecture/data-model.md.
/// </summary>
public sealed class AppDbContext(DbContextOptions<AppDbContext> options)
    : IdentityUserContext<AppUser, Guid>(options), IDataProtectionKeyContext, IAppDbContext
{
    /// <summary>ASP.NET Core Data Protection key ring shared by every api and worker replica (<c>data_protection_keys</c>).</summary>
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

    public DbSet<UserSession> UserSessions => Set<UserSession>();

    public DbSet<ApiToken> ApiTokens => Set<ApiToken>();

    public DbSet<Group> Groups => Set<Group>();

    public DbSet<GroupMember> GroupMembers => Set<GroupMember>();

    public DbSet<GroupInvite> GroupInvites => Set<GroupInvite>();

    public DbSet<Calendar> Calendars => Set<Calendar>();

    public DbSet<CalendarGrantEntry> CalendarGrants => Set<CalendarGrantEntry>();

    public DbSet<CalendarPrefs> CalendarPrefs => Set<CalendarPrefs>();

    public DbSet<EventFilter> EventFilters => Set<EventFilter>();

    public DbSet<Event> Events => Set<Event>();

    public DbSet<CalendarChange> CalendarChanges => Set<CalendarChange>();

    public DbSet<EventRevision> EventRevisions => Set<EventRevision>();

    public DbSet<EventOverrideEntry> EventOverrides => Set<EventOverrideEntry>();

    public DbSet<EventReminder> EventReminders => Set<EventReminder>();

    public DbSet<EventAttendee> EventAttendees => Set<EventAttendee>();

    public DbSet<EventExceptionEntry> EventExceptions => Set<EventExceptionEntry>();

    public DbSet<BookingPage> BookingPages => Set<BookingPage>();

    public DbSet<BookingBusyCalendar> BookingBusyCalendars => Set<BookingBusyCalendar>();

    public DbSet<Booking> Bookings => Set<Booking>();

    public DbSet<BookingPageEvent> BookingPageEvents => Set<BookingPageEvent>();

    public DbSet<BookingFile> BookingFiles => Set<BookingFile>();

    public DbSet<Organization> Organizations => Set<Organization>();

    public DbSet<OrganizationMember> OrganizationMembers => Set<OrganizationMember>();

    public DbSet<BillingCustomer> BillingCustomers => Set<BillingCustomer>();

    public DbSet<Subscription> Subscriptions => Set<Subscription>();

    public DbSet<PlanGrant> PlanGrants => Set<PlanGrant>();

    public DbSet<ProcessedBillingEvent> BillingEvents => Set<ProcessedBillingEvent>();

    public DbSet<ShareLink> ShareLinks => Set<ShareLink>();


    public DbSet<FeedToken> FeedTokens => Set<FeedToken>();

    public DbSet<AbuseReport> AbuseReports => Set<AbuseReport>();

    public DbSet<FeatureFlag> FeatureFlags => Set<FeatureFlag>();

    public DbSet<IcsSubscription> IcsSubscriptions => Set<IcsSubscription>();

    public DbSet<TelegramLink> TelegramLinks => Set<TelegramLink>();

    public DbSet<WebImportSource> WebImportSources => Set<WebImportSource>();

    public DbSet<ImportApprover> ImportApprovers => Set<ImportApprover>();

    public DbSet<ImportRun> ImportRuns => Set<ImportRun>();

    public DbSet<ImportItem> ImportItems => Set<ImportItem>();

    public DbSet<ImportCandidate> ImportCandidates => Set<ImportCandidate>();

    public DbSet<PushSubscription> PushSubscriptions => Set<PushSubscription>();

    public DbSet<DataExport> DataExports => Set<DataExport>();

    public DbSet<Notification> Notifications => Set<Notification>();

    public DbSet<NotificationPreferences> NotificationPreferences => Set<NotificationPreferences>();

    public DbSet<AppPassword> AppPasswords => Set<AppPassword>();

    public DbSet<CalDavResource> CalDavResources => Set<CalDavResource>();

    public DbSet<EventAlarms> EventAlarms => Set<EventAlarms>();

    public DbSet<CalDavConnection> CalDavConnections => Set<CalDavConnection>();

    public DbSet<CalDavLink> CalDavLinks => Set<CalDavLink>();

    public DbSet<CalDavLinkedEvent> CalDavLinkedEvents => Set<CalDavLinkedEvent>();

    public void StopTracking() => ChangeTracker.Clear();

    public DbSet<Webhook> Webhooks => Set<Webhook>();

    public DbSet<WebhookDelivery> WebhookDeliveries => Set<WebhookDelivery>();

    public DbSet<Brand> Brands => Set<Brand>();

    public DbSet<BrandLogo> BrandLogos => Set<BrandLogo>();

    public async Task<T> InTransactionAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);
        if (Database.CurrentTransaction is not null)
        {
            return await operation(cancellationToken).ConfigureAwait(false);
        }

        var transaction = await Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            var result = await operation(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return result;
        }
    }

    public async Task LockAsync(Guid key, CancellationToken cancellationToken = default)
    {
        if (Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Advisory locks are transaction-scoped: call LockAsync inside InTransactionAsync.");
        }

        var name = key.ToString();
        await Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({name}, 0))", cancellationToken).ConfigureAwait(false);
    }

    public async Task LockRowsAsync(LockedTable table, IReadOnlyCollection<Guid> ids, bool exclusive, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        if (Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Row locks are transaction-scoped: call LockRowsAsync inside InTransactionAsync.");
        }

        if (ids.Count == 0)
        {
            return;
        }

        var idList = ids.Distinct().ToArray();
        FormattableString sql = (table, exclusive) switch
        {
            (LockedTable.Calendars, false) => $"SELECT 1 FROM calendars WHERE id = ANY({idList}) ORDER BY id FOR SHARE",
            (LockedTable.Calendars, true) => $"SELECT 1 FROM calendars WHERE id = ANY({idList}) ORDER BY id FOR NO KEY UPDATE",
            (LockedTable.Groups, false) => $"SELECT 1 FROM groups WHERE id = ANY({idList}) ORDER BY id FOR SHARE",
            (LockedTable.Groups, true) => $"SELECT 1 FROM groups WHERE id = ANY({idList}) ORDER BY id FOR NO KEY UPDATE",
            (LockedTable.Users, false) => $"SELECT 1 FROM users WHERE id = ANY({idList}) ORDER BY id FOR SHARE",
            (LockedTable.Users, true) => $"SELECT 1 FROM users WHERE id = ANY({idList}) ORDER BY id FOR NO KEY UPDATE",
            (LockedTable.Events, true) => $"SELECT 1 FROM events WHERE id = ANY({idList}) ORDER BY id FOR NO KEY UPDATE",
            _ => throw new ArgumentOutOfRangeException(nameof(table), table, "Unknown table."),
        };
        await Database.ExecuteSqlAsync(sql, cancellationToken).ConfigureAwait(false);
    }

    public async Task<ChangeHorizon> ChangeHorizonAsync(CancellationToken cancellationToken = default)
    {
        // As bigint: EF has no mapping for oid and xid8 columns of a raw query. Transaction numbers never get that large.
        var row = await Database.SqlQuery<HorizonRow>(
            $"SELECT oid::bigint AS database_id, pg_snapshot_xmin(pg_current_snapshot())::text::bigint AS xid FROM pg_database WHERE datname = current_database()")
            .SingleAsync(cancellationToken).ConfigureAwait(false);
        return new ChangeHorizon((uint)row.DatabaseId, (ulong)row.Xid);
    }

    private sealed record HorizonRow(long DatabaseId, long Xid);

    protected override void OnModelCreating(ModelBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        base.OnModelCreating(builder);
        builder.HasPostgresExtension("btree_gist"); // GiST (calendar_id, occurs_range) of events
        builder.HasPostgresExtension("unaccent"); // full-text search of events (functions and indexes: migration AddEventSearch)
        builder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);
    }
}
