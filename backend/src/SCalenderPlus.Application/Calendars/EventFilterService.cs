using Microsoft.EntityFrameworkCore;
using NodaTime;
using SCalenderPlus.Application.Common;
using SCalenderPlus.Application.Persistence;
using SCalenderPlus.Core.Calendars;
using SCalenderPlus.Core.Events;

namespace SCalenderPlus.Application.Calendars;

/// <summary>
/// The personal category filter (<c>GET/PUT /me/event-filter</c>): stored per account, so it follows the user to
/// other devices. Clients apply it to their views; names of categories that no longer exist are kept (they match
/// nothing). Not audited, like the calendar overlay.
/// </summary>
public sealed class EventFilterService(IAppDbContext db, IClock clock)
{
    public async Task<IReadOnlyList<string>> GetAsync(Guid actorId, CancellationToken cancellationToken = default) =>
        [.. (await db.EventFilters.AsNoTracking().SingleOrDefaultAsync(f => f.UserId == actorId, cancellationToken).ConfigureAwait(false))?.Categories ?? []];

    /// <param name="precondition">Checks If-Match against the current filter; throws to refuse.</param>
    public async Task<IReadOnlyList<string>> PutAsync(Guid actorId, IReadOnlyList<string> categories, Action<IReadOnlyList<string>>? precondition = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(categories);
        var row = await db.EventFilters.SingleOrDefaultAsync(f => f.UserId == actorId, cancellationToken).ConfigureAwait(false);
        precondition?.Invoke([.. row?.Categories ?? []]);

        var valid = categories.Select(c => c?.Trim() ?? string.Empty).Where(c => c.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (valid.Count > EventFilter.MaxCategories || valid.Any(c => c.Length > Event.CategoryMaxLength))
        {
            throw Validation.Failed("categories", $"At most {EventFilter.MaxCategories} categories of up to {Event.CategoryMaxLength} characters.");
        }

        var inserted = row is null;
        if (row is null)
        {
            row = new EventFilter { UserId = actorId };
            db.EventFilters.Add(row);
        }

        row.Categories = valid;
        row.UpdatedAt = clock.Now();
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException) when (inserted)
        {
            // A concurrent first PUT of the same user inserted the row meanwhile: 412 like a stale If-Match.
            throw CalendarErrors.Changed();
        }

        return valid;
    }
}
