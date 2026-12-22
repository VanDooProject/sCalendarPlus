using Microsoft.EntityFrameworkCore;
using NodaTime;
using SCalendarPlus.Application.Common;
using SCalendarPlus.Application.Errors;
using SCalendarPlus.Application.Feeds;
using SCalendarPlus.Application.Import;
using SCalendarPlus.Application.Persistence;
using SCalendarPlus.Core.CalDav;
using SCalendarPlus.Core.Events;
using SCalendarPlus.Core.Recurrence;

namespace SCalendarPlus.Application.CalDav;

/// <summary><see cref="IRemoteCalendars"/> over <see cref="CalDavClient"/>. Callers check who may use the link.</summary>
public sealed class RemoteCalendars(IAppDbContext db, CalDavClient client, ICredentialProtector protector, IClock clock) : IRemoteCalendars
{
    /// <summary>For a whole call: somebody is waiting for the answer.</summary>
    public static readonly TimeSpan TimeLimit = TimeSpan.FromSeconds(10);

    /// <summary>Most components (series and changed occurrences) of one remote event.</summary>
    private const int MaxComponents = 1000;

    public Task<RemoteBusyTimes> BusyAsync(Guid linkId, Instant windowStart, Instant windowEnd, CancellationToken cancellationToken = default) =>
        RunAsync(linkId, async (credentials, calendar, ct) =>
        {
            var busy = new List<RemoteBusyTime>();
            var complete = true;
            var budget = new ExpansionBudget(ExpansionBudget.PerWindowQuery);
            var now = clock.Now();
            foreach (var item in await client.QueryAsync(credentials, calendar, windowStart, windowEnd, ct).ConfigureAwait(false))
            {
                ct.ThrowIfCancellationRequested();
                complete &= AddBusy(item.Text!, windowStart, windowEnd, now, budget, busy);
            }

            return new RemoteBusyTimes(busy, complete && !budget.IsExhausted);
        }, cancellationToken);

    public Task<RemoteEventReference> CreateAsync(Guid linkId, RemoteEvent source, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        return RunAsync(linkId, async (credentials, calendar, ct) =>
        {
            var href = HrefFor(calendar, source.Uid);
            var result = await client.PutAsync(credentials, calendar, href, Write(source, clock.Now()), ifMatch: null, ct).ConfigureAwait(false);
            return result.Outcome == PutOutcome.Refused
                ? throw new RemoteCalendarAccessDeniedException()
                : new RemoteEventReference(href, result.ETag); // a conflict is an earlier attempt that did arrive
        }, cancellationToken);
    }

    public Task<RemoteEvent?> GetAsync(Guid linkId, string href, CancellationToken cancellationToken = default) =>
        RunAsync(linkId, async (credentials, calendar, ct) =>
        {
            if (await client.GetAsync(credentials, calendar, href, ct).ConfigureAwait(false) is not { Text: { } text } item)
            {
                return null;
            }

            var read = Read(text, clock.Now(), out var cancelled) ?? throw new RemoteCalendarUnreachableException(CalDavErrors.NotCalDav);
            return new RemoteEvent(read.Uid, read.Title, read.Description, read.Location, read.StartUtc, read.EndUtc, cancelled, item.ETag);
        }, cancellationToken);

    public Task DeleteAsync(Guid linkId, string href, CancellationToken cancellationToken = default) =>
        RunAsync(linkId, async (credentials, calendar, ct) =>
            await client.DeleteAsync(credentials, calendar, href, ifMatch: null, ct).ConfigureAwait(false)
                ? true
                : throw new RemoteCalendarAccessDeniedException(), cancellationToken);

