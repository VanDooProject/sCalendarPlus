using Microsoft.EntityFrameworkCore;
using NodaTime;
using SCalendarPlus.Application.Entitlements;
using SCalendarPlus.Infrastructure.Persistence;

namespace SCalendarPlus.Infrastructure.Identity;

internal sealed class TrialReminderStore(AppDbContext db) : ITrialReminderStore
{
    public async Task<IReadOnlyList<TrialReminderRecipient>> PendingAsync(Instant createdAfter, Instant createdUntil, CancellationToken cancellationToken = default) =>
        await db.Users.AsNoTracking()
            .Where(u => u.TrialReminderSentAt == null && u.DeletedAt == null && u.SuspendedAt == null && u.EmailConfirmed
                && u.CreatedAt > createdAfter && u.CreatedAt <= createdUntil)
            .OrderBy(u => u.CreatedAt)
            .Select(u => new TrialReminderRecipient(u.Id, u.Email!, u.DisplayName, u.Locale, u.TimeZone))
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    public async Task<bool> TryMarkAsync(Guid userId, Instant now, CancellationToken cancellationToken = default) =>
        await db.Users.Where(u => u.Id == userId && u.TrialReminderSentAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.TrialReminderSentAt, now), cancellationToken).ConfigureAwait(false) == 1;
}
