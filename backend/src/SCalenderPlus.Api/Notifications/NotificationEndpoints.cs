using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using SCalenderPlus.Api.Auth;
using SCalenderPlus.Api.Hosting;
using SCalenderPlus.Application.Common;
using SCalenderPlus.Application.Notifications;
using SCalenderPlus.Application.Telegram;
using SCalenderPlus.Core.Notifications;

namespace SCalenderPlus.Api.Notifications;

/// <summary>
/// <c>/api/v1/me/notifications</c> and <c>/api/v1/me/telegram/*</c>: the caller's notification settings and linked
/// Telegram chat (<see cref="TelegramLinkService"/>), plus the anonymous webhook Telegram calls.
/// </summary>
internal static class NotificationEndpoints
{
    public const string Tag = "Notifications";

    private const string ETagSource = "GET /api/v1/me/notifications";

    public static RouteGroupBuilder MapNotificationEndpoints(this RouteGroupBuilder v1)
    {
        var me = v1.MapGroup("/me").WithTags(Tag);
        me.MapGet("/notifications", GetAsync).WithName("GetNotificationSettings")
            .WithSummary("My notification settings and linked Telegram chat (with ETag)")
            .WithDescription("telegram.available: the instance has a Telegram bot. The ETag does not cover the chat.");
        me.MapPatch("/notifications", UpdateAsync).WithName("UpdateNotificationSettings")
            .WithSummary("Change which notification types arrive by email, in Telegram and in my browsers (requires If-Match)")
            .WithDescription("Only the listed types change. telegram: on, silent (no sound) or off. email, push: true or false. digest: off, daily (not on Free: 402 feature_not_in_plan) or weekly.");
        me.MapPost("/telegram/link", CreateLinkAsync).WithName("CreateTelegramLink")
            .WithSummary("One-time links that connect a Telegram chat")
            .WithDescription("Valid for 15 minutes; a new one replaces the previous one. Opening a link in Telegram links the chat (GET /me/notifications then says linked) and replaces the chat linked before. No bot on the instance: 409 conflict; Telegram unreachable: 503 service_unavailable.");
        me.MapDelete("/telegram/link", UnlinkAsync).WithName("DeleteTelegramLink")
            .WithSummary("Unlink the Telegram chat (idempotent)");
        me.MapPost("/telegram/test", TestAsync).WithName("SendTelegramTest")
            .WithSummary("Send a test message to the linked chat")
            .WithDescription("Queued, so it arrives a moment later. No linked chat: 409 conflict.");
        me.MapPushSubscriptionEndpoints();
        v1.MapNotificationListEndpoints();
        v1.MapTelegramWebhook();
        return v1;
    }

    private static async Task<Ok<NotificationSettingsResponse>> GetAsync(ClaimsPrincipal principal, NotificationSettingsService settings, HttpResponse response, CancellationToken cancellationToken)
    {
        var view = NotificationSettingsResponse.From(await settings.GetAsync(principal.UserId(), cancellationToken).ConfigureAwait(false));
        response.Headers.ETag = view.ETag();
        return TypedResults.Ok(view);
    }

    private static async Task<Ok<NotificationSettingsResponse>> UpdateAsync(
        UpdateNotificationSettingsRequest request,
        [FromHeader(Name = "If-Match")] string? ifMatch,
        ClaimsPrincipal principal,
        NotificationSettingsService settings,
        HttpResponse response,
        CancellationToken cancellationToken)
    {
        var digest = request.Digest is null ? (DigestFrequency?)null
            : DigestFrequencies.TryParse(request.Digest, out var frequency) ? frequency
            : throw Validation.Failed("digest", "Use off, daily or weekly.");
        var changes = (request.Types ?? []).Select(t => new NotificationTypeChange(
            NotificationTypes.TryParse(t.Type, out var type)
                ? type
                : throw Validation.Failed("types", $"Use one of: {string.Join(", ", NotificationTypes.All.Select(NotificationTypes.Format))}."),
            t.Telegram is null ? null : TelegramModes.TryParse(t.Telegram, out var mode) ? mode : throw Validation.Failed("types", "Use on, silent or off."),
            t.Email,
            t.Push)).ToList();
        var view = NotificationSettingsResponse.From(await settings.UpdateAsync(
            principal.UserId(),
            changes,
            digest,
            current => ETags.Require(ifMatch, NotificationSettingsResponse.From(current).ETag(), ETagSource),
            cancellationToken).ConfigureAwait(false));
        response.Headers.ETag = view.ETag();
        return TypedResults.Ok(view);
    }

