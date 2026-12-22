using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using NodaTime;
using SCalenderPlus.Application.Jobs;
using SCalenderPlus.Application.Webhooks;
using SCalenderPlus.Core.Calendars;
using SCalenderPlus.Core.Events;
using SCalenderPlus.Core.Webhooks;
using SCalenderPlus.Infrastructure.Jobs;

namespace SCalenderPlus.Infrastructure.Webhooks;

/// <summary>
/// Queues a <see cref="WebhookFanOutJob"/> with every save that changes events (new rows of the sync log
/// <c>calendar_changes</c>, which every event change appends) or a calendar's own fields, if a webhook watches one of
/// the calendars. The job is inserted by that same save, so it exists exactly when the changes do.
/// </summary>
internal sealed class WebhookOutbox(IClock clock) : SaveChangesInterceptor
{
    private static readonly string[] _calendarFields =
    [
        nameof(Calendar.Name), nameof(Calendar.Description), nameof(Calendar.Color), nameof(Calendar.DefaultTimeZone), nameof(Calendar.FrozenAt),
    ];

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(eventData);
        if (eventData.Context is { } db)
        {
            await StageAsync(db, cancellationToken).ConfigureAwait(false);
        }

        return result;
    }

    private async Task StageAsync(DbContext db, CancellationToken cancellationToken)
    {
        var entries = db.ChangeTracker.Entries().ToList(); // detects changes

        // A save that failed and is tried again.
        foreach (var stale in entries.Where(e => e is { State: EntityState.Added, Entity: Job { Type: WebhookFanOutJob.Type } }))
        {
            stale.State = EntityState.Detached;
        }

        var changes = Changes(entries);
        if (changes.Count == 0)
        {
            return;
        }

        var ids = changes.Select(c => c.CalendarId).Distinct().ToList();
        if (!await db.Set<Webhook>().AnyAsync(w => w.DisabledAt == null && w.CalendarIds.Any(id => ids.Contains(id)), cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        var now = clock.GetCurrentInstant();
        db.Set<Job>().Add(new Job
        {
            Id = Guid.CreateVersion7(),
            Type = WebhookFanOutJob.Type,
            Payload = JsonSerializer.Serialize(new WebhookFanOutJob(now.ToDateTimeOffset(), changes), JobContext.PayloadJson),
            RunAt = now,
            MaxAttempts = EnqueueOptions.DefaultMaxAttempts,
            CreatedAt = now,
        });
    }

    private static List<WebhookChange> Changes(IReadOnlyList<EntityEntry> entries)
    {
        var created = entries.Where(e => e.State == EntityState.Added).Select(e => e.Entity).OfType<Event>().Select(e => e.Id).ToHashSet();
        var events = entries.Where(e => e.State == EntityState.Added).Select(e => e.Entity).OfType<CalendarChange>()
            .GroupBy(c => (c.CalendarId, c.EventId))
            .Select(g => new WebhookChange(
                g.Key.CalendarId,
                g.Key.EventId,
                g.Any(c => c.Change == CalendarChangeKind.Delete) ? WebhookChangeKind.Deleted
                    : created.Contains(g.Key.EventId) ? WebhookChangeKind.Created
                    : WebhookChangeKind.Updated));
        var calendars = entries.Where(e => e is { State: EntityState.Modified, Entity: Calendar } && _calendarFields.Any(f => e.Property(f).IsModified))
            .Select(e => new WebhookChange(((Calendar)e.Entity).Id, null, WebhookChangeKind.Updated));
        return [.. events, .. calendars];
    }
}
