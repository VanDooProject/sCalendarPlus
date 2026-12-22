using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NodaTime;
using SCalendarPlus.Application.Email;
using SCalendarPlus.Application.Jobs;
using SCalendarPlus.Application.Notifications;
using SCalendarPlus.Application.Persistence;
using SCalendarPlus.Application.Reminders;
using SCalendarPlus.Application.Users;
using SCalendarPlus.Core.Notifications;

namespace SCalendarPlus.Application.Push;

/// <summary>What the service worker shows (<c>frontend/app/public/push-sw.js</c>).</summary>
/// <param name="Url">Path of the web app that a click opens.</param>
public sealed record PushContent(string Title, string Body, string? Url);

/// <summary>Payload of <c>push.send</c>. The browser is looked up when sending, so turning notifications off stops queued ones.</summary>
internal sealed record PushMessage(Guid SubscriptionId, PushContent Content, int TtlSeconds);

/// <summary>Browsers with notifications turned on, unless the user turned the type off; nothing without VAPID keys.</summary>
internal sealed class PushNotificationChannel(IAppDbContext db, IJobScheduler jobs, IOptions<WebPushOptions> options) : INotificationChannel
{
    /// <summary>About five minutes: a late reminder is of no use, and everything is in the app's list as well.</summary>
    public const int MaxAttempts = 4;

    // Even with three bytes per character well below WebPushCrypto.MaxPayloadLength.
    private const int TitleMaxLength = 200;
    private const int BodyMaxLength = 600;

    /// <summary>Digests are too long for a system notification.</summary>
    public static bool Covers(NotificationType type) => type != NotificationType.Digest;

    public async Task QueueAsync(
        IReadOnlyCollection<UserSummary> users,
        NotificationType type,
        Func<UserSummary, EmailTemplate> render,
        NotificationSubject? subject,
        CancellationToken cancellationToken)
    {
        if (!options.Value.Enabled || !Covers(type))
        {
            return;
        }

        var ids = users.Select(u => u.Id).ToList();
        var subscriptions = await db.PushSubscriptions.AsNoTracking()
            .Where(s => ids.Contains(s.UserId))
            .Select(s => new { s.Id, s.UserId })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        if (subscriptions.Count == 0)
        {
            return;
        }

        var preferences = await db.NotificationPreferences.AsNoTracking()
            .Where(p => ids.Contains(p.UserId))
            .ToDictionaryAsync(p => p.UserId, cancellationToken).ConfigureAwait(false);
        var ttl = type == NotificationType.EventReminder ? Duration.FromHours(1) : Duration.FromDays(1);
        foreach (var browsers in subscriptions.GroupBy(s => s.UserId))
        {
            if (preferences.TryGetValue(browsers.Key, out var wanted) && !wanted.WantsPush(type))
            {
                continue;
            }

            var user = users.First(u => u.Id == browsers.Key);
            var template = render(user).OutsideApp(ReminderNotice.IsGerman(user));
            var content = new PushContent(
                Cut(template.Subject, TitleMaxLength),
                Cut(string.Join('\n', template.Paragraphs), BodyMaxLength),
                template.Action?.Url.PathAndQuery);
            foreach (var browser in browsers)
            {
                jobs.Enqueue(SendPushJobHandler.JobType, new PushMessage(browser.Id, content, (int)ttl.TotalSeconds), new EnqueueOptions(MaxAttempts: MaxAttempts));
            }
        }
    }

    private static string Cut(string value, int length)
    {
        if (value.Length <= length)
        {
            return value;
        }

        var end = char.IsHighSurrogate(value[length - 2]) ? length - 2 : length - 1;
        return string.Concat(value.AsSpan(0, end), "…");
    }
}

/// <summary>Worker side of <see cref="PushNotificationChannel"/>.</summary>
internal sealed class SendPushJobHandler(IAppDbContext db, IWebPushClient client, IOptions<WebPushOptions> options) : JobHandler<PushMessage>
{
    public const string JobType = "push.send";

    /// <summary>Umlauts and emoji as they are; the payload is not HTML.</summary>
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public override string Type => JobType;

    protected override async Task HandleAsync(PushMessage payload, JobContext context, CancellationToken cancellationToken)
    {
        if (!options.Value.Enabled
            || await db.PushSubscriptions.AsNoTracking().SingleOrDefaultAsync(s => s.Id == payload.SubscriptionId, cancellationToken).ConfigureAwait(false) is not { } subscription)
        {
            return;
        }

        try
        {
            var content = JsonSerializer.SerializeToUtf8Bytes(payload.Content, _json);
            if (!await client.SendAsync(subscription, content, Duration.FromSeconds(payload.TtlSeconds), cancellationToken).ConfigureAwait(false))
            {
                await db.PushSubscriptions.Where(s => s.Id == subscription.Id).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (WebPushException exception) when (exception.IsPermanent)
        {
            throw new PermanentJobFailureException(exception.Message, exception);
        }
    }
}