    /// <summary>The address of an event created here: a function of its UID, so that a repeated request meets the same one.</summary>
    internal static string HrefFor(Uri calendar, string uid)
    {
        var name = string.Concat(uid.Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '@'));
        if (name != uid || name.Length is 0 or > 150)
        {
            name = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(uid)));
        }

        return $"{calendar.AbsolutePath.TrimEnd('/')}/{Uri.EscapeDataString(name)}.ics";
    }

    private async Task<T> RunAsync<T>(Guid linkId, Func<DavCredentials, Uri, CancellationToken, Task<T>> action, CancellationToken cancellationToken)
    {
        var link = await db.CalDavLinks.AsNoTracking().Include(l => l.Connection).SingleOrDefaultAsync(l => l.Id == linkId, cancellationToken).ConfigureAwait(false)
            ?? throw new AppException(ErrorCodes.NotFound, "Linked calendar not found.");
        var connection = link.Connection!;
        if (connection.NeedsReconnect || protector.Unprotect(connection.ProtectedPassword) is not { } password)
        {
            throw new RemoteCalendarAccessDeniedException();
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeLimit);
        try
        {
            return await action(new DavCredentials(connection.Username, password), new Uri(link.Url), timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new RemoteCalendarUnreachableException(CalDavErrors.Timeout);
        }
    }

    /// <returns>False when some of it could not be read.</returns>
    private static bool AddBusy(string text, Instant from, Instant to, Instant now, ExpansionBudget budget, List<RemoteBusyTime> busy)
    {
        if (Read(text, now, out var cancelled) is not { } ev)
        {
            return cancelled;
        }

        if (cancelled)
        {
            return true;
        }

        if (!ev.IsSeries)
        {
            if (ev.Transparency == EventTransparency.Opaque && ev.StartUtc < to && ev.EndUtc > from)
            {
                busy.Add(Busy(ev.Uid, ev.Times));
            }

            return true;
        }

        var occurrences = ev.Occurrences(from, to, budget: budget);
        busy.AddRange(occurrences.Items
            .Where(o => o.Transparency == EventTransparency.Opaque && o.Status != EventStatus.Cancelled)
            .Select(o => Busy(ev.Uid, o.Times)));
        return !occurrences.Truncated;
    }

    private static RemoteBusyTime Busy(string uid, EventTimes times) => times.AllDay
        ? new RemoteBusyTime(uid, null, null, times.StartDate, times.EndDate)
        : new RemoteBusyTime(uid, times.StartUtc, times.EndUtc);

    /// <summary>The event (or series) in the text; null when it cannot be read, or is cancelled as a whole.</summary>
    private static Event? Read(string text, Instant now, out bool cancelled)
    {
        cancelled = false;
        if (IcsReader.Read(text, MaxComponents, out _, out _) is not { } roots)
        {
            return null;
        }

        var master = roots.SelectMany(r => r.Components).FirstOrDefault(c => c.Name == "VEVENT" && c.First("RECURRENCE-ID") is null);
        cancelled = string.Equals(master?.First("STATUS")?.Value.Trim(), "CANCELLED", StringComparison.OrdinalIgnoreCase);
        if (cancelled)
        {
            master!.Properties.RemoveAll(p => p.Name == "STATUS"); // the import skips cancelled events
        }

        var plan = IcsImportPlanner.Plan(roots, DateTimeZone.Utc, Guid.Empty, Guid.Empty, now);
        return plan.Items is [{ Event: { } ev }] ? ev : null;
    }

    private static string Write(RemoteEvent source, Instant now)
    {
        var writer = new IcsWriter();
        writer.Begin("VCALENDAR").Raw("VERSION", "2.0").Raw("PRODID", FeedRenderer.ProductId)
            .Begin("VEVENT")
            .Text("UID", source.Uid)
            .Utc("DTSTAMP", now)
            .Utc("DTSTART", source.Start)
            .Utc("DTEND", source.End)
            .Text("SUMMARY", source.Title);
        if (!string.IsNullOrEmpty(source.Description))
        {
            writer.Text("DESCRIPTION", source.Description);
        }

        if (!string.IsNullOrEmpty(source.Location))
        {
            writer.Text("LOCATION", source.Location);
        }

        return writer.End("VEVENT").End("VCALENDAR").ToString();
    }
}