    private static async Task<Ok<TelegramLinkResponse>> CreateLinkAsync(ClaimsPrincipal principal, TelegramLinkService telegram, CancellationToken cancellationToken)
    {
        var link = await telegram.CreateLinkAsync(principal.UserId(), cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(new TelegramLinkResponse(link.Url.AbsoluteUri, link.GroupUrl.AbsoluteUri, link.Command, link.BotUsername, link.ExpiresAt.ToDateTimeOffset()));
    }

    private static async Task<NoContent> UnlinkAsync(ClaimsPrincipal principal, TelegramLinkService telegram, CancellationToken cancellationToken)
    {
        await telegram.UnlinkAsync(principal.UserId(), cancellationToken).ConfigureAwait(false);
        return TypedResults.NoContent();
    }

    private static async Task<Accepted> TestAsync(ClaimsPrincipal principal, TelegramLinkService telegram, CancellationToken cancellationToken)
    {
        await telegram.SendTestAsync(principal.UserId(), cancellationToken).ConfigureAwait(false);
        return TypedResults.Accepted((string?)null);
    }
}

/// <param name="Digest"><c>off</c>, <c>daily</c> or <c>weekly</c> (Mondays), at 06:00 in my time zone.</param>
public sealed record NotificationSettingsResponse(TelegramStatusResponse Telegram, PushStatusResponse Push, IReadOnlyList<NotificationTypeResponse> Types, string Digest)
{
    public static NotificationSettingsResponse From(NotificationSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var telegram = settings.Telegram;
        return new NotificationSettingsResponse(
            new TelegramStatusResponse(telegram.Available, telegram.Linked, telegram.ChatName, telegram.LinkedAt?.ToDateTimeOffset()),
            new PushStatusResponse(settings.PushKey),
            [.. settings.Types.Select(t => new NotificationTypeResponse(NotificationTypes.Format(t.Type), TelegramModes.Format(t.Telegram), t.Email, t.Push))],
            DigestFrequencies.Format(settings.Digest));
    }

    /// <summary>Not of the chat: linking one meanwhile must not make a change of the settings stale.</summary>
    internal string ETag() => ETags.Of(new { Types, Digest });
}

/// <param name="Available">The instance has a Telegram bot, so a chat can be linked.</param>
/// <param name="ChatName">User name or group title of the linked chat.</param>
public sealed record TelegramStatusResponse(bool Available, bool Linked, string? ChatName, DateTimeOffset? LinkedAt);

/// <param name="PublicKey">The <c>applicationServerKey</c> to subscribe with (base64url); null: the instance has no web push.</param>
public sealed record PushStatusResponse(string? PublicKey);

/// <param name="Type">e.g. <c>group_invite</c>.</param>
/// <param name="Telegram"><c>on</c>, <c>silent</c> (no sound) or <c>off</c>.</param>
/// <param name="Email">Sent by email; null: its email cannot be turned off (group invitations).</param>
/// <param name="Push">Sent to my browsers with notifications turned on; null: never (digests).</param>
public sealed record NotificationTypeResponse(string Type, string Telegram, bool? Email, bool? Push);

/// <summary>Members left out (or null) stay as they are.</summary>
/// <param name="Type">e.g. <c>event_reminder</c>.</param>
/// <param name="Telegram"><c>on</c>, <c>silent</c> (no sound) or <c>off</c>.</param>
public sealed record NotificationTypeUpdate(string Type, string? Telegram = null, bool? Email = null, bool? Push = null);

/// <param name="Url">Opens the private chat with the bot in Telegram.</param>
/// <param name="GroupUrl">Adds the bot to a group and links the group.</param>
/// <param name="Command">Sent to the bot by the links; can be typed by hand instead.</param>
public sealed record TelegramLinkResponse(string Url, string GroupUrl, string Command, string BotUsername, DateTimeOffset ExpiresAt);

public sealed class UpdateNotificationSettingsRequest
{
    [MaxLength(50)]
    public IReadOnlyList<NotificationTypeUpdate>? Types { get; init; }

    /// <summary><c>off</c>, <c>daily</c> or <c>weekly</c>; null: unchanged.</summary>
    public string? Digest { get; init; }
}
